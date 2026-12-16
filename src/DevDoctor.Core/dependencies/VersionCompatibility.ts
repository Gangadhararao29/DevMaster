import {compareSemver, parseSemver, satisfiesRange} from '../analysis/SemverMatcher.ts';
import type {
  CompatibilityStatus,
  Ecosystem,
  PackageMetadata,
  UpdateKind,
} from './DependencyModels.ts';

export function isPrereleaseVersion(rawVersion: string): boolean {
  const parsed = parseSemver(rawVersion);
  return parsed !== null && parsed.prerelease !== null;
}

export function sortVersionsDescending(versions: readonly string[]): string[] {
  return [...versions].sort((a, b) => {
    const sa = parseSemver(a);
    const sb = parseSemver(b);
    if (!sa && !sb) return b.localeCompare(a);
    if (!sa) return 1;
    if (!sb) return -1;
    return compareSemver(sb, sa);
  });
}

export function separateStableAndPrerelease(versions: readonly string[]): {
  latestStable: string | null;
  latestPrerelease: string | null;
  stableVersions: string[];
  prereleaseVersions: string[];
} {
  const sorted = sortVersionsDescending(versions);
  const stableVersions = sorted.filter((v) => {
    const parsed = parseSemver(v);
    return parsed !== null && parsed.prerelease === null;
  });
  const prereleaseVersions = sorted.filter((v) => {
    const parsed = parseSemver(v);
    return parsed !== null && parsed.prerelease !== null;
  });

  return {
    latestStable: stableVersions[0] ?? null,
    latestPrerelease: prereleaseVersions[0] ?? null,
    stableVersions,
    prereleaseVersions,
  };
}

export function classifyUpdate(
  currentVersion: string | null,
  targetVersion: string | null,
): UpdateKind {
  if (!currentVersion || !targetVersion) {
    return 'unknown';
  }
  const current = parseSemver(currentVersion);
  const target = parseSemver(targetVersion);
  if (!current || !target) {
    return 'unknown';
  }

  const cmp = compareSemver(target, current);
  if (cmp <= 0) {
    return 'up-to-date';
  }
  if (target.prerelease !== null) {
    return 'prerelease';
  }
  if (target.major > current.major) {
    return 'major';
  }
  if (target.minor > current.minor) {
    return 'minor';
  }
  if (target.patch > current.patch) {
    return 'patch';
  }
  // Transition from prerelease (e.g. 1.0.0-rc.1 -> 1.0.0)
  return 'patch';
}

export function satisfiesNuGetRange(
  candidateVersion: string,
  rangeExpr: string,
): boolean {
  const candidate = parseSemver(candidateVersion);
  if (!candidate) {
    return false;
  }

  const trimmed = rangeExpr.trim();
  if (!trimmed || trimmed === '*') {
    return true;
  }

  // NuGet interval notation: [1.0.0], [1.0.0, 2.0.0), (, 2.0.0], (1.0.0, )
  const bracketMatch = /^([[(])\s*([^,]*?)\s*(?:,\s*([^,\]]*?)\s*)?([)\]])$/.exec(trimmed);
  if (bracketMatch) {
    const lowerInclusive = bracketMatch[1] === '[';
    const minRaw = bracketMatch[2].trim();
    const maxRaw = bracketMatch[3]?.trim();
    const upperInclusive = bracketMatch[4] === ']';

    // Exact match: [1.0.0]
    if (maxRaw === undefined) {
      if (!lowerInclusive || !upperInclusive || !minRaw) {
        return false;
      }
      const exact = parseSemver(minRaw);
      return exact !== null && compareSemver(candidate, exact) === 0;
    }

    if (minRaw) {
      const minVer = parseSemver(minRaw);
      if (!minVer) return false;
      const cmpMin = compareSemver(candidate, minVer);
      if (lowerInclusive ? cmpMin < 0 : cmpMin <= 0) {
        return false;
      }
    }

    if (maxRaw) {
      const maxVer = parseSemver(maxRaw);
      if (!maxVer) return false;
      const cmpMax = compareSemver(candidate, maxVer);
      if (upperInclusive ? cmpMax > 0 : cmpMax >= 0) {
        return false;
      }
    }

    return true;
  }

  // NuGet floating version like 8.0.* or 8.*
  if (trimmed.includes('*')) {
    return satisfiesRange(candidateVersion, trimmed);
  }

  // Bare NuGet version "1.2.3" means minimum inclusive >= 1.2.3
  const bare = parseSemver(trimmed);
  if (!bare) {
    return false;
  }
  return compareSemver(candidate, bare) >= 0;
}

