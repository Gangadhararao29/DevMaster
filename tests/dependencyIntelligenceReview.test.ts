import http from 'node:http';
import {afterEach, describe, expect, it} from 'vitest';
import {createDevDoctorApp} from '../src/DevDoctor.App/appFactory.ts';
import {
  DetectionStatus,
  ManifestDependencyParser,
  RecommendationEngine,
  buildDependencyExecutionPlan,
  evaluateNugetTfmCompatibility,
  evaluatePackageCompatibility,
  satisfiesNuGetRange,
  type DependencyAnalysisReport,
  type DependencyExecutionPlan,
  type NormalizedDependency,
  type PackageMetadata,
  type PlanAction,
} from '../src/DevDoctor.Core/index.ts';
import {
  PackageMetadataService,
  ProjectDependencyAnalyzer,
  SecurityAuditService,
  SqliteStore,
  VersionFeedService,
  type ExecutionStreamEvent,
  type IActionExecutor,
  type RegistryFetchFn,
} from '../src/DevDoctor.Infrastructure/index.ts';
import {
  FakeEnvironmentProvider,
  FakeFileSystem,
  FakeProcessRunner,
  FakeRegistryReader,
} from './fakes/FakeEnvironment.ts';

function mockJsonResponse(
  body: unknown,
  status = 200,
): Promise<{ok: boolean; status: number; json: () => Promise<unknown>}> {
  return Promise.resolve({
    ok: status >= 200 && status < 300,
    status,
    json: async () => body,
  });
}

function createNoopActionExecutor(): IActionExecutor {
  return {
    async executeAndVerify(action: PlanAction, onEvent: (e: ExecutionStreamEvent) => void) {
      onEvent({
        type: 'complete',
        actionId: action.actionId,
        toolId: action.toolId,
        message: 'noop',
        status: 'failed',
      });
      return {
        action,
        verification: {
          toolId: action.toolId,
          displayName: action.displayName,
          status: DetectionStatus.Missing,
          versions: [],
          activeVersion: null,
          activePath: null,
          detectionMethod: 'stub',
          warnings: [],
        },
      };
    },
  };
}

