import {parseSemver, satisfiesRange} from '../analysis/SemverMatcher.ts';
import type {
  DependencyAnalysisSummary,
  DependencyStatus,
  NormalizedDependency,
  PackageMetadata,
  ParsedLockfileEntry,
  ParsedManifestDependency,
  ProjectDependencyContext,
  UpdateKind,
  VulnerabilityFinding,
} from './DependencyModels.ts';
import {classifyUpdate, evaluatePackageCompatibility} from './VersionCompatibility.ts';

const UNRESOLVED_TFM_MARKER = '$(UNRESOLVED_TARGET_FRAMEWORK)';

export function buildNormalizedInventory(
  context: ProjectDependencyContext,
  metadataByKey: ReadonlyMap<string, PackageMetadata>,
): NormalizedDependency[] {
  const dependencies: NormalizedDependency[] = [];

  // Map lockfile entries by ecosystem + lowerName
  const lockByKey = new Map<string, ParsedLockfileEntry[]>();
  for (const lock of context.lockfileEntries) {
    const key = `${lock.ecosystem}:${lock.name.toLowerCase()}`;
    const list = lockByKey.get(key) ?? [];
    list.push(lock);
    lockByKey.set(key, list);
  }

  // Collect per-directory .NET TFMs for transitive .NET lockfile entries
  const dotnetTfmsByDir = new Map<string, Set<string>>();
  for (const dep of context.manifestDependencies) {
    if (dep.ecosystem !== 'dotnet') continue;
    const dir = dep.manifestDir ?? dirnameFromRel(dep.sourceManifest);
    const set = dotnetTfmsByDir.get(dir) ?? new Set<string>();
    for (const tfm of dep.targetFrameworks ?? []) {
      set.add(tfm);
    }
    dotnetTfmsByDir.set(dir, set);
  }

  const matchedLockEntries = new Set<ParsedLockfileEntry>();
  const seenIds = new Set<string>();

  // 1. Direct manifest dependencies (paired with scoped lockfile resolved version when present)
  for (const manifestDep of context.manifestDependencies) {
    const key = `${manifestDep.ecosystem}:${manifestDep.name.toLowerCase()}`;
    const lockCandidates = lockByKey.get(key) ?? [];
    const directLock = findMatchingLockfileEntry(manifestDep, lockCandidates);
    if (directLock) {
      matchedLockEntries.add(directLock);
    }

    const meta = metadataByKey.get(key);
    const resolvedVersion = directLock?.resolvedVersion ?? null;
    const baselineVersion =
      resolvedVersion ?? extractBaselineFromDeclared(manifestDep.declaredVersion);

    const rawTfms =
      manifestDep.targetFrameworks && manifestDep.targetFrameworks.length > 0
        ? manifestDep.targetFrameworks
        : manifestDep.sourceManifest === 'Directory.Packages.props' ||
            manifestDep.sourceManifest.endsWith('/Directory.Packages.props')
          ? context.dotnetTargetFrameworks
          : [];
    const hasUnresolvedTfm = rawTfms.includes(UNRESOLVED_TFM_MARKER);
    const cleanTfms = rawTfms.filter((t) => t !== UNRESOLVED_TFM_MARKER);

    const manifestDir =
      manifestDep.manifestDir ?? dirnameFromManifest(manifestDep.sourceManifest);
    const scopedNodeConstraint =
      manifestDep.nodeEngineConstraint !== undefined
        ? manifestDep.nodeEngineConstraint
        : context.nodeEngineConstraintsByDir
          ? (context.nodeEngineConstraintsByDir[manifestDir] ?? null)
          : context.nodeEngineConstraint;

    const compat = evaluatePackageCompatibility({
      ecosystem: manifestDep.ecosystem,
      declaredVersion: manifestDep.declaredVersion,
      resolvedVersion,
      metadata: meta,
      projectNodeConstraint: scopedNodeConstraint,
      projectDotnetTfms: cleanTfms,
      unresolvedVersionExpression: manifestDep.unresolvedVersionExpression,
      hasUnresolvedTargetFramework: hasUnresolvedTfm,
    });

    const latestStable = meta?.latestStableVersion ?? null;
    const updateKind: UpdateKind =
      baselineVersion && latestStable
        ? classifyUpdate(baselineVersion, latestStable)
        : 'unknown';

    const govDir =
      manifestDep.workspaceRootDir ??
      manifestDep.manifestDir ??
      dirnameFromManifest(manifestDep.sourceManifest);

    const status = computeDependencyStatus({
      deprecatedMessage: meta?.deprecatedMessage ?? null,
      resolvedVersion,
      hasMissingLockfile: hasMissingLockfileForScope(
        context,
        manifestDep.ecosystem,
        govDir,
      ),
      metadataSource: meta?.source ?? 'unavailable',
      updateKind,
    });

    let id = `${key}:${manifestDep.sourceManifest}`;
    if (seenIds.has(id)) {
      let suffix = 2;
      while (seenIds.has(`${id}#${suffix}`)) suffix += 1;
      id = `${id}#${suffix}`;
    }
    seenIds.add(id);

    dependencies.push({
      id,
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

  // 2. Remaining lockfile entries (transitive or unmatched lockfile-only entries)
  const emittedLockKeys = new Set<string>();
  for (const lock of context.lockfileEntries) {
    if (matchedLockEntries.has(lock)) {
      continue;
    }

    const key = `${lock.ecosystem}:${lock.name.toLowerCase()}`;
    const lockDedupe = `${lock.lockfilePath}|${lock.workspaceDir ?? ''}|${key}@${lock.resolvedVersion}`;
    if (emittedLockKeys.has(lockDedupe)) {
      continue;
    }
    emittedLockKeys.add(lockDedupe);

    const meta = metadataByKey.get(key);
    const lockDir = lock.lockfileDir ?? dirnameFromRel(lock.lockfilePath);
    const scopedTfms =
      lock.ecosystem === 'dotnet'
        ? [...(dotnetTfmsByDir.get(lockDir) ?? context.dotnetTargetFrameworks)]
        : [];
    const hasUnresolvedTfm = scopedTfms.includes(UNRESOLVED_TFM_MARKER);
    const cleanTfms = scopedTfms.filter((t) => t !== UNRESOLVED_TFM_MARKER);

    const lockScopeDir = lock.workspaceDir ?? lockDir;
    const scopedNodeConstraint = context.nodeEngineConstraintsByDir
      ? (context.nodeEngineConstraintsByDir[lockScopeDir] ??
          context.nodeEngineConstraintsByDir[lockDir] ??
          null)
      : context.nodeEngineConstraint;

    const compat = evaluatePackageCompatibility({
      ecosystem: lock.ecosystem,
      declaredVersion: lock.requestedVersion ?? null,
      resolvedVersion: lock.resolvedVersion,
      metadata: meta,
      projectNodeConstraint: scopedNodeConstraint,
      projectDotnetTfms: cleanTfms,
      hasUnresolvedTargetFramework: hasUnresolvedTfm,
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

    const idSuffix =
      lock.workspaceDir && lock.workspaceDir !== lockDir
        ? `${lock.lockfilePath}:${lock.workspaceDir}`
        : lock.lockfilePath;

    dependencies.push({
      id: `${key}@${lock.resolvedVersion}:${idSuffix}`,
      name: lock.name,
      ecosystem: lock.ecosystem,
      packageManager:
        lock.packageManager ??
        (lock.ecosystem === 'dotnet' ? 'nuget' : context.packageManagers[0] ?? 'npm'),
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

function findMatchingLockfileEntry(
  manifestDep: ParsedManifestDependency,
  candidates: readonly ParsedLockfileEntry[],
): ParsedLockfileEntry | undefined {
  if (candidates.length === 0) return undefined;

  const manifestDir =
    manifestDep.manifestDir ?? dirnameFromManifest(manifestDep.sourceManifest);
  const govDir = manifestDep.workspaceRootDir ?? manifestDir;

  // Filter strictly to the lockfile governing this manifest's directory/workspace
  const scoped = candidates.filter((lock) => {
    const lockDir = lock.lockfileDir ?? dirnameFromRel(lock.lockfilePath);
    if (manifestDep.ecosystem === 'dotnet') {
      return lockDir === manifestDir;
    }
    return lockDir === govDir;
  });

  if (scoped.length === 0) {
    return undefined;
  }

  // 1. Exact workspace directory match
  const exactWorkspaceMatches = scoped.filter(
    (l) => (l.workspaceDir ?? l.lockfileDir ?? dirnameFromRel(l.lockfilePath)) === manifestDir,
  );

  // 2. Hoisted workspace-root fallback ONLY when govDir !== manifestDir (established workspace member)
  const hoistedMatches =
    exactWorkspaceMatches.length === 0 && govDir !== manifestDir
      ? scoped.filter(
          (l) => (l.workspaceDir ?? l.lockfileDir ?? dirnameFromRel(l.lockfilePath)) === govDir,
        )
      : [];

  const pool = exactWorkspaceMatches.length > 0 ? exactWorkspaceMatches : hoistedMatches;
  if (pool.length === 0) {
    return undefined;
  }

  if (pool.length === 1) {
    return pool[0];
  }

  // Disambiguate multiple entries in the same workspace/lockfile (e.g. yarn.lock descriptors)
  const declared = manifestDep.declaredVersion?.trim();
  if (declared) {
    const exactReqMatch = pool.find(
      (l) =>
        l.requestedVersion === declared ||
        l.requestedVersions?.includes(declared),
    );
    if (exactReqMatch) return exactReqMatch;

    if (manifestDep.ecosystem === 'nodejs') {
      const rangeMatch = pool.find((l) => satisfiesRange(l.resolvedVersion, declared));
      if (rangeMatch) return rangeMatch;
    }
  }

  return pool.find((l) => l.classification === 'direct') ?? pool[0];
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

function dirnameFromManifest(sourceManifest: string): string {
  const clean = sourceManifest.split(' (')[0]?.trim() ?? sourceManifest;
  return dirnameFromRel(clean);
}

function dirnameFromRel(relPath: string): string {
  const normalized = relPath.replaceAll('\\', '/');
  const idx = normalized.lastIndexOf('/');
  return idx > 0 ? normalized.slice(0, idx) : '';
}

function extractBaselineFromDeclared(declared: string | null): string | null {
  if (!declared || declared.includes('$(')) return null;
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

function hasMissingLockfileForScope(
  context: ProjectDependencyContext,
  ecosystem: 'nodejs' | 'dotnet',
  govDir: string,
): boolean {
  return context.missingLockfiles.some((m) => {
    const isDotnetLock = m.endsWith('packages.lock.json');
    if (ecosystem === 'dotnet' && !isDotnetLock) return false;
    if (ecosystem === 'nodejs' && isDotnetLock) return false;
    return dirnameFromRel(m) === govDir;
  });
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