function isDynamicSpecifier(declared: string | null): boolean {
  if (!declared) return true;
  const trimmed = declared.trim().toLowerCase();
  if (!trimmed || trimmed === '*' || trimmed === 'latest' || trimmed === 'next') {
    return true;
  }
  return (
    trimmed.startsWith('workspace:') ||
    trimmed.startsWith('file:') ||
    trimmed.startsWith('link:') ||
    trimmed.startsWith('git:') ||
    trimmed.startsWith('git+') ||
    trimmed.startsWith('http://') ||
    trimmed.startsWith('https://') ||
    trimmed.startsWith('github:') ||
    trimmed.startsWith('npm:')
  );
}

export interface CompatibilityAssessment {
  readonly latestCompatibleVersion: string | null;
  readonly compatibility: CompatibilityStatus;
  readonly reason: string;
}

export function evaluatePackageCompatibility(options: {
  ecosystem: Ecosystem;
  declaredVersion: string | null;
  resolvedVersion: string | null;
  metadata: PackageMetadata | undefined;
  projectNodeConstraint: string | null;
  projectDotnetTfms: readonly string[];
}): CompatibilityAssessment {
  const {
    ecosystem,
    declaredVersion,
    resolvedVersion,
    metadata,
    projectNodeConstraint,
    projectDotnetTfms,
  } = options;

  if (!metadata || metadata.source === 'unavailable' || !metadata.latestStableVersion) {
    return {
      latestCompatibleVersion: null,
      compatibility: 'unknown',
      reason: 'Package registry metadata is unavailable; compatibility cannot be established.',
    };
  }

  const latestStable = metadata.latestStableVersion;
  const currentBaseline = resolvedVersion ?? declaredVersion;
  const stableSorted = sortVersionsDescending(
    metadata.versions.filter((v) => !isPrereleaseVersion(v)),
  );
  const candidateVersions = stableSorted.length > 0 ? stableSorted : [latestStable];

  if (ecosystem === 'nodejs') {
    if (isDynamicSpecifier(declaredVersion)) {
      return {
        latestCompatibleVersion: null,
        compatibility: 'unknown',
        reason: declaredVersion
          ? `Dynamic or non-semver specifier "${declaredVersion}" prevents reliable range compatibility verification.`
          : 'Transitive dependency has no direct range constraint; compatibility with root workspace cannot be assumed.',
      };
    }

    const declaredRange = declaredVersion!.trim();
    const compatibleCandidates = candidateVersions.filter((ver) => {
      if (!satisfiesRange(ver, declaredRange)) return false;
      const enginesNode = metadata.versionDetails?.[ver]?.enginesNode;
      if (enginesNode && projectNodeConstraint) {
        const minProjectNode = extractMinimumSemver(projectNodeConstraint);
        if (minProjectNode && !satisfiesRange(minProjectNode, enginesNode)) {
          return false;
        }
      }
      return true;
    });

    const latestCompat = compatibleCandidates[0] ?? null;

    if (latestCompat === latestStable) {
      return {
        latestCompatibleVersion: latestStable,
        compatibility: 'compatible',
        reason: `Latest stable ${latestStable} satisfies declared range "${declaredRange}".`,
      };
    }

    if (latestCompat !== null) {
      return {
        latestCompatibleVersion: latestCompat,
        compatibility: 'incompatible',
        reason: `Latest stable ${latestStable} falls outside declared range "${declaredRange}" or node engine constraints; highest compatible is ${latestCompat}.`,
      };
    }

    return {
      latestCompatibleVersion: null,
      compatibility: 'unknown',
      reason: `No published version matched declared range "${declaredRange}" in available metadata.`,
    };
  }

  // .NET / NuGet compatibility rules
  const updateAgainstCurrent = classifyUpdate(currentBaseline, latestStable);
  const isExplicitInterval =
    declaredVersion !== null && /^[[(].*[)\]]$/.test(declaredVersion.trim());

  if (isExplicitInterval && declaredVersion) {
    const inRange = candidateVersions.filter((ver) =>
      satisfiesNuGetRange(ver, declaredVersion),
    );
    const highestInRange = inRange[0] ?? null;
    if (highestInRange === latestStable) {
      return {
        latestCompatibleVersion: latestStable,
        compatibility: 'compatible',
        reason: `Latest stable ${latestStable} satisfies NuGet range "${declaredVersion}".`,
      };
    }
    if (highestInRange !== null) {
      return {
        latestCompatibleVersion: highestInRange,
        compatibility: 'incompatible',
        reason: `Latest stable ${latestStable} exceeds NuGet range "${declaredVersion}"; highest compatible is ${highestInRange}.`,
      };
    }
    return {
      latestCompatibleVersion: null,
      compatibility: 'unknown',
      reason: `No version found matching NuGet range "${declaredVersion}".`,
    };
  }

  // Without an explicit NuGet upper bound, only same-major updates can be treated as compatible
  // unless we also have TFM proof (and even then major bumps remain breaking risks).
  if (updateAgainstCurrent === 'up-to-date') {
    return {
      latestCompatibleVersion: latestStable,
      compatibility: 'compatible',
      reason: `Package is already at latest stable ${latestStable}.`,
    };
  }

  if (updateAgainstCurrent === 'patch' || updateAgainstCurrent === 'minor') {
    const latestTfms = metadata.versionDetails?.[latestStable]?.targetFrameworks;
    if (latestTfms && latestTfms.length > 0 && projectDotnetTfms.length > 0) {
      const tfmCompatible = projectDotnetTfms.some((projTfm) =>
        isNugetTfmCompatible(projTfm, latestTfms),
      );
      if (!tfmCompatible) {
        return {
          latestCompatibleVersion: null,
          compatibility: 'incompatible',
          reason: `Latest stable ${latestStable} targets [${latestTfms.join(', ')}], which may not support project TFM(s) [${projectDotnetTfms.join(', ')}].`,
        };
      }
    }

    return {
      latestCompatibleVersion: latestStable,
      compatibility: 'compatible',
      reason: `${updateAgainstCurrent.toUpperCase()} update ${latestStable} stays within the same major version.`,
    };
  }

  // Major NuGet bump without an explicit upper bound: find highest same-major compatible version
  const currentParsed = currentBaseline ? parseSemver(currentBaseline) : null;
  if (currentParsed) {
    const sameMajorCompat = candidateVersions.find((ver) => {
      const p = parseSemver(ver);
      return p !== null && p.major === currentParsed.major && compareSemver(p, currentParsed) >= 0;
    });

    if (sameMajorCompat && sameMajorCompat !== currentBaseline) {
      return {
        latestCompatibleVersion: sameMajorCompat,
        compatibility: 'unknown',
        reason: `Latest stable ${latestStable} is a major upgrade; compatibility of major version cannot be assumed automatically (same-major update ${sameMajorCompat} is available).`,
      };
    }
  }

  return {
    latestCompatibleVersion: null,
    compatibility: 'unknown',
    reason: `Latest stable ${latestStable} is a major upgrade or lacks explicit range bounds; compatibility is marked unknown.`,
  };
}

function extractMinimumSemver(expr: string): string | null {
  const match = /(\d+(?:\.\d+){0,2})/.exec(expr);
  if (!match) return null;
  const parts = match[1].split('.');
  while (parts.length < 3) parts.push('0');
  return parts.join('.');
}

function isNugetTfmCompatible(
  projectTfm: string,
  packageTfms: readonly string[],
): boolean {
  const normProj = projectTfm.toLowerCase();
  const projMatch = /^net(\d+)\.(\d+)/.exec(normProj);
  if (!projMatch) {
    return packageTfms.some((t) => t.toLowerCase() === normProj);
  }
  const projMaj = Number.parseInt(projMatch[1], 10);
  const projMin = Number.parseInt(projMatch[2], 10);

  return packageTfms.some((raw) => {
    const lower = raw.toLowerCase();
    if (lower.startsWith('netstandard')) return true;
    const pkgMatch = /^net(\d+)\.(\d+)/.exec(lower);
    if (!pkgMatch) return false;
    const pkgMaj = Number.parseInt(pkgMatch[1], 10);
    const pkgMin = Number.parseInt(pkgMatch[2], 10);
    return pkgMaj < projMaj || (pkgMaj === projMaj && pkgMin <= projMin);
  });
}