describe('Dependency Intelligence Review Fixes', () => {
  const storesToClose: SqliteStore[] = [];

  afterEach(() => {
    while (storesToClose.length > 0) {
      storesToClose.pop()?.close();
    }
  });

  describe('Priority 1 – Package manager resolution', () => {
    it('detects pnpm, yarn, and npm from lockfiles without packageManager field and uses explicit packageManager when present', async () => {
      const fs = new FakeFileSystem('posix');
      const parser = new ManifestDependencyParser(fs, 'linux');

      // 1. package.json + pnpm-lock.yaml WITHOUT packageManager field
      const pnpmDir = '/repos/pnpm-no-field';
      fs.addFile(
        `${pnpmDir}/package.json`,
        JSON.stringify({
          dependencies: {express: '^4.18.0'},
          devDependencies: {vitest: '^2.0.0'},
        }),
      );
      fs.addFile(
        `${pnpmDir}/pnpm-lock.yaml`,
        [
          "lockfileVersion: '9.0'",
          'importers:',
          '  .:',
          '    dependencies:',
          '      express:',
          '        specifier: ^4.18.0',
          '        version: 4.19.0',
          '    devDependencies:',
          '      vitest:',
          '        specifier: ^2.0.0',
          '        version: 2.1.0',
        ].join('\n'),
      );

      const pnpmCtx = await parser.parseProject(pnpmDir);
      expect(pnpmCtx.packageManagers).toEqual(['pnpm']);
      expect(pnpmCtx.missingLockfiles).toEqual([]);
      expect(pnpmCtx.manifestDependencies.every((d) => d.packageManager === 'pnpm')).toBe(true);

      // 2. package.json + yarn.lock WITHOUT packageManager field
      const yarnDir = '/repos/yarn-no-field';
      fs.addFile(
        `${yarnDir}/package.json`,
        JSON.stringify({
          dependencies: {lodash: '^4.17.0'},
          devDependencies: {typescript: '^5.0.0'},
        }),
      );
      fs.addFile(
        `${yarnDir}/yarn.lock`,
        [
          '# yarn lockfile v1',
          '',
          'lodash@^4.17.0:',
          '  version "4.17.20"',
          '',
          'typescript@^5.0.0:',
          '  version "5.4.0"',
        ].join('\n'),
      );

      const yarnCtx = await parser.parseProject(yarnDir);
      expect(yarnCtx.packageManagers).toEqual(['yarn']);
      expect(yarnCtx.missingLockfiles).toEqual([]);
      expect(yarnCtx.manifestDependencies.every((d) => d.packageManager === 'yarn')).toBe(true);

      // 3. package.json + package-lock.json
      const npmDir = '/repos/npm-std';
      fs.addFile(
        `${npmDir}/package.json`,
        JSON.stringify({dependencies: {express: '^4.18.0'}}),
      );
      fs.addFile(
        `${npmDir}/package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {dependencies: {express: '^4.18.0'}},
            'node_modules/express': {version: '4.18.2'},
          },
        }),
      );
      const npmCtx = await parser.parseProject(npmDir);
      expect(npmCtx.packageManagers).toEqual(['npm']);
      expect(npmCtx.manifestDependencies[0]?.packageManager).toBe('npm');

      // 4. Explicit packageManager field without lockfile + mismatch warning when lockfile differs
      const explicitDir = '/repos/explicit-pm';
      fs.addFile(
        `${explicitDir}/package.json`,
        JSON.stringify({
          packageManager: 'pnpm@9.5.0',
          dependencies: {express: '^4.18.0'},
        }),
      );
      const explicitCtx = await parser.parseProject(explicitDir);
      expect(explicitCtx.packageManagers).toEqual(['pnpm']);
      expect(explicitCtx.manifestDependencies[0]?.packageManager).toBe('pnpm');
      expect(explicitCtx.missingLockfiles).toEqual(['pnpm-lock.yaml']);

      const mismatchDir = '/repos/mismatch-pm';
      fs.addFile(
        `${mismatchDir}/package.json`,
        JSON.stringify({
          packageManager: 'pnpm@9.5.0',
          dependencies: {express: '^4.18.0'},
        }),
      );
      fs.addFile(
        `${mismatchDir}/package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {dependencies: {express: '^4.18.0'}},
            'node_modules/express': {version: '4.18.2'},
          },
        }),
      );
      const mismatchCtx = await parser.parseProject(mismatchDir);
      expect(mismatchCtx.manifestDependencies[0]?.packageManager).toBe('pnpm');
      expect(mismatchCtx.warnings.some((w) => w.includes('differs from lockfile'))).toBe(true);
    });

    it('generates distinct package-manager commands and nested working directories for nested projects and executes SSE updates in the nested folder', async () => {
      const fs = new FakeFileSystem('posix');
      const repo = '/repos/nested-pms';

      fs.addFile(
        `${repo}/apps/web/package.json`,
        JSON.stringify({name: 'web', dependencies: {lodash: '^4.17.0'}}),
      );
      fs.addFile(
        `${repo}/apps/web/pnpm-lock.yaml`,
        [
          "lockfileVersion: '9.0'",
          'importers:',
          '  .:',
          '    dependencies:',
          '      lodash:',
          '        specifier: ^4.17.0',
          '        version: 4.17.15',
        ].join('\n'),
      );

      fs.addFile(
        `${repo}/apps/mobile/package.json`,
        JSON.stringify({name: 'mobile', devDependencies: {lodash: '^4.17.0'}}),
      );
      fs.addFile(
        `${repo}/apps/mobile/yarn.lock`,
        ['# yarn lockfile v1', '', 'lodash@^4.17.0:', '  version "4.17.19"'].join('\n'),
      );

      fs.addFile(
        `${repo}/apps/admin/package.json`,
        JSON.stringify({name: 'admin', dependencies: {lodash: '^4.17.0'}}),
      );
      fs.addFile(
        `${repo}/apps/admin/package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {dependencies: {lodash: '^4.17.0'}},
            'node_modules/lodash': {version: '4.17.20'},
          },
        }),
      );

      const mockFetch: RegistryFetchFn = async (url) => {
        if (url.includes('registry.npmjs.org/lodash')) {
          return mockJsonResponse({
            'dist-tags': {latest: '4.17.21'},
            versions: {'4.17.21': {}, '4.17.20': {}, '4.17.19': {}, '4.17.15': {}},
          });
        }
        if (url.includes('advisories/bulk')) {
          return mockJsonResponse({});
        }
        return mockJsonResponse({}, 404);
      };

      const runner = new FakeProcessRunner('posix');
      runner.register('pnpm', ['add', 'lodash@4.17.21'], (req) => {
        expect(req.cwd).toBe(`${repo}/apps/web`);
        fs.addFile(
          `${repo}/apps/web/pnpm-lock.yaml`,
          [
            "lockfileVersion: '9.0'",
            'importers:',
            '  .:',
            '    dependencies:',
            '      lodash:',
            '        specifier: ^4.17.0',
            '        version: 4.17.21',
          ].join('\n'),
        );
        return {exitCode: 0, stdout: 'Done in 0.5s', stderr: '', timedOut: false};
      });

      const store = new SqliteStore(':memory:');
      storesToClose.push(store);
      const token = 'nested-pm-token';
      const allowedHosts = new Set<string>();
      const allowedOrigins = new Set<string>();

      const app = createDevDoctorApp({
        processRunner: runner,
        fs,
        env: new FakeEnvironmentProvider({platform: 'linux'}),
        registry: new FakeRegistryReader(),
        actionExecutor: createNoopActionExecutor(),
        store,
        feedService: new VersionFeedService(store, async () => {
          throw new Error('offline');
        }),
        packageMetadataService: new PackageMetadataService(store, mockFetch),
        securityAuditService: new SecurityAuditService(mockFetch, {store, processRunner: runner}),
        securityPolicy: {
          sessionToken: token,
          allowedHosts,
          allowedOrigins,
          allowDynamicLoopbackPort: false,
        },
      });

      const server = http.createServer(app);
      await new Promise<void>((resolve) => {
        server.listen(0, '127.0.0.1', () => {
          const addr = server.address();
          const port = typeof addr === 'object' && addr ? addr.port : 0;
          allowedHosts.add(`127.0.0.1:${port}`);
          allowedOrigins.add(`http://127.0.0.1:${port}`);
          resolve();
        });
      });

      try {
        const addr = server.address();
        const port = typeof addr === 'object' && addr ? addr.port : 0;
        const baseUrl = `http://127.0.0.1:${port}`;

        const analyzeRes = await fetch(`${baseUrl}/api/dependencies/analyze`, {
          method: 'POST',
          headers: {
            Authorization: `Bearer ${token}`,
            'Content-Type': 'application/json',
          },
          body: JSON.stringify({folderPath: repo}),
        });
        expect(analyzeRes.status).toBe(200);
        const {report, executionPlan} = (await analyzeRes.json()) as {
          report: DependencyAnalysisReport;
          executionPlan: DependencyExecutionPlan;
        };

        expect(report.recommendations).toHaveLength(3);
        const webAction = executionPlan.actions.find(
          (a) => a.sourceManifest === 'apps/web/package.json',
        );
        const mobileAction = executionPlan.actions.find(
          (a) => a.sourceManifest === 'apps/mobile/package.json',
        );
        const adminAction = executionPlan.actions.find(
          (a) => a.sourceManifest === 'apps/admin/package.json',
        );

        expect(webAction?.executable).toBe('pnpm');
        expect(webAction?.args).toEqual(['add', 'lodash@4.17.21']);
        expect(webAction?.workingDirectory).toBe(`${repo}/apps/web`);

        expect(mobileAction?.executable).toBe('yarn');
        expect(mobileAction?.args).toEqual(['add', '-D', 'lodash@4.17.21']);
        expect(mobileAction?.workingDirectory).toBe(`${repo}/apps/mobile`);

        expect(adminAction?.executable).toBe('npm');
        expect(adminAction?.args).toEqual(['install', 'lodash@4.17.21']);
        expect(adminAction?.workingDirectory).toBe(`${repo}/apps/admin`);

        // Approve & execute pnpm update in apps/web; re-analysis must still cover all 3 nested projects
        const execRes = await fetch(
          `${baseUrl}/api/dependencies/plans/${executionPlan.planId}/actions/${webAction!.actionId}/execute`,
          {
            method: 'POST',
            headers: {
              Authorization: `Bearer ${token}`,
              'Content-Type': 'application/json',
            },
            body: JSON.stringify({userApproved: true}),
          },
        );
        expect(execRes.status).toBe(200);
        const sse = await execRes.text();
        expect(sse).toContain('"status":"verified"');
        expect(sse).toContain('"sourceManifest":"apps/mobile/package.json"');
        expect(sse).toContain('"sourceManifest":"apps/admin/package.json"');
        expect(sse).toContain('"resolvedVersion":"4.17.21"');
      } finally {
        await new Promise<void>((res) => server.close(() => res()));
      }
    });
  });

  describe('Priority 2 – Monorepo dependency matching', () => {
    it('associates distinct resolved versions to nested manifests and scopes advisories accurately', async () => {
      const fs = new FakeFileSystem('posix');
      const repo = '/repos/nested-same-pkg';

      fs.addFile(
        `${repo}/apps/modern/package.json`,
        JSON.stringify({dependencies: {lodash: '^4.17.0'}}),
      );
      fs.addFile(
        `${repo}/apps/modern/package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {dependencies: {lodash: '^4.17.0'}},
            'node_modules/lodash': {version: '4.17.21'},
          },
        }),
      );

      fs.addFile(
        `${repo}/apps/legacy/package.json`,
        JSON.stringify({dependencies: {lodash: '^3.10.0'}}),
      );
      fs.addFile(
        `${repo}/apps/legacy/package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {dependencies: {lodash: '^3.10.0'}},
            'node_modules/lodash': {version: '3.10.1'},
          },
        }),
      );

      const store = new SqliteStore(':memory:');
      storesToClose.push(store);
      const mockFetch: RegistryFetchFn = async (url) => {
        if (url.includes('registry.npmjs.org/lodash')) {
          return mockJsonResponse({
            'dist-tags': {latest: '4.17.21'},
            versions: {'4.17.21': {}, '3.10.1': {}},
          });
        }
        if (url.includes('advisories/bulk')) {
          return mockJsonResponse({
            lodash: [
              {
                id: 1001,
                title: 'Prototype Pollution',
                severity: 'high',
                vulnerable_versions: '<4.17.21',
                patched_versions: '>=4.17.21',
                ghsa_id: 'GHSA-jf85-cpcp-j695',
              },
            ],
          });
        }
        return mockJsonResponse({}, 404);
      };

      const analyzer = new ProjectDependencyAnalyzer(
        fs,
        'linux',
        new PackageMetadataService(store, mockFetch),
        new SecurityAuditService(mockFetch, {store}),
      );
      const report = await analyzer.analyze(repo);

      const modernDep = report.dependencies.find(
        (d) => d.sourceManifest === 'apps/modern/package.json' && d.name === 'lodash',
      );
      const legacyDep = report.dependencies.find(
        (d) => d.sourceManifest === 'apps/legacy/package.json' && d.name === 'lodash',
      );

      expect(modernDep?.resolvedVersion).toBe('4.17.21');
      expect(modernDep?.status).toBe('up-to-date');

      expect(legacyDep?.resolvedVersion).toBe('3.10.1');
      expect(legacyDep?.status).toBe('outdated');

      // Only legacy 3.10.1 matches <4.17.21
      expect(report.vulnerabilities).toHaveLength(1);
      expect(report.vulnerabilities[0]?.affectedVersion).toBe('3.10.1');
      expect(report.vulnerabilities[0]?.sourceManifest).toBe('apps/legacy/package.json');
      expect(report.vulnerabilities[0]?.dependencyId).toBe(legacyDep?.id);
    });

    it('does NOT let a root lockfile cover unlinked nested manifests, and DOES share when workspace relationship is established', async () => {
      const fs = new FakeFileSystem('posix');

      // A. Root lockfile without workspace links + isolated nested package.json without lockfile
      const isolatedRepo = '/repos/root-vs-isolated';
      fs.addFile(
        `${isolatedRepo}/package.json`,
        JSON.stringify({dependencies: {lodash: '^4.17.0'}}),
      );
      fs.addFile(
        `${isolatedRepo}/package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {dependencies: {lodash: '^4.17.0'}},
            'node_modules/lodash': {version: '4.17.21'},
          },
        }),
      );
      fs.addFile(
        `${isolatedRepo}/examples/sandbox/package.json`,
        JSON.stringify({dependencies: {lodash: '^4.17.0'}}),
      );

      const store = new SqliteStore(':memory:');
      storesToClose.push(store);
      const mockFetch: RegistryFetchFn = async (url) => {
        if (url.includes('registry.npmjs.org/lodash')) {
          return mockJsonResponse({
            'dist-tags': {latest: '4.17.21'},
            versions: {'4.17.21': {}, '3.10.1': {}},
          });
        }
        if (url.includes('advisories/bulk')) {
          return mockJsonResponse({});
        }
        return mockJsonResponse({}, 404);
      };

      const analyzer = new ProjectDependencyAnalyzer(
        fs,
        'linux',
        new PackageMetadataService(store, mockFetch),
        new SecurityAuditService(mockFetch, {store}),
      );
      const isolatedReport = await analyzer.analyze(isolatedRepo);

      const rootLodash = isolatedReport.dependencies.find(
        (d) => d.sourceManifest === 'package.json',
      );
      const sandboxLodash = isolatedReport.dependencies.find(
        (d) => d.sourceManifest === 'examples/sandbox/package.json',
      );

      expect(rootLodash?.resolvedVersion).toBe('4.17.21');
      expect(sandboxLodash?.resolvedVersion).toBeNull();
      expect(sandboxLodash?.lockfilePath).toBeNull();
      expect(isolatedReport.missingLockfiles).toEqual(['examples/sandbox/package-lock.json']);
      expect(isolatedReport.auditStatus).toBe('incomplete-analysis');

      // B. Established pnpm workspace shares root pnpm-lock.yaml and matches distinct importer versions
      const pnpmMono = '/repos/pnpm-mono';
      fs.addFile(
        `${pnpmMono}/package.json`,
        JSON.stringify({name: 'mono-root', private: true}),
      );
      fs.addFile(`${pnpmMono}/pnpm-workspace.yaml`, "packages:\n  - 'apps/*'\n");
      fs.addFile(
        `${pnpmMono}/apps/web/package.json`,
        JSON.stringify({dependencies: {lodash: '^4.17.0'}}),
      );
      fs.addFile(
        `${pnpmMono}/apps/legacy/package.json`,
        JSON.stringify({dependencies: {lodash: '^3.10.0'}}),
      );
      fs.addFile(
        `${pnpmMono}/pnpm-lock.yaml`,
        [
          "lockfileVersion: '9.0'",
          'importers:',
          '  apps/web:',
          '    dependencies:',
          '      lodash:',
          '        specifier: ^4.17.0',
          '        version: 4.17.21',
          '  apps/legacy:',
          '    dependencies:',
          '      lodash:',
          '        specifier: ^3.10.0',
          '        version: 3.10.1',
        ].join('\n'),
      );

      const pnpmReport = await analyzer.analyze(pnpmMono);
      expect(pnpmReport.missingLockfiles).toEqual([]);
      expect(
        pnpmReport.dependencies.find((d) => d.sourceManifest === 'apps/web/package.json')
          ?.resolvedVersion,
      ).toBe('4.17.21');
      expect(
        pnpmReport.dependencies.find((d) => d.sourceManifest === 'apps/legacy/package.json')
          ?.resolvedVersion,
      ).toBe('3.10.1');

      // C. Established yarn workspace matches multi-range yarn.lock entries per manifest specifier
      const yarnMono = '/repos/yarn-mono';
      fs.addFile(
        `${yarnMono}/package.json`,
        JSON.stringify({
          name: 'yarn-mono',
          private: true,
          workspaces: ['packages/*'],
        }),
      );
      fs.addFile(
        `${yarnMono}/packages/a/package.json`,
        JSON.stringify({dependencies: {lodash: '^4.17.0'}}),
      );
      fs.addFile(
        `${yarnMono}/packages/b/package.json`,
        JSON.stringify({dependencies: {lodash: '^3.10.0'}}),
      );
      fs.addFile(
        `${yarnMono}/yarn.lock`,
        [
          '# yarn lockfile v1',
          '',
          'lodash@^4.17.0:',
          '  version "4.17.21"',
          '',
          'lodash@^3.10.0:',
          '  version "3.10.1"',
        ].join('\n'),
      );

      const yarnReport = await analyzer.analyze(yarnMono);
      expect(yarnReport.missingLockfiles).toEqual([]);
      expect(
        yarnReport.dependencies.find((d) => d.sourceManifest === 'packages/a/package.json')
          ?.resolvedVersion,
      ).toBe('4.17.21');
      expect(
        yarnReport.dependencies.find((d) => d.sourceManifest === 'packages/b/package.json')
          ?.resolvedVersion,
      ).toBe('3.10.1');
    });
  });

  describe('Priority 3 – Security audit fallback', () => {
    it('never runs npm audit for pnpm or yarn projects and never reports clean when audit fallback is unavailable', async () => {
      const fs = new FakeFileSystem('posix');
      const store = new SqliteStore(':memory:');
      storesToClose.push(store);

      const runner = new FakeProcessRunner('posix');
      const invokedCommands: string[] = [];
      runner.register('npm', ['audit', '--json'], (req) => {
        invokedCommands.push(`npm:${req.cwd}`);
        return {
          exitCode: 0,
          stdout: JSON.stringify({vulnerabilities: {}}),
          stderr: '',
          timedOut: false,
        };
      });

      const failingBulkFetch: RegistryFetchFn = async (url) => {
        if (url.includes('advisories/bulk')) {
          return mockJsonResponse({}, 503);
        }
        return mockJsonResponse({'dist-tags': {latest: '4.17.21'}, versions: {'4.17.21': {}}});
      };

      const analyzer = new ProjectDependencyAnalyzer(
        fs,
        'linux',
        new PackageMetadataService(store, failingBulkFetch),
        new SecurityAuditService(failingBulkFetch, {store, processRunner: runner}),
      );

      // 1. pnpm project when bulk fails and pnpm audit CLI is unavailable
      const pnpmProj = '/repos/pnpm-audit-fallback';
      fs.addFile(`${pnpmProj}/package.json`, JSON.stringify({dependencies: {lodash: '^4.17.0'}}));
      fs.addFile(
        `${pnpmProj}/pnpm-lock.yaml`,
        [
          "lockfileVersion: '9.0'",
          'importers:',
          '  .:',
          '    dependencies:',
          '      lodash:',
          '        specifier: ^4.17.0',
          '        version: 4.17.21',
        ].join('\n'),
      );

      const pnpmReport = await analyzer.analyze(pnpmProj);
      expect(invokedCommands).toEqual([]);
      expect(pnpmReport.auditStatus).toBe('scan-unavailable');
      expect(pnpmReport.warnings.some((w) => w.includes('npm audit is not used for pnpm'))).toBe(
        true,
      );

      // 2. yarn project when bulk fails -> never runs npm audit
      const yarnProj = '/repos/yarn-audit-fallback';
      fs.addFile(`${yarnProj}/package.json`, JSON.stringify({dependencies: {lodash: '^4.17.0'}}));
      fs.addFile(
        `${yarnProj}/yarn.lock`,
        ['# yarn lockfile v1', '', 'lodash@^4.17.0:', '  version "4.17.21"'].join('\n'),
      );

      const yarnReport = await analyzer.analyze(yarnProj);
      expect(invokedCommands).toEqual([]);
      expect(yarnReport.auditStatus).toBe('scan-unavailable');
      expect(yarnReport.warnings.some((w) => w.includes('npm audit is not used for yarn'))).toBe(
        true,
      );

      // 3. Mixed npm + yarn repo runs npm audit ONLY inside the npm directory and produces incomplete-analysis (not clean)
      const mixedProj = '/repos/mixed-audit-fallback';
      fs.addFile(
        `${mixedProj}/apps/api/package.json`,
        JSON.stringify({dependencies: {lodash: '^4.17.0'}}),
      );
      fs.addFile(
        `${mixedProj}/apps/api/package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {dependencies: {lodash: '^4.17.0'}},
            'node_modules/lodash': {version: '4.17.21'},
          },
        }),
      );
      fs.addFile(
        `${mixedProj}/apps/web/package.json`,
        JSON.stringify({dependencies: {lodash: '^4.17.0'}}),
      );
      fs.addFile(
        `${mixedProj}/apps/web/yarn.lock`,
        ['# yarn lockfile v1', '', 'lodash@^4.17.0:', '  version "4.17.21"'].join('\n'),
      );

      const mixedReport = await analyzer.analyze(mixedProj);
      expect(invokedCommands).toEqual([`npm:${mixedProj}/apps/api`]);
      expect(mixedReport.auditStatus).toBe('incomplete-analysis');
    });

    it('marks coverage incomplete instead of clean when dependencies have unresolved versions', async () => {
      const store = new SqliteStore(':memory:');
      storesToClose.push(store);
      const fs = new FakeFileSystem('posix');
      const repo = '/repos/unresolved-audit';
      fs.addFile(
        `${repo}/package.json`,
        JSON.stringify({
          dependencies: {
            lodash: '^4.17.0',
            'internal-lib': 'workspace:*',
          },
        }),
      );
      fs.addFile(
        `${repo}/package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {dependencies: {lodash: '^4.17.0', 'internal-lib': 'workspace:*'}},
            'node_modules/lodash': {version: '4.17.21'},
          },
        }),
      );

      const mockFetch: RegistryFetchFn = async (url) => {
        if (url.includes('advisories/bulk')) return mockJsonResponse({});
        return mockJsonResponse({'dist-tags': {latest: '4.17.21'}, versions: {'4.17.21': {}}});
      };

      const analyzer = new ProjectDependencyAnalyzer(
        fs,
        'linux',
        new PackageMetadataService(store, mockFetch),
        new SecurityAuditService(mockFetch, {store}),
      );
      const report = await analyzer.analyze(repo);
      expect(report.auditStatus).toBe('incomplete-analysis');
    });
  });

  describe('Priority 4 – Compatibility assessment', () => {
    it('accurately evaluates modern .NET, .NET Standard, legacy .NET Framework, platform TFMs, and multi-targeting', () => {
      // Modern .NET & long Registration names
      expect(evaluateNugetTfmCompatibility(['net8.0'], ['.NETCoreApp8.0']).status).toBe(
        'compatible',
      );
      expect(evaluateNugetTfmCompatibility(['net8.0'], ['net9.0']).status).toBe('incompatible');

      // .NET Standard matrix
      expect(evaluateNugetTfmCompatibility(['net8.0'], ['netstandard2.1']).status).toBe(
        'compatible',
      );
      expect(evaluateNugetTfmCompatibility(['net48'], ['netstandard2.0']).status).toBe(
        'compatible',
      );
      expect(evaluateNugetTfmCompatibility(['net48'], ['netstandard2.1']).status).toBe(
        'incompatible',
      );
      expect(evaluateNugetTfmCompatibility(['net45'], ['netstandard2.0']).status).toBe(
        'incompatible',
      );

      // Legacy .NET Framework
      expect(evaluateNugetTfmCompatibility(['net48'], ['net462']).status).toBe('compatible');
      expect(evaluateNugetTfmCompatibility(['net462'], ['net48']).status).toBe('incompatible');
      expect(evaluateNugetTfmCompatibility(['net8.0'], ['net472']).status).toBe('incompatible');

      // Platform-specific TFMs
      expect(
        evaluateNugetTfmCompatibility(['net8.0-windows'], ['net8.0-windows10.0.19041.0']).status,
      ).toBe('incompatible');
      expect(
        evaluateNugetTfmCompatibility(['net8.0-windows10.0.19041.0'], ['net8.0-windows7.0'])
          .status,
      ).toBe('compatible');
      expect(evaluateNugetTfmCompatibility(['net8.0'], ['net8.0-windows']).status).toBe(
        'incompatible',
      );
      expect(
        evaluateNugetTfmCompatibility(['net8.0-android'], ['net8.0-ios']).status,
      ).toBe('incompatible');
      expect(
        evaluateNugetTfmCompatibility(['net8.0-android'], ['net8.0-android34.0']).status,
      ).toBe('unknown');

      // Multi-targeting requires support across all project TFMs
      expect(evaluateNugetTfmCompatibility(['net8.0', 'net48'], ['net8.0']).status).toBe(
        'incompatible',
      );
      expect(evaluateNugetTfmCompatibility(['net8.0', 'net48'], ['netstandard2.0']).status).toBe(
        'compatible',
      );

      // Unknown when metadata or project TFMs are missing or unrecognized
      expect(evaluateNugetTfmCompatibility(['net8.0'], []).status).toBe('unknown');
      expect(evaluateNugetTfmCompatibility([], ['net8.0']).status).toBe('unknown');
      expect(evaluateNugetTfmCompatibility(['customtfm1.0'], ['net8.0']).status).toBe('unknown');
    });

    it('handles NuGet floating versions, intervals with floating bounds, 4-part versions, and unknown fallbacks', () => {
      expect(satisfiesNuGetRange('8.0.5', '8.0.*')).toBe(true);
      expect(satisfiesNuGetRange('8.1.0', '8.0.*')).toBe(false);
      expect(satisfiesNuGetRange('8.0.5-preview.1', '8.0.*')).toBe(false);
      expect(satisfiesNuGetRange('8.2.0', '8.*')).toBe(true);
      expect(satisfiesNuGetRange('9.0.0', '8.*')).toBe(false);
      expect(satisfiesNuGetRange('12.1.0', '*')).toBe(true);
      expect(satisfiesNuGetRange('1.5.2.4', '[1.0.*, 2.0.0)')).toBe(true);
      expect(satisfiesNuGetRange('2.0.0', '[1.0.*, 2.0.0)')).toBe(false);
      expect(satisfiesNuGetRange('1.0.0', '$(SomeVersion)')).toBe(false);

      const meta: PackageMetadata = {
        ecosystem: 'dotnet',
        name: 'Microsoft.Extensions.Logging',
        latestStableVersion: '9.0.0',
        latestPrereleaseVersion: null,
        versions: ['9.0.0', '8.0.5', '8.0.0'],
        deprecatedMessage: null,
        versionDetails: {
          '9.0.0': {targetFrameworks: ['net8.0']},
          '8.0.5': {targetFrameworks: ['net8.0']},
          '8.0.0': {targetFrameworks: ['net8.0']},
        },
        source: 'live',
        isStale: false,
        fetchedAt: '2026-01-01T00:00:00Z',
      };

      const floatBounded = evaluatePackageCompatibility({
        ecosystem: 'dotnet',
        declaredVersion: '8.0.*',
        resolvedVersion: '8.0.0',
        metadata: meta,
        projectNodeConstraint: null,
        projectDotnetTfms: ['net8.0'],
      });
      expect(floatBounded.compatibility).toBe('incompatible');
      expect(floatBounded.latestCompatibleVersion).toBe('8.0.5');

      const wildcard = evaluatePackageCompatibility({
        ecosystem: 'dotnet',
        declaredVersion: '*',
        resolvedVersion: '8.0.0',
        metadata: meta,
        projectNodeConstraint: null,
        projectDotnetTfms: ['net8.0'],
      });
      expect(wildcard.compatibility).toBe('unknown');

      // Minor bump without TFM metadata MUST return unknown (never claim compatible)
      const missingTfmMeta = evaluatePackageCompatibility({
        ecosystem: 'dotnet',
        declaredVersion: '1.0.0',
        resolvedVersion: '1.0.0',
        metadata: {
          ecosystem: 'dotnet',
          name: 'OpaquePkg',
          latestStableVersion: '1.2.0',
          latestPrereleaseVersion: null,
          versions: ['1.2.0', '1.0.0'],
          deprecatedMessage: null,
          source: 'live',
          isStale: false,
          fetchedAt: '2026-01-01T00:00:00Z',
        },
        projectNodeConstraint: null,
        projectDotnetTfms: ['net8.0'],
      });
      expect(missingTfmMeta.compatibility).toBe('unknown');
    });
  });

  describe('Priority 5 – Project manifest accuracy (MSBuild XML)', () => {
    it('evaluates property substitutions, static imports, Directory.Build.props, CPM opt-out, multi-TFM, comments, and conditional warnings', async () => {
      const fs = new FakeFileSystem('posix');
      const repo = '/repos/msbuild-accuracy';

      fs.addFile(
        `${repo}/props/Versions.props`,
        [
          '<Project>',
          '  <PropertyGroup>',
          '    <SharedLogVersion>3.1.1</SharedLogVersion>',
          '  </PropertyGroup>',
          '</Project>',
        ].join('\n'),
      );

      fs.addFile(
        `${repo}/Directory.Build.props`,
        [
          '<Project>',
          '  <PropertyGroup>',
          '    <DefaultTfms>net8.0;net48</DefaultTfms>',
          '    <JsonVer>13.0.1</JsonVer>',
          '  </PropertyGroup>',
          '  <!-- <PackageReference Include="CommentedOut.Pkg" Version="1.0.0" /> -->',
          '</Project>',
        ].join('\n'),
      );

      fs.addFile(
        `${repo}/Directory.Packages.props`,
        [
          '<Project>',
          '  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>',
          '  <ItemGroup>',
          '    <PackageVersion Include="Newtonsoft.Json" Version="$(JsonVer)" />',
          '  </ItemGroup>',
          '</Project>',
        ].join('\n'),
      );

      fs.addFile(
        `${repo}/src/App/App.csproj`,
        [
          '<Project Sdk="Microsoft.NET.Sdk">',
          '  <Import Project="$(MSBuildThisFileDirectory)../../props/Versions.props" />',
          '  <Import Project="$(CustomDynamicProps)" />',
          '  <PropertyGroup>',
          '    <TargetFrameworks>$(DefaultTfms)</TargetFrameworks>',
          '  </PropertyGroup>',
          '  <PropertyGroup Condition="\'$(Configuration)\' == \'Debug\'">',
          '    <ExtraFlag>true</ExtraFlag>',
          '  </PropertyGroup>',
          '  <ItemGroup>',
          '    <PackageReference Include="Newtonsoft.Json" />',
          '    <PackageReference Include="Serilog" Version="$(SharedLogVersion)" />',
          '    <PackageReference Include="Dynamic.Pkg" Version="$(MissingPropVersion)" />',
          '  </ItemGroup>',
          '  <ItemGroup Condition="\'$(TargetFramework)\' == \'net48\'">',
          '    <PackageReference Include="PolySharp" Version="1.14.1" />',
          '    <PackageReference Include="Dual.Pkg" Version="1.0.0" />',
          '  </ItemGroup>',
          '  <ItemGroup Condition="\'$(TargetFramework)\' == \'net8.0\'">',
          '    <PackageReference Include="Dual.Pkg" Version="2.0.0" />',
          '  </ItemGroup>',
          '</Project>',
        ].join('\n'),
      );

      // Nested legacy project explicitly opts out of Central Package Management
      fs.addFile(
        `${repo}/src/Legacy/Legacy.csproj`,
        [
          '<Project Sdk="Microsoft.NET.Sdk">',
          '  <PropertyGroup>',
          '    <TargetFramework>net48</TargetFramework>',
          '    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>',
          '  </PropertyGroup>',
          '  <ItemGroup>',
          '    <PackageReference Include="Newtonsoft.Json" Version="12.0.3" />',
          '  </ItemGroup>',
          '</Project>',
        ].join('\n'),
      );

      const parser = new ManifestDependencyParser(fs, 'linux');
      const ctx = await parser.parseProject(repo);

      // Multiple target frameworks
      expect(ctx.dotnetTargetFrameworks).toContain('net8.0');
      expect(ctx.dotnetTargetFrameworks).toContain('net48');

      // Comments ignored
      expect(ctx.manifestDependencies.some((d) => d.name === 'CommentedOut.Pkg')).toBe(false);

      // Static <Import> resolved $(SharedLogVersion) -> 3.1.1
      const serilog = ctx.manifestDependencies.find((d) => d.name === 'Serilog');
      expect(serilog?.declaredVersion).toBe('3.1.1');
      expect(serilog?.targetFrameworks).toEqual(['net8.0', 'net48']);

      // Directory.Build.props + Directory.Packages.props $(JsonVer) -> 13.0.1
      const appJson = ctx.manifestDependencies.find(
        (d) => d.name === 'Newtonsoft.Json' && d.sourceManifest.startsWith('src/App/App.csproj'),
      );
      expect(appJson?.declaredVersion).toBe('13.0.1');
      expect(appJson?.centrallyManaged).toBe(true);

      // Opt-out project uses local version and is NOT centrallyManaged
      const legacyJson = ctx.manifestDependencies.find(
        (d) => d.name === 'Newtonsoft.Json' && d.sourceManifest === 'src/Legacy/Legacy.csproj',
      );
      expect(legacyJson?.declaredVersion).toBe('12.0.3');
      expect(legacyJson?.centrallyManaged).toBe(false);
      expect(legacyJson?.targetFrameworks).toEqual(['net48']);

      // Conditional & unresolved warnings surfaced accurately
      const polySharp = ctx.manifestDependencies.find((d) => d.name === 'PolySharp');
      expect(polySharp?.conditional).toBe(true);
      const dualPkg = ctx.manifestDependencies.find((d) => d.name === 'Dual.Pkg');
      expect(dualPkg?.declaredVersion).toBeNull();
      expect(dualPkg?.conditional).toBe(true);
      const dynPkg = ctx.manifestDependencies.find((d) => d.name === 'Dynamic.Pkg');
      expect(dynPkg?.declaredVersion).toBeNull();
      expect(dynPkg?.unresolvedVersionExpression).toBe('$(MissingPropVersion)');

      expect(ctx.warnings.some((w) => w.includes('static XML parsing cannot evaluate MSBuild Condition'))).toBe(true);
      expect(ctx.warnings.some((w) => w.includes('dynamic <Import'))).toBe(true);
      expect(ctx.warnings.some((w) => w.includes('$(MissingPropVersion)'))).toBe(true);

      // Compatibility on unresolved expression evaluates strictly to 'unknown'
      const dynCompat = evaluatePackageCompatibility({
        ecosystem: 'dotnet',
        declaredVersion: dynPkg!.declaredVersion,
        resolvedVersion: null,
        unresolvedVersionExpression: dynPkg!.unresolvedVersionExpression,
        metadata: {
          ecosystem: 'dotnet',
          name: 'Dynamic.Pkg',
          latestStableVersion: '1.5.0',
          latestPrereleaseVersion: null,
          versions: ['1.5.0'],
          deprecatedMessage: null,
          versionDetails: {'1.5.0': {targetFrameworks: ['net8.0', 'net48']}},
          source: 'live',
          isStale: false,
          fetchedAt: '2026-01-01T00:00:00Z',
        },
        projectNodeConstraint: null,
        projectDotnetTfms: [...(dynPkg?.targetFrameworks ?? [])],
      });
      expect(dynCompat.compatibility).toBe('unknown');

      // Execution plan retains non-empty recommendations cleanly
      const recs = new RecommendationEngine().generateRecommendations({
        dependencies: [],
        vulnerabilities: [],
        missingLockfiles: ctx.missingLockfiles,
        packageManagers: ctx.packageManagers,
      });
      const plan = buildDependencyExecutionPlan({
        planId: 'p-dotnet',
        projectPath: repo,
        recommendations: recs,
        dependencies: [],
      });
      expect(plan.actions.find((a) => a.workingDirectory === `${repo}/src/App`)?.args).toEqual([
        'restore',
        '--use-lock-file',
      ]);
    });
  });

  describe('Final Review – Per-project Node.js constraints, NuGet coverage, execution verification, and multi-project .NET fallback', () => {
    it('1. evaluates Node.js engine constraints per project/workspace without leaking root constraints into independent nested projects', async () => {
      const fs = new FakeFileSystem('posix');
      const repo = '/repos/scoped-node-engines';

      // Root has a strict .nvmrc AND workspaces ONLY for packages/* (NOT apps/*)
      fs.addFile(
        `${repo}/package.json`,
        JSON.stringify({
          name: 'mono-root',
          private: true,
          workspaces: ['packages/*'],
          engines: {node: '>=24.0.0'},
        }),
      );
      fs.addFile(`${repo}/.nvmrc`, '16.0.0');
      fs.addFile(
        `${repo}/package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {workspaces: ['packages/*']},
            'packages/ws-child': {name: 'ws-child', dependencies: {'awesome-sdk': '^1.0.0'}},
            'node_modules/awesome-sdk': {version: '1.4.0'},
          },
        }),
      );

      // Workspace child inherits root engines.node (>=24.0.0)
      fs.addFile(
        `${repo}/packages/ws-child/package.json`,
        JSON.stringify({name: 'ws-child', dependencies: {'awesome-sdk': '^1.0.0'}}),
      );

      // Independent nested project 1: legacy Node 18 via .nvmrc (not in workspaces)
      fs.addFile(
        `${repo}/apps/legacy-node/package.json`,
        JSON.stringify({name: 'legacy-node', dependencies: {'awesome-sdk': '^1.0.0'}}),
      );
      fs.addFile(`${repo}/apps/legacy-node/.nvmrc`, '18.20.0');
      fs.addFile(
        `${repo}/apps/legacy-node/package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {dependencies: {'awesome-sdk': '^1.0.0'}},
            'node_modules/awesome-sdk': {version: '1.4.0'},
          },
        }),
      );

      // Independent nested project 2: modern Node >=22.0.0 via engines.node
      fs.addFile(
        `${repo}/apps/modern-node/package.json`,
        JSON.stringify({
          name: 'modern-node',
          engines: {node: '>=22.0.0'},
          dependencies: {'awesome-sdk': '^1.0.0'},
        }),
      );
      fs.addFile(
        `${repo}/apps/modern-node/package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {dependencies: {'awesome-sdk': '^1.0.0'}},
            'node_modules/awesome-sdk': {version: '1.4.0'},
          },
        }),
      );

      // Independent nested project 3: NO engines.node and NOT a workspace member -> must NOT inherit root >=24.0.0
      fs.addFile(
        `${repo}/apps/no-constraint/package.json`,
        JSON.stringify({
          name: 'no-constraint',
          dependencies: {'future-only-sdk': '^1.0.0'},
        }),
      );
      fs.addFile(
        `${repo}/apps/no-constraint/package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {dependencies: {'future-only-sdk': '^1.0.0'}},
            'node_modules/future-only-sdk': {version: '1.0.0'},
          },
        }),
      );

      const mockFetch: RegistryFetchFn = async (url) => {
        if (url.includes('registry.npmjs.org/awesome-sdk')) {
          return mockJsonResponse({
            'dist-tags': {latest: '1.5.0'},
            versions: {
              '1.5.0': {engines: {node: '>=20.0.0'}},
              '1.4.0': {engines: {node: '>=16.0.0'}},
            },
          });
        }
        if (url.includes('registry.npmjs.org/future-only-sdk')) {
          return mockJsonResponse({
            'dist-tags': {latest: '1.1.0'},
            versions: {
              '1.1.0': {engines: {node: '>=20.0.0 <=22.0.0'}},
              '1.0.0': {engines: {node: '>=16.0.0'}},
            },
          });
        }
        if (url.includes('advisories/bulk')) {
          return mockJsonResponse({});
        }
        return mockJsonResponse({}, 404);
      };

      const store = new SqliteStore(':memory:');
      storesToClose.push(store);
      const analyzer = new ProjectDependencyAnalyzer(
        fs,
        'linux',
        new PackageMetadataService(store, mockFetch),
        new SecurityAuditService(mockFetch, {store}),
      );

      const report = await analyzer.analyze(repo);

      const legacyDep = report.dependencies.find(
        (d) => d.sourceManifest === 'apps/legacy-node/package.json' && d.name === 'awesome-sdk',
      );
      const modernDep = report.dependencies.find(
        (d) => d.sourceManifest === 'apps/modern-node/package.json' && d.name === 'awesome-sdk',
      );
      const wsChildDep = report.dependencies.find(
        (d) => d.sourceManifest === 'packages/ws-child/package.json' && d.name === 'awesome-sdk',
      );
      const unconstrainedDep = report.dependencies.find(
        (d) =>
          d.sourceManifest === 'apps/no-constraint/package.json' && d.name === 'future-only-sdk',
      );

      // Node 18 cannot satisfy 1.5.0 (requires >=20) -> incompatible, picks 1.4.0
      expect(legacyDep?.compatibility).toBe('incompatible');
      expect(legacyDep?.latestCompatibleVersion).toBe('1.4.0');

      // Node >=22 satisfies 1.5.0 -> compatible
      expect(modernDep?.compatibility).toBe('compatible');
      expect(modernDep?.latestCompatibleVersion).toBe('1.5.0');

      // Workspace child inherits root >=24.0.0 -> compatible with 1.5.0
      expect(wsChildDep?.compatibility).toBe('compatible');
      expect(wsChildDep?.latestCompatibleVersion).toBe('1.5.0');

      // Independent nested project without engines.node must NOT inherit root >=24.0.0
      // (1.1.0 requires <=22.0.0; inheriting root >=24.0.0 would wrongly mark it incompatible)
      expect(unconstrainedDep?.compatibility).toBe('compatible');
      expect(unconstrainedDep?.latestCompatibleVersion).toBe('1.1.0');
    });

    it('2. detects partial NuGet advisory page failures and >16-page truncation without reporting clean or poisoning cache', async () => {
      const fs = new FakeFileSystem('posix');
      const repo = '/repos/nuget-coverage';
      fs.addFile(
        `${repo}/App.csproj`,
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="Newtonsoft.Json" Version="13.0.1" /></ItemGroup></Project>',
      );
      fs.addFile(
        `${repo}/packages.lock.json`,
        JSON.stringify({
          version: 1,
          dependencies: {
            'net8.0': {
              'Newtonsoft.Json': {type: 'Direct', requested: '13.0.1', resolved: '13.0.1'},
            },
          },
        }),
      );

      // A. Partial page failure (page 2 fails HTTP 500) with 0 findings from surviving pages -> incomplete-analysis, NOT clean, NOT cached
      const storeA = new SqliteStore(':memory:');
      storesToClose.push(storeA);
      let indexFetchesA = 0;
      const partialFailFetch: RegistryFetchFn = async (url) => {
        if (url.includes('flatcontainer/newtonsoft.json')) {
          return mockJsonResponse({versions: ['13.0.1', '13.0.3']});
        }
        if (url.includes('vulnerability/index.json')) {
          indexFetchesA += 1;
          return mockJsonResponse([
            {'@id': 'https://api.nuget.org/v3/vulnerability/page1.json'},
            {'@id': 'https://api.nuget.org/v3/vulnerability/page2.json'},
            {'@id': 'https://api.nuget.org/v3/vulnerability/page3.json'},
          ]);
        }
        if (url.includes('page1.json')) return mockJsonResponse({});
        if (url.includes('page2.json')) return mockJsonResponse({}, 500);
        if (url.includes('page3.json')) return mockJsonResponse({});
        return mockJsonResponse({}, 404);
      };

      const analyzerA = new ProjectDependencyAnalyzer(
        fs,
        'linux',
        new PackageMetadataService(storeA, partialFailFetch),
        new SecurityAuditService(partialFailFetch, {store: storeA}),
      );

      const reportA1 = await analyzerA.analyze(repo);
      expect(reportA1.auditStatus).toBe('incomplete-analysis');
      expect(reportA1.warnings.some((w) => w.includes('1 of 3 advisory page(s) failed'))).toBe(true);
      expect(storeA.getFeedCache('nuget:vulnerability-map')).toBeNull();

      // Verify second run doesn't skip index fetch because partial map wasn't cached
      await analyzerA.analyze(repo);
      expect(indexFetchesA).toBe(2);

      // B. >16 advisory pages -> truncated after page 16 -> incomplete-analysis, NOT clean, NOT cached
      const storeB = new SqliteStore(':memory:');
      storesToClose.push(storeB);
      const manyPages = Array.from({length: 18}, (_, i) => ({
        '@id': `https://api.nuget.org/v3/vulnerability/page-${i + 1}.json`,
      }));
      const truncatedFetch: RegistryFetchFn = async (url) => {
        if (url.includes('flatcontainer/newtonsoft.json')) {
          return mockJsonResponse({versions: ['13.0.1', '13.0.3']});
        }
        if (url.includes('vulnerability/index.json')) {
          return mockJsonResponse(manyPages);
        }
        if (url.includes('page-17.json') || url.includes('page-18.json')) {
          return mockJsonResponse({
            'newtonsoft.json': [
              {
                url: 'https://github.com/advisories/GHSA-5crp-9r3c-p9vr',
                severity: 2,
                versions: '[1.0.0, 13.0.2)',
              },
            ],
          });
        }
        if (url.includes('vulnerability/page-')) {
          return mockJsonResponse({});
        }
        return mockJsonResponse({}, 404);
      };

      const analyzerB = new ProjectDependencyAnalyzer(
        fs,
        'linux',
        new PackageMetadataService(storeB, truncatedFetch),
        new SecurityAuditService(truncatedFetch, {store: storeB}),
      );

      const reportB = await analyzerB.analyze(repo);
      expect(reportB.auditStatus).toBe('incomplete-analysis');
      expect(reportB.warnings.some((w) => w.includes('exceeded the 16-page scan cap'))).toBe(true);
      expect(storeB.getFeedCache('nuget:vulnerability-map')).toBeNull();
    });

    it('3. verifies post-execution package versions and advisory clearance and marks unapplied, still-vulnerable, or unaudited outcomes as failed or inconclusive', async () => {
      const startServer = async (options: {
        currentLockVersion: string;
        postExecLockVersion: string;
        failPostAudit?: boolean;
      }) => {
        const fs = new FakeFileSystem('posix');
        const repo = '/repos/verify-exec';
        fs.addFile(
          `${repo}/package.json`,
          JSON.stringify({name: 'verify-exec', dependencies: {express: '^4.18.0'}}),
        );
        fs.addFile(
          `${repo}/package-lock.json`,
          JSON.stringify({
            lockfileVersion: 3,
            packages: {
              '': {dependencies: {express: '^4.18.0'}},
              'node_modules/express': {version: options.currentLockVersion},
            },
          }),
        );

        let phase: 'before' | 'after' = 'before';
        const runner = new FakeProcessRunner('posix');
        runner.register('npm', ['install', 'express@4.21.2'], () => {
          phase = 'after';
          fs.addFile(
            `${repo}/package-lock.json`,
            JSON.stringify({
              lockfileVersion: 3,
              packages: {
                '': {dependencies: {express: '^4.18.0'}},
                'node_modules/express': {version: options.postExecLockVersion},
              },
            }),
          );
          return {exitCode: 0, stdout: 'up to date in 0.2s', stderr: '', timedOut: false};
        });

        const mockFetch: RegistryFetchFn = async (url) => {
          if (url.includes('registry.npmjs.org/express')) {
            return mockJsonResponse({
              'dist-tags': {latest: '4.21.2'},
              versions: {'4.21.2': {}, '4.19.0': {}, '4.18.2': {}},
            });
          }
          if (url.includes('advisories/bulk')) {
            if (phase === 'after' && options.failPostAudit) {
              return mockJsonResponse({}, 503);
            }
            return mockJsonResponse({
              express: [
                {
                  id: 2001,
                  title: 'Path Traversal in express',
                  severity: 'high',
                  vulnerable_versions: '<4.21.2',
                  patched_versions: '>=4.21.2',
                  ghsa_id: 'GHSA-rv95-896h-c2vc',
                },
              ],
            });
          }
          return mockJsonResponse({}, 404);
        };

        const store = new SqliteStore(':memory:');
        storesToClose.push(store);
        const token = 'verify-token';
        const allowedHosts = new Set<string>();
        const allowedOrigins = new Set<string>();
        const app = createDevDoctorApp({
          processRunner: runner,
          fs,
          env: new FakeEnvironmentProvider({platform: 'linux'}),
          registry: new FakeRegistryReader(),
          actionExecutor: createNoopActionExecutor(),
          store,
          feedService: new VersionFeedService(store, async () => {
            throw new Error('offline');
          }),
          packageMetadataService: new PackageMetadataService(store, mockFetch),
          securityAuditService: new SecurityAuditService(mockFetch, {store}),
          securityPolicy: {
            sessionToken: token,
            allowedHosts,
            allowedOrigins,
            allowDynamicLoopbackPort: false,
          },
        });

        const server = http.createServer(app);
        await new Promise<void>((resolve) => {
          server.listen(0, '127.0.0.1', () => {
            const addr = server.address();
            const port = typeof addr === 'object' && addr ? addr.port : 0;
            allowedHosts.add(`127.0.0.1:${port}`);
            allowedOrigins.add(`http://127.0.0.1:${port}`);
            resolve();
          });
        });

        const port = (server.address() as {port: number}).port;
        const baseUrl = `http://127.0.0.1:${port}`;
        const analyzeRes = await fetch(`${baseUrl}/api/dependencies/analyze`, {
          method: 'POST',
          headers: {Authorization: `Bearer ${token}`, 'Content-Type': 'application/json'},
          body: JSON.stringify({folderPath: repo}),
        });
        const {executionPlan} = (await analyzeRes.json()) as {
          executionPlan: DependencyExecutionPlan;
        };
        const action = executionPlan.actions.find((a) => a.packageName === 'express')!;

        const execRes = await fetch(
          `${baseUrl}/api/dependencies/plans/${executionPlan.planId}/actions/${action.actionId}/execute`,
          {
            method: 'POST',
            headers: {Authorization: `Bearer ${token}`, 'Content-Type': 'application/json'},
            body: JSON.stringify({userApproved: true}),
          },
        );
        const sse = await execRes.text();
        await new Promise<void>((r) => server.close(() => r()));
        return {sse, installations: store.listInstallations(10)};
      };

      // Case A: Process exits 0 without updating lockfile (stays 4.18.2) -> failed
      const unchanged = await startServer({
        currentLockVersion: '4.18.2',
        postExecLockVersion: '4.18.2',
      });
      expect(unchanged.sse).toContain('"status":"failed"');
      expect(unchanged.sse).toContain('remained 4.18.2');
      expect(unchanged.installations[0]?.status).toBe('failed');

      // Case B: Process exits 0 and bumps to 4.19.0, below 4.21.2 target & advisory persists -> failed
      const stillVuln = await startServer({
        currentLockVersion: '4.18.2',
        postExecLockVersion: '4.19.0',
      });
      expect(stillVuln.sse).toContain('"status":"failed"');
      expect(stillVuln.installations[0]?.status).toBe('failed');

      // Case C: Process exits 0 and bumps to 4.21.2, but post-exec security audit fails -> inconclusive
      const unaudited = await startServer({
        currentLockVersion: '4.18.2',
        postExecLockVersion: '4.21.2',
        failPostAudit: true,
      });
      expect(unaudited.sse).toContain('"status":"inconclusive"');
      expect(unaudited.installations[0]?.status).toBe('inconclusive');
    });

    it('4. aggregates multi-project NuGet CLI vulnerability fallback with project identity and marks partial project failures incomplete', async () => {
      const fs = new FakeFileSystem('posix');
      const repo = '/repos/multi-dotnet-audit';

      fs.addFile(
        `${repo}/src/Api/Api.csproj`,
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="Newtonsoft.Json" Version="13.0.1" /></ItemGroup></Project>',
      );
      fs.addFile(
        `${repo}/src/Api/packages.lock.json`,
        JSON.stringify({
          version: 1,
          dependencies: {
            'net8.0': {
              'Newtonsoft.Json': {type: 'Direct', requested: '13.0.1', resolved: '13.0.1'},
            },
          },
        }),
      );
      fs.addFile(
        `${repo}/src/Worker/Worker.fsproj`,
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="Newtonsoft.Json" Version="12.0.3" /></ItemGroup></Project>',
      );
      fs.addFile(
        `${repo}/src/Worker/packages.lock.json`,
        JSON.stringify({
          version: 1,
          dependencies: {
            'net8.0': {
              'Newtonsoft.Json': {type: 'Direct', requested: '12.0.3', resolved: '12.0.3'},
            },
          },
        }),
      );

      // Force HTTP NuGet vulnerability index failure so dotnet CLI fallback runs
      const mockFetch: RegistryFetchFn = async (url) => {
        if (url.includes('flatcontainer/newtonsoft.json')) {
          return mockJsonResponse({versions: ['13.0.3', '13.0.1', '12.0.3']});
        }
        return mockJsonResponse({}, 503);
      };

      const runner = new FakeProcessRunner('posix');
      runner.register(
        'dotnet',
        ['list', 'src/Api/Api.csproj', 'package', '--vulnerable', '--include-transitive', '--format', 'json'],
        {
          exitCode: 0,
          stderr: '',
          timedOut: false,
          stdout: JSON.stringify({
            projects: [
              {
                path: `${repo}/src/Api/Api.csproj`,
                frameworks: [
                  {
                    topLevelPackages: [
                      {
                        id: 'Newtonsoft.Json',
                        resolvedVersion: '13.0.1',
                        vulnerabilities: [
                          {
                            severity: 'High',
                            advisoryurl: 'https://github.com/advisories/GHSA-5crp-9r3c-p9vr',
                          },
                        ],
                      },
                    ],
                  },
                ],
              },
            ],
          }),
        },
      );
      runner.register(
        'dotnet',
        ['list', 'src/Worker/Worker.fsproj', 'package', '--vulnerable', '--include-transitive', '--format', 'json'],
        {
          exitCode: 0,
          stderr: '',
          timedOut: false,
          stdout: JSON.stringify({
            projects: [
              {
                path: `${repo}/src/Worker/Worker.fsproj`,
                frameworks: [
                  {
                    topLevelPackages: [
                      {
                        id: 'Newtonsoft.Json',
                        resolvedVersion: '12.0.3',
                        vulnerabilities: [
                          {
                            severity: 'High',
                            advisoryurl: 'https://github.com/advisories/GHSA-5crp-9r3c-p9vr',
                          },
                        ],
                      },
                    ],
                  },
                ],
              },
            ],
          }),
        },
      );

      const store = new SqliteStore(':memory:');
      storesToClose.push(store);
      const analyzer = new ProjectDependencyAnalyzer(
        fs,
        'linux',
        new PackageMetadataService(store, mockFetch),
        new SecurityAuditService(mockFetch, {store, processRunner: runner}),
      );

      const multiReport = await analyzer.analyze(repo);
      expect(multiReport.auditSources).toContain('dotnet list package CLI');
      expect(multiReport.vulnerabilities).toHaveLength(2);
      expect(multiReport.vulnerabilities.map((v) => v.sourceManifest).sort()).toEqual([
        'src/Api/Api.csproj',
        'src/Worker/Worker.fsproj',
      ]);
      expect(multiReport.recommendations.filter((r) => r.category === 'security')).toHaveLength(2);

      // Solution-based repo where one project audits cleanly and the second fails/is missing -> incomplete-analysis (NEVER clean)
      const slnRepo = '/repos/sln-partial-fail';
      fs.addFile(
        `${slnRepo}/App.sln`,
        [
          'Microsoft Visual Studio Solution File, Format Version 12.00',
          'Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Api", "src\\Api\\Api.csproj", "{11111111-1111-1111-1111-111111111111}"',
          'EndProject',
          'Project("{F2A71F9B-5D33-465A-A702-920D77279786}") = "Worker", "src\\Worker\\Worker.fsproj", "{22222222-2222-2222-2222-222222222222}"',
          'EndProject',
        ].join('\n'),
      );
      fs.addFile(
        `${slnRepo}/src/Api/Api.csproj`,
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="Serilog" Version="3.1.1" /></ItemGroup></Project>',
      );
      fs.addFile(
        `${slnRepo}/src/Api/packages.lock.json`,
        JSON.stringify({
          version: 1,
          dependencies: {
            'net8.0': {Serilog: {type: 'Direct', requested: '3.1.1', resolved: '3.1.1'}},
          },
        }),
      );
      fs.addFile(
        `${slnRepo}/src/Worker/Worker.fsproj`,
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="Serilog" Version="3.1.1" /></ItemGroup></Project>',
      );
      fs.addFile(
        `${slnRepo}/src/Worker/packages.lock.json`,
        JSON.stringify({
          version: 1,
          dependencies: {
            'net8.0': {Serilog: {type: 'Direct', requested: '3.1.1', resolved: '3.1.1'}},
          },
        }),
      );

      const slnRunner = new FakeProcessRunner('posix');
      slnRunner.register(
        'dotnet',
        ['list', 'App.sln', 'package', '--vulnerable', '--include-transitive', '--format', 'json'],
        {
          exitCode: 0,
          stderr: '',
          timedOut: false,
          stdout: JSON.stringify({
            problems: [{level: 'error', text: 'Unable to read project.assets.json for Worker.fsproj'}],
            projects: [
              {
                path: `${slnRepo}/src/Api/Api.csproj`,
                frameworks: [{topLevelPackages: []}],
              },
            ],
          }),
        },
      );

      const slnAnalyzer = new ProjectDependencyAnalyzer(
        fs,
        'linux',
        new PackageMetadataService(store, async () =>
          mockJsonResponse({versions: ['3.1.1']}),
        ),
        new SecurityAuditService(mockFetch, {store, processRunner: slnRunner}),
      );
      const slnReport = await slnAnalyzer.analyze(slnRepo);
      expect(slnReport.auditStatus).toBe('incomplete-analysis');
      expect(
        slnReport.warnings.some((w) => w.includes('src/Worker/Worker.fsproj')),
      ).toBe(true);
    });
  });
});

