import {parseSemver} from '../analysis/SemverMatcher.ts';
import type {
  DependencyAnalysisSummary,
  DependencyStatus,
  NormalizedDependency,
  PackageMetadata,
  ProjectDependencyContext,
  UpdateKind,
  VulnerabilityFinding,
} from './DependencyModels.ts';
import {classifyUpdate, evaluatePackageCompatibility} from './VersionCompatibility.ts';

export function buildNormalizedInventory(
  context: ProjectDependencyContext,
  metadataByKey: ReadonlyMap<string, PackageMetadata>,
): NormalizedDependency[] {
  const dependencies: NormalizedDependency[] = [];

  // Map lockfile entries by ecosystem + lowerName
  const lockByKey = new Map<
    string,
    Array<(typeof context.lockfileEntries)[number]>
  >();
  for (const lock of context.lockfileEntries) {
    const key = `${lock.ecosystem}:${lock.name.toLowerCase()}`;
    const list = lockByKey.get(key) ?? [];
    list.push(lock);
    lockByKey.set(key, list);
  }

  const matchedLockKeys = new Set<string>();

  // 1. Direct manifest dependencies (paired with lockfile resolved version when present)
  for (const manifestDep of context.manifestDependencies) {
    const key = `${manifestDep.ecosystem}:${manifestDep.name.toLowerCase()}`;
    const lockMatches = lockByKey.get(key) ?? [];
    const directLock =
      lockMatches.find((l) => l.classification === 'direct') ?? lockMatches[0];
    if (directLock) {
      matchedLockKeys.add(`${key}@${directLock.resolvedVersion}`);
    }

    const meta = metadataByKey.get(key);
    const resolvedVersion = directLock?.resolvedVersion ?? null;
    const baselineVersion =
      resolvedVersion ?? extractBaselineFromDeclared(manifestDep.declaredVersion);

    const compat = evaluatePackageCompatibility({
      ecosystem: manifestDep.ecosystem,
      declaredVersion: manifestDep.declaredVersion,
      resolvedVersion,
      metadata: meta,
      projectNodeConstraint: context.nodeEngineConstraint,
      projectDotnetTfms:
        manifestDep.targetFrameworks && manifestDep.targetFrameworks.length > 0
          ? manifestDep.targetFrameworks
          : context.dotnetTargetFrameworks,
    });

    const latestStable = meta?.latestStableVersion ?? null;
    const updateKind: UpdateKind =
      baselineVersion && latestStable
        ? classifyUpdate(baselineVersion, latestStable)
        : 'unknown';

    const status = computeDependencyStatus({
      deprecatedMessage: meta?.deprecatedMessage ?? null,
      resolvedVersion,
      hasMissingLockfile: hasMissingLockfileForEcosystem(context, manifestDep.ecosystem),
      metadataSource: meta?.source ?? 'unavailable',
      updateKind,
    });

    dependencies.push({
      id: `${key}:${manifestDep.sourceManifest}`,
      name: manifestDep.name,
      ecosystem: manifestDep.ecosystem,
      packageManager: manifestDep.packageManager,
      declaredVersion: manifestDep.declaredVersion,
      resolvedVersion,
      latestStableVersion: latestStable,
      latestPrereleaseVersion: meta?.latestPrereleaseVersion ?? null,
      latestCompatibleVersion: compat.latestCompatibleVersion,
      classification: 'direct',
      scope: manifestDep.scope,
      sourceManifest: manifestDep.sourceManifest,
      lockfilePath: directLock?.lockfilePath ?? null,
      ...(manifestDep.centrallyManaged ? {centrallyManaged: true} : {}),
      updateKind,
      compatibility: compat.compatibility,
      compatibilityReason: compat.reason,
      deprecatedMessage: meta?.deprecatedMessage ?? null,
      status,
      metadataSource: meta?.source ?? 'unavailable',
      isStale: meta?.isStale ?? false,
      parentPackages: [],
    });
  }

  // 2. Remaining lockfile entries (mostly transitive, or direct lockfile-only entries)
  for (const lock of context.lockfileEntries) {
    const key = `${lock.ecosystem}:${lock.name.toLowerCase()}`;
    const lockDedupe = `${key}@${lock.resolvedVersion}`;
    if (matchedLockKeys.has(lockDedupe)) {
      continue;
    }
    matchedLockKeys.add(lockDedupe);

    const meta = metadataByKey.get(key);
    const compat = evaluatePackageCompatibility({
      ecosystem: lock.ecosystem,
      declaredVersion: lock.requestedVersion ?? null,
      resolvedVersion: lock.resolvedVersion,
      metadata: meta,
      projectNodeConstraint: context.nodeEngineConstraint,
      projectDotnetTfms: context.dotnetTargetFrameworks,
    });

    const latestStable = meta?.latestStableVersion ?? null;
    const updateKind: UpdateKind = latestStable
      ? classifyUpdate(lock.resolvedVersion, latestStable)
      : 'unknown';

    const status = computeDependencyStatus({
      deprecatedMessage: meta?.deprecatedMessage ?? null,
      resolvedVersion: lock.resolvedVersion,
      hasMissingLockfile: false,
      metadataSource: meta?.source ?? 'unavailable',
      updateKind,
    });

    dependencies.push({
      id: `${key}@${lock.resolvedVersion}:${lock.lockfilePath}`,
      name: lock.name,
      ecosystem: lock.ecosystem,
      packageManager: lock.ecosystem === 'dotnet' ? 'nuget' : context.packageManagers[0] ?? 'npm',
      declaredVersion: lock.requestedVersion ?? null,
      resolvedVersion: lock.resolvedVersion,
      latestStableVersion: latestStable,
      latestPrereleaseVersion: meta?.latestPrereleaseVersion ?? null,
      latestCompatibleVersion: compat.latestCompatibleVersion,
      classification: lock.classification,
      scope: lock.scope,
      sourceManifest: lock.lockfilePath,
      lockfilePath: lock.lockfilePath,
      updateKind,
      compatibility: compat.compatibility,
      compatibilityReason: compat.reason,
      deprecatedMessage: meta?.deprecatedMessage ?? null,
      status,
      metadataSource: meta?.source ?? 'unavailable',
      isStale: meta?.isStale ?? false,
      parentPackages: lock.parentPackages ?? [],
    });
  }

  return dependencies.sort((a, b) => {
    if (a.classification !== b.classification) {
      return a.classification === 'direct' ? -1 : 1;
    }
    return a.name.localeCompare(b.name);
  });
}

