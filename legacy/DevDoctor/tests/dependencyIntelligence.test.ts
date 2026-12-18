import http from 'node:http';
import {afterEach, describe, expect, it} from 'vitest';
import {createDevDoctorApp} from '../src/DevDoctor.App/appFactory.ts';
import {
  DetectionStatus,
  ManifestDependencyParser,
  RecommendationEngine,
  buildDependencyExecutionPlan,
  buildDependencySummary,
  buildNormalizedInventory,
  classifyUpdate,
  determineAuditStatus,
  evaluatePackageCompatibility,
  normalizeDotnetVulnerableJson,
  normalizeNpmAuditCliOutput,
  normalizeNpmBulkAdvisories,
  normalizeNuGetAdvisories,
  satisfiesNuGetRange,
  separateStableAndPrerelease,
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
  exportJsonDiagnosticReport,
  exportMarkdownDiagnosticReport,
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

describe('Project Dependency Intelligence (Release 1)', () => {
  const storesToClose: SqliteStore[] = [];

  afterEach(() => {
    while (storesToClose.length > 0) {
      storesToClose.pop()?.close();
    }
  });

  it('parses Node.js manifests and npm/pnpm/yarn lockfiles preserving declared vs resolved and direct vs transitive', async () => {
    const fs = new FakeFileSystem('win32');
    const repo = 'C:\\Repos\\NodeMulti';

    // 1. npm v3 lockfile project
    const npmProj = `${repo}\\npm-app`;
    const pkgJsonContent = JSON.stringify({
      name: 'npm-app',
      engines: {node: '>=20.0.0'},
      dependencies: {express: '^4.18.0'},
      devDependencies: {vitest: '^2.0.0'},
    });
    fs.addFile(`${npmProj}\\package.json`, pkgJsonContent);
    fs.addFile(
      `${npmProj}\\package-lock.json`,
      JSON.stringify({
        lockfileVersion: 3,
        packages: {
          '': {
            dependencies: {express: '^4.18.0'},
            devDependencies: {vitest: '^2.0.0'},
          },
          'node_modules/express': {version: '4.19.2'},
          'node_modules/vitest': {version: '2.1.4', dev: true},
          'node_modules/qs': {version: '6.11.0'},
        },
      }),
    );

    const parser = new ManifestDependencyParser(fs, 'win32');
    const npmCtx = await parser.parseProject(npmProj);

    expect(npmCtx.packageManagers).toContain('npm');
    expect(npmCtx.nodeEngineConstraint).toBe('>=20.0.0');
    expect(npmCtx.missingLockfiles).toEqual([]);

    const expressManifest = npmCtx.manifestDependencies.find((d) => d.name === 'express');
    expect(expressManifest?.declaredVersion).toBe('^4.18.0');
    const expressLock = npmCtx.lockfileEntries.find((l) => l.name === 'express');
    expect(expressLock?.resolvedVersion).toBe('4.19.2');
    expect(expressLock?.classification).toBe('direct');
    const qsLock = npmCtx.lockfileEntries.find((l) => l.name === 'qs');
    expect(qsLock?.classification).toBe('transitive');
    expect(qsLock?.resolvedVersion).toBe('6.11.0');

    // Verify source manifest content remained untouched (strictly read-only)
    expect(await fs.readTextFile(`${npmProj}\\package.json`)).toBe(pkgJsonContent);

    // 2. npm v1 lockfile project
    const v1Proj = `${repo}\\npm-v1`;
    fs.addFile(
      `${v1Proj}\\package.json`,
      JSON.stringify({dependencies: {lodash: '^4.17.0'}}),
    );
    fs.addFile(
      `${v1Proj}\\package-lock.json`,
      JSON.stringify({
        lockfileVersion: 1,
        dependencies: {
          lodash: {
            version: '4.17.21',
            dependencies: {
              'nested-helper': {version: '1.0.2'},
            },
          },
        },
      }),
    );
    const v1Ctx = await parser.parseProject(v1Proj);
    expect(v1Ctx.lockfileEntries.find((l) => l.name === 'lodash')?.classification).toBe('direct');
    const nestedHelper = v1Ctx.lockfileEntries.find((l) => l.name === 'nested-helper');
    expect(nestedHelper?.classification).toBe('transitive');
    expect(nestedHelper?.parentPackages).toEqual(['lodash']);

    // 3. pnpm-lock.yaml v9 project
    const pnpmProj = `${repo}\\pnpm-app`;
    fs.addFile(
      `${pnpmProj}\\package.json`,
      JSON.stringify({
        packageManager: 'pnpm@9.1.0',
        dependencies: {react: '^19.0.0'},
        devDependencies: {typescript: '^5.6.0'},
      }),
    );
    fs.addFile(
      `${pnpmProj}\\pnpm-lock.yaml`,
      [
        "lockfileVersion: '9.0'",
        'importers:',
        '  .:',
        '    dependencies:',
        '      react:',
        '        specifier: ^19.0.0',
        '        version: 19.0.1',
        '    devDependencies:',
        '      typescript:',
        '        specifier: ^5.6.0',
        '        version: 5.7.2',
        'packages:',
        "  'react@19.0.1': {}",
        "  'scheduler@0.25.0(react@19.0.1)': {}",
      ].join('\n'),
    );
    const pnpmCtx = await parser.parseProject(pnpmProj);
    expect(pnpmCtx.packageManagers).toContain('pnpm');
    expect(pnpmCtx.lockfileEntries.find((l) => l.name === 'react')?.resolvedVersion).toBe('19.0.1');
    expect(pnpmCtx.lockfileEntries.find((l) => l.name === 'typescript')?.scope).toBe('development');
    expect(pnpmCtx.lockfileEntries.find((l) => l.name === 'scheduler')?.classification).toBe(
      'transitive',
    );

    // 4. yarn.lock project
    const yarnProj = `${repo}\\yarn-app`;
    fs.addFile(
      `${yarnProj}\\package.json`,
      JSON.stringify({
        packageManager: 'yarn@1.22.22',
        dependencies: {'@scope/core': '^1.0.0'},
      }),
    );
    fs.addFile(
      `${yarnProj}\\yarn.lock`,
      [
        '# yarn lockfile v1',
        '',
        '"@scope/core@^1.0.0":',
        '  version "1.4.2"',
        '',
        'sub-dep@^2.0.0:',
        '  version "2.3.1"',
      ].join('\n'),
    );
    const yarnCtx = await parser.parseProject(yarnProj);
    expect(yarnCtx.packageManagers).toContain('yarn');
    expect(yarnCtx.lockfileEntries.find((l) => l.name === '@scope/core')?.classification).toBe(
      'direct',
    );
    expect(yarnCtx.lockfileEntries.find((l) => l.name === '@scope/core')?.resolvedVersion).toBe(
      '1.4.2',
    );
    expect(yarnCtx.lockfileEntries.find((l) => l.name === 'sub-dep')?.classification).toBe(
      'transitive',
    );
  });

  it('parses .NET csproj/fsproj, Directory.Packages.props CPM, VersionOverride, and packages.lock.json', async () => {
    const fs = new FakeFileSystem('win32');
    const repo = 'C:\\Repos\\DotNetCpm';

    fs.addFile(
      `${repo}\\Directory.Build.props`,
      '<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>',
    );
    fs.addFile(
      `${repo}\\Directory.Packages.props`,
      [
        '<Project>',
        '  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>',
        '  <ItemGroup>',
        '    <PackageVersion Include="Newtonsoft.Json" Version="[13.0.1, 14.0.0)" />',
        '    <PackageVersion Include="Serilog" Version="3.1.1" />',
        '    <GlobalPackageReference Include="StyleCop.Analyzers" Version="1.2.0" />',
        '  </ItemGroup>',
        '</Project>',
      ].join('\n'),
    );
    fs.addFile(
      `${repo}\\App.csproj`,
      [
        '<Project Sdk="Microsoft.NET.Sdk">',
        '  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>',
        '  <ItemGroup>',
        '    <PackageReference Include="Newtonsoft.Json" />',
        '    <PackageReference Include="Serilog" VersionOverride="4.0.0" />',
        '    <PackageReference Include="xunit" Version="2.9.0" PrivateAssets="all" />',
        '  </ItemGroup>',
        '</Project>',
      ].join('\n'),
    );
    fs.addFile(
      `${repo}\\Tests.fsproj`,
      [
        '<Project Sdk="Microsoft.NET.Sdk">',
        '  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>',
        '  <ItemGroup><PackageReference Include="FsUnit" Version="6.0.0" /></ItemGroup>',
        '</Project>',
      ].join('\n'),
    );
    fs.addFile(
      `${repo}\\packages.lock.json`,
      JSON.stringify({
        version: 1,
        dependencies: {
          'net8.0': {
            'Newtonsoft.Json': {
              type: 'Direct',
              requested: '[13.0.1, 14.0.0)',
              resolved: '13.0.3',
            },
            'System.Memory': {
              type: 'Transitive',
              resolved: '4.5.5',
            },
          },
        },
      }),
    );

    const parser = new ManifestDependencyParser(fs, 'win32');
    const ctx = await parser.parseProject(repo);

    expect(ctx.packageManagers).toContain('nuget');
    expect(ctx.dotnetTargetFrameworks).toContain('net8.0');

    const newtonsoft = ctx.manifestDependencies.find((d) => d.name === 'Newtonsoft.Json');
    expect(newtonsoft?.declaredVersion).toBe('[13.0.1, 14.0.0)');
    expect(newtonsoft?.centrallyManaged).toBe(true);
    expect(newtonsoft?.sourceManifest).toContain('Directory.Packages.props');

    const serilog = ctx.manifestDependencies.find((d) => d.name === 'Serilog');
    expect(serilog?.declaredVersion).toBe('4.0.0');
    expect(serilog?.centrallyManaged).toBe(false);

    const xunit = ctx.manifestDependencies.find((d) => d.name === 'xunit');
    expect(xunit?.scope).toBe('development');

    expect(ctx.manifestDependencies.some((d) => d.name === 'FsUnit')).toBe(true);
    expect(ctx.manifestDependencies.some((d) => d.name === 'StyleCop.Analyzers')).toBe(true);

    const sysMem = ctx.lockfileEntries.find((l) => l.name === 'System.Memory');
    expect(sysMem?.classification).toBe('transitive');
    expect(sysMem?.resolvedVersion).toBe('4.5.5');
  });

  it('performs semantic/NuGet version comparisons, prerelease separation, and strict compatibility decisions', () => {
    const split = separateStableAndPrerelease([
      '2.0.0-alpha.1',
      '2.1.0-rc.2',
      '1.9.3',
      '1.10.0',
      '1.2.0',
    ]);
    expect(split.latestStable).toBe('1.10.0');
    expect(split.latestPrerelease).toBe('2.1.0-rc.2');
    expect(split.stableVersions).toEqual(['1.10.0', '1.9.3', '1.2.0']);

    expect(classifyUpdate('1.2.0', '2.0.0')).toBe('major');
    expect(classifyUpdate('1.2.0', '1.3.0')).toBe('minor');
    expect(classifyUpdate('1.2.0', '1.2.5')).toBe('patch');
    expect(classifyUpdate('1.2.0', '1.2.0')).toBe('up-to-date');
    expect(classifyUpdate('1.2.0', '2.0.0-rc.1')).toBe('prerelease');

    expect(satisfiesNuGetRange('13.0.3', '[13.0.1, 14.0.0)')).toBe(true);
    expect(satisfiesNuGetRange('14.0.0', '[13.0.1, 14.0.0)')).toBe(false);
    expect(satisfiesNuGetRange('1.0.0', '[1.0.0]')).toBe(true);
    expect(satisfiesNuGetRange('1.0.1', '[1.0.0]')).toBe(false);

    const nodeMeta: PackageMetadata = {
      ecosystem: 'nodejs',
      name: 'express',
      latestStableVersion: '5.0.1',
      latestPrereleaseVersion: '5.1.0-beta.1',
      versions: ['5.0.1', '4.21.2', '4.19.2', '4.18.2'],
      deprecatedMessage: null,
      versionDetails: {
        '5.0.1': {enginesNode: '>=18'},
        '4.21.2': {enginesNode: '>=18'},
      },
      source: 'live',
      isStale: false,
      fetchedAt: '2026-01-01T00:00:00Z',
    };

    // Out-of-range major update -> incompatible, finds 4.21.2
    const nodeCompat = evaluatePackageCompatibility({
      ecosystem: 'nodejs',
      declaredVersion: '^4.18.0',
      resolvedVersion: '4.19.2',
      metadata: nodeMeta,
      projectNodeConstraint: '>=20.0.0',
      projectDotnetTfms: [],
    });
    expect(nodeCompat.compatibility).toBe('incompatible');
    expect(nodeCompat.latestCompatibleVersion).toBe('4.21.2');

    // Dynamic specifier -> unknown (never guesses)
    const dynamicCompat = evaluatePackageCompatibility({
      ecosystem: 'nodejs',
      declaredVersion: 'workspace:*',
      resolvedVersion: '1.0.0',
      metadata: nodeMeta,
      projectNodeConstraint: '>=20.0.0',
      projectDotnetTfms: [],
    });
    expect(dynamicCompat.compatibility).toBe('unknown');
    expect(dynamicCompat.latestCompatibleVersion).toBeNull();

    // .NET NuGet major jump without explicit range -> unknown compatibility, finds same-major update
    const nugetMeta: PackageMetadata = {
      ecosystem: 'dotnet',
      name: 'Serilog',
      latestStableVersion: '4.1.0',
      latestPrereleaseVersion: null,
      versions: ['4.1.0', '3.2.0', '3.1.1'],
      deprecatedMessage: null,
      versionDetails: {
        '4.1.0': {targetFrameworks: ['net8.0']},
      },
      source: 'live',
      isStale: false,
      fetchedAt: '2026-01-01T00:00:00Z',
    };
    const dotnetMajor = evaluatePackageCompatibility({
      ecosystem: 'dotnet',
      declaredVersion: '3.1.1',
      resolvedVersion: '3.1.1',
      metadata: nugetMeta,
      projectNodeConstraint: null,
      projectDotnetTfms: ['net8.0'],
    });
    expect(dotnetMajor.compatibility).toBe('unknown');
    expect(dotnetMajor.latestCompatibleVersion).toBe('3.2.0');

    // .NET NuGet minor update targeting net9.0 on net8.0 project -> incompatible
    const incompatibleTfm = evaluatePackageCompatibility({
      ecosystem: 'dotnet',
      declaredVersion: '1.0.0',
      resolvedVersion: '1.0.0',
      metadata: {
        ecosystem: 'dotnet',
        name: 'FuturePkg',
        latestStableVersion: '1.2.0',
        latestPrereleaseVersion: null,
        versions: ['1.2.0', '1.0.0'],
        deprecatedMessage: null,
        versionDetails: {'1.2.0': {targetFrameworks: ['net9.0']}},
        source: 'live',
        isStale: false,
        fetchedAt: '2026-01-01T00:00:00Z',
      },
      projectNodeConstraint: null,
      projectDotnetTfms: ['net8.0'],
    });
    expect(incompatibleTfm.compatibility).toBe('incompatible');
  });

  it('normalizes npm and NuGet vulnerabilities and never reports clean when incomplete or offline', () => {
    const inventory: NormalizedDependency[] = [
      {
        id: 'nodejs:lodash:package-lock.json',
        name: 'lodash',
        ecosystem: 'nodejs',
        packageManager: 'npm',
        declaredVersion: null,
        resolvedVersion: '4.17.20',
        latestStableVersion: '4.17.21',
        latestPrereleaseVersion: null,
        latestCompatibleVersion: null,
        classification: 'transitive',
        scope: 'production',
        sourceManifest: 'package-lock.json',
        lockfilePath: 'package-lock.json',
        updateKind: 'patch',
        compatibility: 'unknown',
        compatibilityReason: 'transitive',
        deprecatedMessage: null,
        status: 'outdated',
        metadataSource: 'live',
        isStale: false,
        parentPackages: ['express'],
      },
      {
        id: 'dotnet:Newtonsoft.Json:App.csproj',
        name: 'Newtonsoft.Json',
        ecosystem: 'dotnet',
        packageManager: 'nuget',
        declaredVersion: '[12.0.1, 14.0.0)',
        resolvedVersion: '13.0.0',
        latestStableVersion: '13.0.3',
        latestPrereleaseVersion: null,
        latestCompatibleVersion: '13.0.3',
        classification: 'direct',
        scope: 'production',
        sourceManifest: 'App.csproj',
        lockfilePath: 'packages.lock.json',
        updateKind: 'patch',
        compatibility: 'compatible',
        compatibilityReason: 'in range',
        deprecatedMessage: null,
        status: 'outdated',
        metadataSource: 'live',
        isStale: false,
        parentPackages: [],
      },
    ];

    const npmFindings = normalizeNpmBulkAdvisories(
      {
        lodash: [
          {
            id: 1001,
            title: 'Prototype Pollution in lodash',
            severity: 'high',
            url: 'https://github.com/advisories/GHSA-jf85-cpcp-j695',
            vulnerable_versions: '<4.17.21',
            patched_versions: '>=4.17.21',
            cves: ['CVE-2020-8203'],
          },
        ],
      },
      inventory,
      '2026-01-01T00:00:00Z',
    );
    expect(npmFindings).toHaveLength(1);
    expect(npmFindings[0].advisoryIds).toContain('CVE-2020-8203');
    expect(npmFindings[0].advisoryIds).toContain('GHSA-JF85-CPCP-J695');
    expect(npmFindings[0].patchedVersion).toBe('4.17.21');
    expect(npmFindings[0].classification).toBe('transitive');
    expect(npmFindings[0].severity).toBe('high');

    // NuGet returns two advisories: one affecting 13.0.0 ([1.0.0, 13.0.1)) and one old (< 12.0.0)
    const nugetFindings = normalizeNuGetAdvisories(
      {
        'Newtonsoft.Json': [
          {
            url: 'https://github.com/advisories/GHSA-5crp-9r3c-p9vr',
            severity: 2,
            versions: '[1.0.0, 13.0.1)',
          },
          {
            url: 'https://github.com/advisories/GHSA-0000-0000-0000',
            severity: 1,
            versions: '[1.0.0, 12.0.0)',
          },
        ],
      },
      inventory,
      '2026-01-01T00:00:00Z',
    );
    expect(nugetFindings).toHaveLength(1);
    expect(nugetFindings[0].patchedVersion).toBe('13.0.1');
    expect(nugetFindings[0].severity).toBe('high');

    // Audit status truth table
    expect(
      determineAuditStatus({
        offline: true,
        ecosystemsPresent: ['nodejs'],
        ecosystemResults: [],
        findings: [],
      }).status,
    ).toBe('scan-unavailable');

    expect(
      determineAuditStatus({
        offline: false,
        ecosystemsPresent: ['nodejs'],
        ecosystemResults: [
          {ecosystem: 'nodejs', completed: true, hasMissingLockfile: true},
        ],
        findings: [],
      }).status,
    ).toBe('incomplete-analysis');

    expect(
      determineAuditStatus({
        offline: false,
        ecosystemsPresent: ['nodejs', 'dotnet'],
        ecosystemResults: [
          {ecosystem: 'nodejs', completed: true, hasMissingLockfile: false},
          {ecosystem: 'dotnet', completed: false, hasMissingLockfile: false, error: 'HTTP 500'},
        ],
        findings: [],
      }).status,
    ).toBe('incomplete-analysis');

    expect(
      determineAuditStatus({
        offline: false,
        ecosystemsPresent: ['nodejs'],
        ecosystemResults: [
          {ecosystem: 'nodejs', completed: true, hasMissingLockfile: false},
        ],
        findings: npmFindings,
      }).status,
    ).toBe('vulnerabilities-found');

    expect(
      determineAuditStatus({
        offline: false,
        ecosystemsPresent: ['nodejs'],
        ecosystemResults: [
          {ecosystem: 'nodejs', completed: true, hasMissingLockfile: false},
        ],
        findings: [],
      }).status,
    ).toBe('clean');
  });

  it('handles missing lockfiles, malformed manifests, invalid package names, registry failures, and offline SQLite cache', async () => {
    const fs = new FakeFileSystem('win32');
    const repo = 'C:\\Repos\\BrokenAndMissingLock';

    // Invalid JSON in sub-package + valid root package.json WITHOUT lockfile
    fs.addFile(
      `${repo}\\package.json`,
      JSON.stringify({
        dependencies: {
          lodash: 'latest',
        },
      }),
    );
    fs.addFile(`${repo}\\bad\\package.json`, '{ invalid json ');
    fs.addFile(`${repo}\\bad\\Broken.csproj`, '<NotProject />');

    const store = new SqliteStore(':memory:');
    storesToClose.push(store);

    let fetchCalls = 0;
    const liveThenFailingFetch: RegistryFetchFn = async (url) => {
      fetchCalls += 1;
      if (url.includes('registry.npmjs.org/lodash')) {
        return mockJsonResponse({
          'dist-tags': {latest: '4.17.21'},
          versions: {
            '4.17.21': {deprecated: undefined},
            '4.17.20': {},
            '5.0.0-alpha.1': {},
          },
        });
      }
      return mockJsonResponse({}, 500);
    };

    const metaSvc = new PackageMetadataService(store, liveThenFailingFetch);
    const auditSvc = new SecurityAuditService(liveThenFailingFetch);
    const analyzer = new ProjectDependencyAnalyzer(fs, 'win32', metaSvc, auditSvc);

    const onlineReport = await analyzer.analyze(repo, {offline: false});
    expect(onlineReport.missingLockfiles).toContain('package-lock.json');
    expect(onlineReport.warnings.some((w) => w.includes('Invalid JSON'))).toBe(true);
    expect(onlineReport.warnings.some((w) => w.includes('Malformed .NET XML'))).toBe(true);
    // Missing lockfile + failing audit endpoint must never report clean
    expect(onlineReport.auditStatus).not.toBe('clean');
    expect(
      onlineReport.recommendations.some((r) => r.command === 'npm install --package-lock-only'),
    ).toBe(true);
    expect(onlineReport.dependencies[0]?.status).toBe('missing-lockfile');

    // Invalid package name rejected cleanly without hitting fetch
    const callsBeforeInvalid = fetchCalls;
    const invalidPkg = await metaSvc.getPackageMetadata('nodejs', '../evil package');
    expect(invalidPkg.source).toBe('unavailable');
    expect(invalidPkg.error).toContain('Skipped invalid package name');
    expect(fetchCalls).toBe(callsBeforeInvalid);

    // Offline mode serves fresh/stale cache for lodash, returns unavailable for uncached
    const offlineReport = await analyzer.analyze(repo, {offline: true});
    expect(offlineReport.auditStatus).toBe('scan-unavailable');
    const cachedLodash = offlineReport.dependencies.find((d) => d.name === 'lodash');
    expect(cachedLodash?.latestStableVersion).toBe('4.17.21');
    expect(cachedLodash?.latestPrereleaseVersion).toBe('5.0.0-alpha.1');

    const uncachedOffline = await metaSvc.getPackageMetadata('nodejs', 'express', {offline: true});
    expect(uncachedOffline.source).toBe('unavailable');

    // Simulate expired cache (>12h) + HTTP 500 registry failure -> falls back to cache-stale
    const staleSvc = new PackageMetadataService(store, async () => mockJsonResponse({}, 500));
    const staleMeta = await staleSvc.getPackageMetadata('nodejs', 'lodash', {
      forceRefresh: true,
    });
    expect(staleMeta.source).toBe('cache-stale');
    expect(staleMeta.isStale).toBe(true);
    expect(staleMeta.latestStableVersion).toBe('4.17.21');
  });

  it('generates exact package-manager-specific commands with breaking warnings and read-only approval flags', () => {
    const deps: NormalizedDependency[] = [
      {
        id: 'nodejs:vitest:package.json',
        name: 'vitest',
        ecosystem: 'nodejs',
        packageManager: 'pnpm',
        declaredVersion: '^2.0.0',
        resolvedVersion: '2.1.0',
        latestStableVersion: '3.0.0',
        latestPrereleaseVersion: null,
        latestCompatibleVersion: '2.1.9',
        classification: 'direct',
        scope: 'development',
        sourceManifest: 'package.json',
        lockfilePath: 'pnpm-lock.yaml',
        updateKind: 'major',
        compatibility: 'incompatible',
        compatibilityReason: 'major jump',
        deprecatedMessage: null,
        status: 'outdated',
        metadataSource: 'live',
        isStale: false,
        parentPackages: [],
      },
      {
        id: 'nodejs:request:package.json',
        name: 'request',
        ecosystem: 'nodejs',
        packageManager: 'yarn',
        declaredVersion: '^2.88.0',
        resolvedVersion: '2.88.2',
        latestStableVersion: '2.88.2',
        latestPrereleaseVersion: null,
        latestCompatibleVersion: '2.88.2',
        classification: 'direct',
        scope: 'production',
        sourceManifest: 'package.json',
        lockfilePath: 'yarn.lock',
        updateKind: 'up-to-date',
        compatibility: 'compatible',
        compatibilityReason: 'current',
        deprecatedMessage: 'request has been deprecated',
        status: 'deprecated',
        metadataSource: 'live',
        isStale: false,
        parentPackages: [],
      },
      {
        id: 'dotnet:Serilog:src/Api.csproj',
        name: 'Serilog',
        ecosystem: 'dotnet',
        packageManager: 'nuget',
        declaredVersion: '3.1.1',
        resolvedVersion: '3.1.1',
        latestStableVersion: '4.1.0',
        latestPrereleaseVersion: null,
        latestCompatibleVersion: '3.2.0',
        classification: 'direct',
        scope: 'production',
        sourceManifest: 'src/Api.csproj',
        lockfilePath: 'packages.lock.json',
        updateKind: 'major',
        compatibility: 'unknown',
        compatibilityReason: 'major boundary',
        deprecatedMessage: null,
        status: 'outdated',
        metadataSource: 'live',
        isStale: false,
        parentPackages: [],
      },
      {
        id: 'nodejs:eslint:package.json',
        name: 'eslint',
        ecosystem: 'nodejs',
        packageManager: 'npm',
        declaredVersion: '>=8.0.0',
        resolvedVersion: '8.57.0',
        latestStableVersion: '9.12.0',
        latestPrereleaseVersion: null,
        latestCompatibleVersion: '9.12.0',
        classification: 'direct',
        scope: 'development',
        sourceManifest: 'package.json',
        lockfilePath: 'package-lock.json',
        updateKind: 'major',
        compatibility: 'compatible',
        compatibilityReason: 'major allowed by >=8.0.0',
        deprecatedMessage: null,
        status: 'outdated',
        metadataSource: 'live',
        isStale: false,
        parentPackages: [],
      },
    ];

    const recs = new RecommendationEngine().generateRecommendations({
      dependencies: deps,
      vulnerabilities: [],
      missingLockfiles: [],
      packageManagers: ['pnpm', 'yarn', 'nuget', 'npm'],
    });

    const vitestRec = recs.find((r) => r.packageName === 'vitest');
    expect(vitestRec?.command).toBe('pnpm add -D vitest@2.1.9');
    expect(vitestRec?.breakingChangeWarning).toBeNull();
    expect(vitestRec?.requiresUserApproval).toBe(true);

    const requestRec = recs.find((r) => r.packageName === 'request');
    expect(requestRec?.category).toBe('deprecated');
    expect(requestRec?.command).toBe('yarn info request');

    const serilogRec = recs.find((r) => r.packageName === 'Serilog');
    expect(serilogRec?.command).toBe('dotnet add src/Api.csproj package Serilog --version 3.2.0');
    expect(serilogRec?.breakingChangeWarning).toBeNull();

    const eslintRec = recs.find((r) => r.packageName === 'eslint');
    expect(eslintRec?.command).toBe('npm install --save-dev eslint@9.12.0');
    expect(eslintRec?.breakingChangeWarning).toContain('Major version upgrade');

    const summary = buildDependencySummary(deps, []);
    expect(summary.total).toBe(4);
    expect(summary.deprecated).toBe(1);
    expect(summary.outdated).toBe(3);
    expect(summary.majorUpdates).toBe(3);
  });

  it('serves POST /api/dependencies/analyze with auth, validation, and mocked registry responses', async () => {
    const fs = new FakeFileSystem('win32');
    const repo = 'C:\\Repos\\ApiDepTest';
    fs.addFile(
      `${repo}\\package.json`,
      JSON.stringify({
        name: 'api-dep-test',
        dependencies: {express: '^4.18.0'},
      }),
    );
    fs.addFile(
      `${repo}\\package-lock.json`,
      JSON.stringify({
        lockfileVersion: 3,
        packages: {
          '': {dependencies: {express: '^4.18.0'}},
          'node_modules/express': {version: '4.18.2'},
        },
      }),
    );

    const store = new SqliteStore(':memory:');
    storesToClose.push(store);

    const mockFetch: RegistryFetchFn = async (url) => {
      if (url.includes('registry.npmjs.org/express')) {
        return mockJsonResponse({
          'dist-tags': {latest: '4.21.2'},
          versions: {'4.21.2': {}, '4.18.2': {}},
        });
      }
      if (url.includes('advisories/bulk')) {
        return mockJsonResponse({
          express: [
            {
              id: 2001,
              title: 'Open Redirect in express',
              severity: 'moderate',
              vulnerable_versions: '<4.19.2',
              patched_versions: '>=4.19.2',
              ghsa_id: 'GHSA-rv95-896h-c2vc',
            },
          ],
        });
      }
      return mockJsonResponse({}, 404);
    };

    const token = 'test-session-token-123456';
    const allowedHosts = new Set<string>();
    const allowedOrigins = new Set<string>();
    const actionExecutor: IActionExecutor = {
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

    const app = createDevDoctorApp({
      processRunner: new FakeProcessRunner('win32'),
      fs,
      env: new FakeEnvironmentProvider({platform: 'win32'}),
      registry: new FakeRegistryReader(),
      actionExecutor,
      store,
      feedService: new VersionFeedService(store, async () => {
        throw new Error('offline');
      }),
      packageMetadataService: new PackageMetadataService(store, mockFetch),
      securityAuditService: new SecurityAuditService(mockFetch),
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

      const unauth = await fetch(`${baseUrl}/api/dependencies/analyze`, {
        method: 'POST',
        headers: {'Content-Type': 'application/json'},
        body: JSON.stringify({folderPath: repo}),
      });
      expect(unauth.status).toBe(401);

      const missingDir = await fetch(`${baseUrl}/api/dependencies/analyze`, {
        method: 'POST',
        headers: {
          Authorization: `Bearer ${token}`,
          'Content-Type': 'application/json',
        },
        body: JSON.stringify({folderPath: 'C:\\Repos\\DoesNotExist'}),
      });
      expect(missingDir.status).toBe(404);

      const okRes = await fetch(`${baseUrl}/api/dependencies/analyze`, {
        method: 'POST',
        headers: {
          Authorization: `Bearer ${token}`,
          'Content-Type': 'application/json',
        },
        body: JSON.stringify({folderPath: repo, offline: false, refreshMetadata: true}),
      });
      expect(okRes.status).toBe(200);
      const {report} = (await okRes.json()) as {
        report: {
          projectName: string;
          auditStatus: string;
          dependencies: NormalizedDependency[];
          vulnerabilities: Array<{packageName: string; patchedVersion: string | null}>;
          recommendations: Array<{command: string}>;
        };
      };
      expect(report.projectName).toBe('ApiDepTest');
      expect(report.auditStatus).toBe('vulnerabilities-found');
      expect(report.dependencies[0]?.resolvedVersion).toBe('4.18.2');
      expect(report.dependencies[0]?.latestStableVersion).toBe('4.21.2');
      expect(report.vulnerabilities[0]?.patchedVersion).toBe('4.19.2');
      expect(report.recommendations.some((r) => r.command === 'npm install express@4.19.2')).toBe(
        true,
      );
    } finally {
      await new Promise<void>((res) => server.close(() => res()));
    }
  });

  it('extracts transitive parentPackages chains, normalizes CLI fallback audits, caches NuGet vulnerability pages, and exports dependency reports', async () => {
    const fs = new FakeFileSystem('win32');
    const repo = 'C:\\Repos\\Release2GraphAndAudit';

    fs.addFile(
      `${repo}\\package.json`,
      JSON.stringify({dependencies: {express: '^4.18.0'}}),
    );
    fs.addFile(
      `${repo}\\package-lock.json`,
      JSON.stringify({
        lockfileVersion: 3,
        packages: {
          '': {dependencies: {express: '^4.18.0'}},
          'node_modules/express': {
            version: '4.19.2',
            dependencies: {qs: '6.11.0'},
          },
          'node_modules/qs': {version: '6.11.0'},
        },
      }),
    );
    fs.addFile(
      `${repo}\\App.csproj`,
      '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="Newtonsoft.Json" Version="13.0.1" /></ItemGroup></Project>',
    );
    fs.addFile(
      `${repo}\\packages.lock.json`,
      JSON.stringify({
        version: 1,
        dependencies: {
          'net8.0': {
            'Newtonsoft.Json': {
              type: 'Direct',
              resolved: '13.0.1',
              dependencies: {'System.Text.Json': '8.0.0'},
            },
            'System.Text.Json': {
              type: 'Transitive',
              resolved: '8.0.0',
            },
          },
        },
      }),
    );

    const parser = new ManifestDependencyParser(fs, 'win32');
    const ctx = await parser.parseProject(repo);
    const qsLock = ctx.lockfileEntries.find((l) => l.name === 'qs');
    expect(qsLock?.parentPackages).toEqual(['express']);
    const sysTextLock = ctx.lockfileEntries.find((l) => l.name === 'System.Text.Json');
    expect(sysTextLock?.parentPackages).toEqual(['Newtonsoft.Json']);

    // CLI audit JSON normalization checks
    const npmCliFindings = normalizeNpmAuditCliOutput(
      {
        vulnerabilities: {
          qs: {
            name: 'qs',
            severity: 'high',
            isDirect: false,
            via: [
              {
                source: 991,
                title: 'Prototype Pollution in qs',
                url: 'https://github.com/advisories/GHSA-hrpp-h998-j3pp',
                severity: 'high',
                range: '<6.11.2',
              },
            ],
            fixAvailable: {name: 'qs', version: '6.11.2'},
          },
        },
      },
      [],
      '2026-01-01T00:00:00Z',
    );
    expect(npmCliFindings).toHaveLength(1);
    expect(npmCliFindings[0].patchedVersion).toBe('6.11.2');
    expect(npmCliFindings[0].source).toBe('npm audit CLI');

    const dotnetCliFindings = normalizeDotnetVulnerableJson(
      {
        projects: [
          {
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
      },
      [],
      '2026-01-01T00:00:00Z',
    );
    expect(dotnetCliFindings).toHaveLength(1);
    expect(dotnetCliFindings[0].advisoryIds).toContain('GHSA-5CRP-9R3C-P9VR');

    // SecurityAuditService: SQLite caching of NuGet vulnerability pages + read-only npm audit CLI fallback
    const store = new SqliteStore(':memory:');
    storesToClose.push(store);
    const runner = new FakeProcessRunner('win32');
    runner.register('npm', ['audit', '--json'], {
      exitCode: 1,
      stdout: JSON.stringify({
        vulnerabilities: {
          qs: {
            name: 'qs',
            severity: 'moderate',
            via: [
              {
                source: 500,
                title: 'DoS in qs',
                url: 'https://github.com/advisories/GHSA-hrpp-h998-j3pp',
                severity: 'moderate',
                range: '<6.11.2',
              },
            ],
            fixAvailable: {name: 'qs', version: '6.11.2'},
          },
        },
      }),
      stderr: '',
      timedOut: false,
    });

    let nugetIndexFetches = 0;
    const mockFetch: RegistryFetchFn = async (url) => {
      if (url.includes('registry.npmjs.org/express')) {
        return mockJsonResponse({'dist-tags': {latest: '4.19.2'}, versions: {'4.19.2': {}}});
      }
      if (url.includes('registry.npmjs.org/qs')) {
        return mockJsonResponse({'dist-tags': {latest: '6.11.0'}, versions: {'6.11.0': {}}});
      }
      if (url.includes('flatcontainer/newtonsoft.json')) {
        return mockJsonResponse({versions: ['13.0.1', '13.0.3']});
      }
      if (url.includes('flatcontainer/system.text.json')) {
        return mockJsonResponse({versions: ['8.0.0']});
      }
      if (url.includes('advisories/bulk')) {
        return mockJsonResponse({}, 503); // Force fallback to read-only npm audit CLI
      }
      if (url.includes('vulnerability/index.json')) {
        nugetIndexFetches += 1;
        return mockJsonResponse([{'@id': 'https://api.nuget.org/v3/vulnerability/page1.json'}]);
      }
      if (url.includes('vulnerability/page1.json')) {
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
      return mockJsonResponse({}, 404);
    };

    const analyzer = new ProjectDependencyAnalyzer(
      fs,
      'win32',
      new PackageMetadataService(store, mockFetch),
      new SecurityAuditService(mockFetch, {store, processRunner: runner}),
    );

    const firstReport = await analyzer.analyze(repo, {offline: false});
    expect(firstReport.auditSources).toContain('npm audit CLI');
    expect(firstReport.auditSources).toContain('NuGet advisory database');
    expect(firstReport.vulnerabilities.length).toBe(2);
    expect(nugetIndexFetches).toBe(1);

    // Second scan reuses cached NuGet vulnerability map from SQLite
    const secondReport = await analyzer.analyze(repo, {offline: false});
    expect(secondReport.vulnerabilities.length).toBe(2);
    expect(nugetIndexFetches).toBe(1);

    // Export helpers include Dependency Intelligence section
    const jsonExport = exportJsonDiagnosticReport({
      detections: [],
      dependencyReport: firstReport,
    });
    expect(jsonExport.dependencyReport?.projectName).toBe('Release2GraphAndAudit');

    const mdExport = exportMarkdownDiagnosticReport({
      detections: [],
      dependencyReport: firstReport,
    });
    expect(mdExport).toContain('## Project Dependencies & Security Audit: Release2GraphAndAudit');
  });

  it('builds validated dependency execution plans and executes approved updates via SSE with re-verification', async () => {
    const fs = new FakeFileSystem('win32');
    const repo = 'C:\\Repos\\ApproveDepExec';
    fs.addFile(
      `${repo}\\package.json`,
      JSON.stringify({
        name: 'approve-dep-exec',
        dependencies: {express: '^4.18.0'},
      }),
    );
    fs.addFile(
      `${repo}\\package-lock.json`,
      JSON.stringify({
        lockfileVersion: 3,
        packages: {
          '': {dependencies: {express: '^4.18.0'}},
          'node_modules/express': {version: '4.18.2'},
        },
      }),
    );

    const planCheck = buildDependencyExecutionPlan({
      planId: 'p1',
      projectPath: repo,
      dependencies: [],
      recommendations: [
        {
          id: 'rec:evil',
          packageName: '../bad pkg',
          ecosystem: 'nodejs',
          category: 'outdated',
          severity: 'info',
          currentVersion: '1.0.0',
          recommendedVersion: '1.0.1',
          explanation: 'test',
          command: 'npm install bad',
          packageManager: 'npm',
          expectedImpact: 'test',
          breakingChangeWarning: null,
          source: 'test',
          requiresUserApproval: true,
        },
        {
          id: 'rec:dep',
          packageName: 'request',
          ecosystem: 'nodejs',
          category: 'deprecated',
          severity: 'warning',
          currentVersion: '2.88.2',
          recommendedVersion: null,
          explanation: 'deprecated',
          command: 'npm view request',
          packageManager: 'npm',
          expectedImpact: 'inspect',
          breakingChangeWarning: 'deprecated',
          source: 'test',
          requiresUserApproval: true,
        },
      ],
    });
    expect(planCheck.actions[0]?.canAutoExecute).toBe(false);
    expect(planCheck.actions[1]?.canAutoExecute).toBe(false);

    const runner = new FakeProcessRunner('win32');
    runner.register('npm', ['install', 'express@4.21.2'], (req) => {
      expect(req.cwd).toBe(repo);
      // Simulate npm updating package-lock.json on disk after approved execution
      fs.addFile(
        `${repo}\\package-lock.json`,
        JSON.stringify({
          lockfileVersion: 3,
          packages: {
            '': {dependencies: {express: '^4.18.0'}},
            'node_modules/express': {version: '4.21.2'},
          },
        }),
      );
      return {
        exitCode: 0,
        stdout: 'changed 1 package in 1s\n',
        stderr: '',
        timedOut: false,
      };
    });

    const mockFetch: RegistryFetchFn = async (url) => {
      if (url.includes('registry.npmjs.org/express')) {
        return mockJsonResponse({
          'dist-tags': {latest: '4.21.2'},
          versions: {'4.21.2': {}, '4.18.2': {}},
        });
      }
      if (url.includes('advisories/bulk')) {
        return mockJsonResponse({});
      }
      return mockJsonResponse({}, 404);
    };

    const store = new SqliteStore(':memory:');
    storesToClose.push(store);
    const token = 'exec-dep-session-token';
    const allowedHosts = new Set<string>();
    const allowedOrigins = new Set<string>();
    const actionExecutor: IActionExecutor = {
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

    const app = createDevDoctorApp({
      processRunner: runner,
      fs,
      env: new FakeEnvironmentProvider({platform: 'win32'}),
      registry: new FakeRegistryReader(),
      actionExecutor,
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
      expect(report.dependencies[0]?.resolvedVersion).toBe('4.18.2');
      const expressAction = executionPlan.actions.find((a) => a.packageName === 'express');
      expect(expressAction?.canAutoExecute).toBe(true);
      expect(expressAction?.args).toEqual(['install', 'express@4.21.2']);

      // Must reject execution without explicit userApproved: true
      const unapprovedRes = await fetch(
        `${baseUrl}/api/dependencies/plans/${executionPlan.planId}/actions/${expressAction!.actionId}/execute`,
        {
          method: 'POST',
          headers: {
            Authorization: `Bearer ${token}`,
            'Content-Type': 'application/json',
          },
          body: JSON.stringify({}),
        },
      );
      expect(unapprovedRes.status).toBe(400);

      // Approved execution runs via processRunner and streams verified re-analysis via SSE
      const execRes = await fetch(
        `${baseUrl}/api/dependencies/plans/${executionPlan.planId}/actions/${expressAction!.actionId}/execute`,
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
      const sseText = await execRes.text();
      expect(sseText).toContain('"status":"verified"');
      expect(sseText).toContain('"resolvedVersion":"4.21.2"');

      // Replay must be rejected cleanly
      const replayRes = await fetch(
        `${baseUrl}/api/dependencies/plans/${executionPlan.planId}/actions/${expressAction!.actionId}/execute`,
        {
          method: 'POST',
          headers: {
            Authorization: `Bearer ${token}`,
            'Content-Type': 'application/json',
          },
          body: JSON.stringify({userApproved: true}),
        },
      );
      expect(replayRes.status).toBe(409);

      // History & exported report reflect approved update
      const installs = store.listInstallations(10);
      expect(installs[0]?.packageId).toBe('express');
      expect(installs[0]?.status).toBe('verified');

      const mdReportRes = await fetch(`${baseUrl}/api/export/report?format=markdown`, {
        headers: {Authorization: `Bearer ${token}`},
      });
      const mdJson = (await mdReportRes.json()) as {content: string};
      expect(mdJson.content).toContain('## Project Dependencies & Security Audit: ApproveDepExec');
    } finally {
      await new Promise<void>((res) => server.close(() => res()));
    }
  });
});
