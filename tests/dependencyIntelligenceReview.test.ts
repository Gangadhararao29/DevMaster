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
});