export function buildDependencySummary(
  dependencies: readonly NormalizedDependency[],
  vulnerabilities: readonly VulnerabilityFinding[],
): DependencyAnalysisSummary {
  return {
    total: dependencies.length,
    direct: dependencies.filter((d) => d.classification === 'direct').length,
    transitive: dependencies.filter((d) => d.classification === 'transitive').length,
    outdated: dependencies.filter((d) => d.status === 'outdated').length,
    upToDate: dependencies.filter((d) => d.status === 'up-to-date').length,
    majorUpdates: dependencies.filter((d) => d.updateKind === 'major').length,
    minorUpdates: dependencies.filter((d) => d.updateKind === 'minor').length,
    patchUpdates: dependencies.filter((d) => d.updateKind === 'patch').length,
    deprecated: dependencies.filter((d) => d.deprecatedMessage !== null).length,
    compatibleUpdates: dependencies.filter(
      (d) => d.status === 'outdated' && d.compatibility === 'compatible',
    ).length,
    unknownCompatibility: dependencies.filter((d) => d.compatibility === 'unknown').length,
    vulnerabilitiesTotal: vulnerabilities.length,
    criticalOrHighVulnerabilities: vulnerabilities.filter(
      (v) => v.severity === 'critical' || v.severity === 'high',
    ).length,
  };
}

function extractBaselineFromDeclared(declared: string | null): string | null {
  if (!declared) return null;
  const match = /(\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?)/.exec(declared);
  if (match && parseSemver(match[1])) {
    return match[1];
  }
  const shortMatch = /(\d+\.\d+)/.exec(declared);
  if (shortMatch) {
    const padded = `${shortMatch[1]}.0`;
    return parseSemver(padded) ? padded : null;
  }
  return null;
}

function hasMissingLockfileForEcosystem(
  context: ProjectDependencyContext,
  ecosystem: 'nodejs' | 'dotnet',
): boolean {
  return context.missingLockfiles.some((m) =>
    ecosystem === 'dotnet' ? m.endsWith('packages.lock.json') : !m.endsWith('packages.lock.json'),
  );
}

function computeDependencyStatus(options: {
  deprecatedMessage: string | null;
  resolvedVersion: string | null;
  hasMissingLockfile: boolean;
  metadataSource: 'live' | 'cache-stale' | 'unavailable';
  updateKind: UpdateKind;
}): DependencyStatus {
  if (options.deprecatedMessage) {
    return 'deprecated';
  }
  if (options.updateKind === 'patch' || options.updateKind === 'minor' || options.updateKind === 'major') {
    return 'outdated';
  }
  if (options.updateKind === 'up-to-date') {
    return 'up-to-date';
  }
  if (!options.resolvedVersion && options.hasMissingLockfile) {
    return 'missing-lockfile';
  }
  return 'unknown';
}
