import {compareSemver, parseSemver, satisfiesRange} from '../analysis/SemverMatcher.ts';
import type {
  CompatibilityStatus,
  Ecosystem,
  PackageMetadata,
  UpdateKind,
} from './DependencyModels.ts';

export interface NuGetVersion {
  readonly major: number;
  readonly minor: number;
  readonly patch: number;
  readonly revision: number;
  readonly prerelease: string | null;
}

export function parseNuGetVersion(raw: string): NuGetVersion | null {
  const cleaned = raw.trim().replace(/^v/i, '').split('+')[0] ?? '';
  if (!cleaned || cleaned.includes('$(') || cleaned.includes('*')) {
    return null;
  }
  const match = /^(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?(?:-([A-Za-z0-9.-]+))?$/.exec(
    cleaned,
  );
  if (!match) {
    return null;
  }
  return {
    major: Number.parseInt(match[1], 10),
    minor: match[2] !== undefined ? Number.parseInt(match[2], 10) : 0,
    patch: match[3] !== undefined ? Number.parseInt(match[3], 10) : 0,
    revision: match[4] !== undefined ? Number.parseInt(match[4], 10) : 0,
    prerelease: match[5] ?? null,
  };
}

export function compareNuGetVersion(a: NuGetVersion, b: NuGetVersion): number {
  if (a.major !== b.major) return a.major - b.major;
  if (a.minor !== b.minor) return a.minor - b.minor;
  if (a.patch !== b.patch) return a.patch - b.patch;
  if (a.revision !== b.revision) return a.revision - b.revision;
  if (a.prerelease === b.prerelease) return 0;
  if (a.prerelease === null) return 1;
  if (b.prerelease === null) return -1;

  const aParts = a.prerelease.split('.');
  const bParts = b.prerelease.split('.');
  const len = Math.max(aParts.length, bParts.length);
  for (let i = 0; i < len; i += 1) {
    const ap = aParts[i];
    const bp = bParts[i];
    if (ap === undefined) return -1;
    if (bp === undefined) return 1;
    const aNum = /^\d+$/.test(ap) ? Number.parseInt(ap, 10) : null;
    const bNum = /^\d+$/.test(bp) ? Number.parseInt(bp, 10) : null;
    if (aNum !== null && bNum !== null) {
      if (aNum !== bNum) return aNum - bNum;
    } else if (aNum !== null) {
      return -1;
    } else if (bNum !== null) {
      return 1;
    } else {
      const cmp = ap.toLowerCase().localeCompare(bp.toLowerCase());
      if (cmp !== 0) return cmp;
    }
  }
  return 0;
}

export function isPrereleaseVersion(rawVersion: string): boolean {
  const nuget = parseNuGetVersion(rawVersion);
  if (nuget) {
    return nuget.prerelease !== null;
  }
  const parsed = parseSemver(rawVersion);
  return parsed !== null && parsed.prerelease !== null;
}

export function sortVersionsDescending(versions: readonly string[]): string[] {
  return [...versions].sort((a, b) => {
    const na = parseNuGetVersion(a);
    const nb = parseNuGetVersion(b);
    if (na && nb) {
      return compareNuGetVersion(nb, na);
    }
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
    const parsed = parseNuGetVersion(v) ?? parseSemver(v);
    return parsed !== null && parsed.prerelease === null;
  });
  const prereleaseVersions = sorted.filter((v) => {
    const parsed = parseNuGetVersion(v) ?? parseSemver(v);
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
  const currentN = parseNuGetVersion(currentVersion);
  const targetN = parseNuGetVersion(targetVersion);
  if (currentN && targetN) {
    const cmp = compareNuGetVersion(targetN, currentN);
    if (cmp <= 0) {
      return 'up-to-date';
    }
    if (targetN.prerelease !== null) {
      return 'prerelease';
    }
    if (targetN.major > currentN.major) {
      return 'major';
    }
    if (targetN.minor > currentN.minor) {
      return 'minor';
    }
    if (targetN.patch > currentN.patch || targetN.revision > currentN.revision) {
      return 'patch';
    }
    return 'patch';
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

interface FloatingSpec {
  readonly allowPrerelease: boolean;
  readonly fixedParts: readonly number[];
  readonly prereleasePrefix: string | null;
}

function parseNuGetFloatingSpec(expr: string): FloatingSpec | null {
  const trimmed = expr.trim();
  if (!trimmed.includes('*') || trimmed.includes('$(')) {
    return null;
  }

  if (trimmed === '*') {
    return {allowPrerelease: false, fixedParts: [], prereleasePrefix: null};
  }
  if (trimmed === '*-*') {
    return {allowPrerelease: true, fixedParts: [], prereleasePrefix: null};
  }

  // e.g. 8.*, 8.0.*, 8.0.1.*, 8.0.*-*, 8.0.0-*, 8.0.0-rc.*
  const dashIdx = trimmed.indexOf('-');
  const versionPart = dashIdx >= 0 ? trimmed.slice(0, dashIdx) : trimmed;
  const prePart = dashIdx >= 0 ? trimmed.slice(dashIdx + 1) : null;

  const segments = versionPart.split('.');
  if (segments.length === 0 || segments.length > 4) {
    return null;
  }

  const fixedParts: number[] = [];
  let sawStar = false;
  for (let i = 0; i < segments.length; i += 1) {
    const seg = segments[i]!;
    if (seg === '*') {
      if (i !== segments.length - 1) return null;
      sawStar = true;
    } else if (/^\d+$/.test(seg)) {
      if (sawStar) return null;
      fixedParts.push(Number.parseInt(seg, 10));
    } else {
      return null;
    }
  }

  if (!sawStar && prePart === null) {
    return null;
  }

  if (prePart !== null) {
    if (!prePart.includes('*')) return null;
    const prefix = prePart.slice(0, prePart.indexOf('*'));
    return {
      allowPrerelease: true,
      fixedParts,
      prereleasePrefix: prefix || null,
    };
  }

  return {
    allowPrerelease: false,
    fixedParts,
    prereleasePrefix: null,
  };
}

function satisfiesNuGetFloating(candidate: NuGetVersion, spec: FloatingSpec): boolean {
  if (!spec.allowPrerelease && candidate.prerelease !== null) {
    return false;
  }

  const candParts = [candidate.major, candidate.minor, candidate.patch, candidate.revision];
  for (let i = 0; i < spec.fixedParts.length; i += 1) {
    if (candParts[i] !== spec.fixedParts[i]) {
      return false;
    }
  }

  if (spec.prereleasePrefix !== null) {
    if (candidate.prerelease === null) {
      return true;
    }
    return candidate.prerelease.toLowerCase().startsWith(spec.prereleasePrefix.toLowerCase());
  }

  return true;
}

function resolveFloatingLowerBound(raw: string): NuGetVersion | null {
  const direct = parseNuGetVersion(raw);
  if (direct) return direct;
  const spec = parseNuGetFloatingSpec(raw);
  if (!spec) return null;
  return {
    major: spec.fixedParts[0] ?? 0,
    minor: spec.fixedParts[1] ?? 0,
    patch: spec.fixedParts[2] ?? 0,
    revision: spec.fixedParts[3] ?? 0,
    prerelease: spec.allowPrerelease ? '0' : null,
  };
}

function resolveFloatingExclusiveUpperBound(raw: string): NuGetVersion | null {
  const spec = parseNuGetFloatingSpec(raw);
  if (!spec || spec.fixedParts.length === 0) return null;
  const parts = [
    spec.fixedParts[0] ?? 0,
    spec.fixedParts[1] ?? 0,
    spec.fixedParts[2] ?? 0,
    spec.fixedParts[3] ?? 0,
  ];
  const lastIdx = spec.fixedParts.length - 1;
  parts[lastIdx] += 1;
  return {
    major: parts[0],
    minor: parts[1],
    patch: parts[2],
    revision: parts[3],
    prerelease: null,
  };
}

export function satisfiesNuGetRange(
  candidateVersion: string,
  rangeExpr: string,
): boolean {
  const trimmed = rangeExpr.trim();
  if (!trimmed || trimmed.includes('$(')) {
    return false;
  }

  const candidate = parseNuGetVersion(candidateVersion);
  if (!candidate) {
    return false;
  }

  // NuGet interval notation: [1.0.0], [1.0.0, 2.0.0), (, 2.0.0], (1.0.0, ), [1.0.*, 2.0.0)
  const bracketMatch = /^([[(])\s*([^,]*?)\s*(?:,\s*([^,\]]*?)\s*)?([)\]])$/.exec(trimmed);
  if (bracketMatch) {
    const lowerInclusive = bracketMatch[1] === '[';
    const minRaw = bracketMatch[2].trim();
    const maxRaw = bracketMatch[3]?.trim();
    const upperInclusive = bracketMatch[4] === ']';

    // Exact match: [1.0.0] or floating exact [1.0.*]
    if (maxRaw === undefined) {
      if (!lowerInclusive || !upperInclusive || !minRaw) {
        return false;
      }
      const floatSpec = parseNuGetFloatingSpec(minRaw);
      if (floatSpec) {
        return satisfiesNuGetFloating(candidate, floatSpec);
      }
      const exact = parseNuGetVersion(minRaw);
      return exact !== null && compareNuGetVersion(candidate, exact) === 0;
    }

    if (minRaw) {
      const minVer = resolveFloatingLowerBound(minRaw);
      if (!minVer) return false;
      const cmpMin = compareNuGetVersion(candidate, minVer);
      if (lowerInclusive ? cmpMin < 0 : cmpMin <= 0) {
        return false;
      }
    }

    if (maxRaw) {
      const maxFloat = parseNuGetFloatingSpec(maxRaw);
      if (maxFloat) {
        if (upperInclusive) {
          const exclusiveNext = resolveFloatingExclusiveUpperBound(maxRaw);
          if (exclusiveNext && compareNuGetVersion(candidate, exclusiveNext) >= 0) {
            return false;
          }
        } else {
          const lowerOfFloat = resolveFloatingLowerBound(maxRaw);
          if (lowerOfFloat && compareNuGetVersion(candidate, lowerOfFloat) >= 0) {
            return false;
          }
        }
      } else {
        const maxVer = parseNuGetVersion(maxRaw);
        if (!maxVer) return false;
        const cmpMax = compareNuGetVersion(candidate, maxVer);
        if (upperInclusive ? cmpMax > 0 : cmpMax >= 0) {
          return false;
        }
      }
    }

    return true;
  }

  // NuGet floating version like *, 8.0.*, 8.*, 8.0.0-*
  const floatSpec = parseNuGetFloatingSpec(trimmed);
  if (floatSpec) {
    return satisfiesNuGetFloating(candidate, floatSpec);
  }

  // Bare NuGet version "1.2.3" means minimum inclusive >= 1.2.3 (stable unless prerelease declared)
  const bare = parseNuGetVersion(trimmed);
  if (!bare) {
    return false;
  }
  if (bare.prerelease === null && candidate.prerelease !== null) {
    return false;
  }
  return compareNuGetVersion(candidate, bare) >= 0;
}

export type ParsedTfm =
  | {
      readonly family: 'netcore';
      readonly major: number;
      readonly minor: number;
      readonly platform: string | null;
      readonly osVersion: readonly number[] | null;
    }
  | {
      readonly family: 'netstandard';
      readonly major: number;
      readonly minor: number;
    }
  | {
      readonly family: 'netframework';
      readonly version: readonly number[];
    }
  | {
      readonly family: 'any';
    }
  | {
      readonly family: 'unknown';
      readonly raw: string;
    };

export function parseNuGetTfm(rawTfm: string): ParsedTfm {
  const trimmed = rawTfm.trim();
  if (!trimmed || trimmed.includes('$(')) {
    return {family: 'unknown', raw: rawTfm};
  }

  const lower = trimmed.toLowerCase();
  if (lower === 'any' || lower === 'agnostic') {
    return {family: 'any'};
  }

  // Long NuGet Registration names: .NETCoreApp8.0, .NETStandard2.0, .NETFramework4.7.2, .NETCoreApp8.0-windows7.0
  const longCore = /^\.netcoreapp(?:,version=v)?(\d+)\.(\d+)(?:-([a-z0-9_]+?)(\d+(?:\.\d+)*)?)?$/i.exec(
    lower,
  );
  if (longCore) {
    return {
      family: 'netcore',
      major: Number.parseInt(longCore[1], 10),
      minor: Number.parseInt(longCore[2], 10),
      platform: normalizeTfmPlatform(longCore[3]),
      osVersion: parseVersionTuple(longCore[4]),
    };
  }

  const longStd = /^\.netstandard(?:,version=v)?(\d+)\.(\d+)$/i.exec(lower);
  if (longStd) {
    return {
      family: 'netstandard',
      major: Number.parseInt(longStd[1], 10),
      minor: Number.parseInt(longStd[2], 10),
    };
  }

  const longFx = /^\.netframework(?:,version=v)?(\d+)\.(\d+)(?:\.(\d+))?$/i.exec(lower);
  if (longFx) {
    return {
      family: 'netframework',
      version: [
        Number.parseInt(longFx[1], 10),
        Number.parseInt(longFx[2], 10),
        longFx[3] ? Number.parseInt(longFx[3], 10) : 0,
      ],
    };
  }

  // Short .NET Standard: netstandard1.0 .. netstandard2.1
  const stdMatch = /^netstandard(\d+)\.(\d+)$/i.exec(lower);
  if (stdMatch) {
    return {
      family: 'netstandard',
      major: Number.parseInt(stdMatch[1], 10),
      minor: Number.parseInt(stdMatch[2], 10),
    };
  }

  // Short .NET Core App: netcoreapp1.0 .. netcoreapp3.1
  const coreAppMatch = /^netcoreapp(\d+)\.(\d+)$/i.exec(lower);
  if (coreAppMatch) {
    return {
      family: 'netcore',
      major: Number.parseInt(coreAppMatch[1], 10),
      minor: Number.parseInt(coreAppMatch[2], 10),
      platform: null,
      osVersion: null,
    };
  }

  // Modern .NET 5+ (with optional platform & OS version): net8.0, net8.0-windows, net8.0-windows10.0.19041.0, net9.0-android34.0
  const modernMatch = /^net(\d+)\.(\d+)(?:-([a-z][a-z0-9_]*?)(\d+(?:\.\d+)*)?)?$/i.exec(lower);
  if (modernMatch) {
    const major = Number.parseInt(modernMatch[1], 10);
    const minor = Number.parseInt(modernMatch[2], 10);
    // e.g. net4.8 is legacy .NET Framework
    if (major <= 4 && !modernMatch[3]) {
      return {
        family: 'netframework',
        version: [major, minor, 0],
      };
    }
    if (major >= 5) {
      return {
        family: 'netcore',
        major,
        minor,
        platform: normalizeTfmPlatform(modernMatch[3]),
        osVersion: parseVersionTuple(modernMatch[4]),
      };
    }
    return {family: 'unknown', raw: rawTfm};
  }

  // Legacy .NET Framework compact form: net11, net20, net35, net40, net45, net451, net462, net472, net48, net481
  const fxCompact = /^net([1-4])(\d)(\d)?$/i.exec(lower);
  if (fxCompact) {
    return {
      family: 'netframework',
      version: [
        Number.parseInt(fxCompact[1], 10),
        Number.parseInt(fxCompact[2], 10),
        fxCompact[3] ? Number.parseInt(fxCompact[3], 10) : 0,
      ],
    };
  }

  return {family: 'unknown', raw: rawTfm};
}

function normalizeTfmPlatform(raw: string | undefined): string | null {
  if (!raw) return null;
  return raw.trim().toLowerCase() || null;
}

function parseVersionTuple(raw: string | undefined): readonly number[] | null {
  if (!raw) return null;
  const parts = raw
    .split('.')
    .map((p) => Number.parseInt(p, 10))
    .filter((n) => Number.isFinite(n));
  return parts.length > 0 ? parts : null;
}

function compareNumericTuple(a: readonly number[], b: readonly number[]): number {
  const len = Math.max(a.length, b.length);
  for (let i = 0; i < len; i += 1) {
    const av = a[i] ?? 0;
    const bv = b[i] ?? 0;
    if (av !== bv) return av - bv;
  }
  return 0;
}

function maxNetStandardForNetFramework(version: readonly number[]): readonly number[] | null {
  if (compareNumericTuple(version, [4, 6, 1]) >= 0) return [2, 0];
  if (compareNumericTuple(version, [4, 6, 0]) >= 0) return [1, 3];
  if (compareNumericTuple(version, [4, 5, 1]) >= 0) return [1, 2];
  if (compareNumericTuple(version, [4, 5, 0]) >= 0) return [1, 1];
  return null;
}

function maxNetStandardForNetCore(major: number): readonly number[] {
  if (major >= 3) return [2, 1];
  if (major === 2) return [2, 0];
  return [1, 6];
}

function checkSingleParsedTfmPair(
  proj: ParsedTfm,
  pkg: ParsedTfm,
): 'compatible' | 'incompatible' | 'unknown' {
  if (proj.family === 'unknown' || pkg.family === 'unknown') {
    return 'unknown';
  }
  if (pkg.family === 'any') {
    return 'compatible';
  }
  if (proj.family === 'any') {
    return 'unknown';
  }

  if (proj.family === 'netcore') {
    if (pkg.family === 'netcore') {
      if (compareNumericTuple([pkg.major, pkg.minor], [proj.major, proj.minor]) > 0) {
        return 'incompatible';
      }
      if (pkg.platform !== null) {
        if (proj.platform === null || proj.platform !== pkg.platform) {
          return 'incompatible';
        }
        if (pkg.osVersion !== null) {
          const effectiveProjOs =
            proj.osVersion ?? (proj.platform === 'windows' ? [7, 0] : null);
          if (effectiveProjOs === null) {
            return 'unknown';
          }
          if (compareNumericTuple(pkg.osVersion, effectiveProjOs) > 0) {
            return 'incompatible';
          }
        }
      }
      return 'compatible';
    }
    if (pkg.family === 'netstandard') {
      const maxStd = maxNetStandardForNetCore(proj.major);
      return compareNumericTuple([pkg.major, pkg.minor], maxStd) <= 0
        ? 'compatible'
        : 'incompatible';
    }
    // Modern .NET does not natively target legacy .NET Framework
    return 'incompatible';
  }

  if (proj.family === 'netstandard') {
    if (pkg.family === 'netstandard') {
      return compareNumericTuple([pkg.major, pkg.minor], [proj.major, proj.minor]) <= 0
        ? 'compatible'
        : 'incompatible';
    }
    return 'incompatible';
  }

  // proj.family === 'netframework'
  if (pkg.family === 'netframework') {
    return compareNumericTuple(pkg.version, proj.version) <= 0
      ? 'compatible'
      : 'incompatible';
  }
  if (pkg.family === 'netstandard') {
    const maxStd = maxNetStandardForNetFramework(proj.version);
    if (!maxStd) return 'incompatible';
    return compareNumericTuple([pkg.major, pkg.minor], maxStd) <= 0
      ? 'compatible'
      : 'incompatible';
  }
  return 'incompatible';
}

export function evaluateNugetTfmCompatibility(
  projectTfms: readonly string[],
  packageTfms: readonly string[],
): {status: CompatibilityStatus; reason: string} {
  if (projectTfms.length === 0) {
    return {
      status: 'unknown',
      reason: 'Project TargetFramework could not be determined.',
    };
  }
  if (packageTfms.length === 0) {
    return {
      status: 'unknown',
      reason: 'Package version does not expose NuGet target framework metadata.',
    };
  }

  const parsedPkgTfms = packageTfms.map(parseNuGetTfm);
  const failedProjTfms: string[] = [];
  const unknownProjTfms: string[] = [];

  for (const rawProjTfm of projectTfms) {
    const parsedProj = parseNuGetTfm(rawProjTfm);
    if (parsedProj.family === 'unknown') {
      unknownProjTfms.push(rawProjTfm);
      continue;
    }

    let matched = false;
    let sawUnknownPkg = false;
    for (const pkgTfm of parsedPkgTfms) {
      const verdict = checkSingleParsedTfmPair(parsedProj, pkgTfm);
      if (verdict === 'compatible') {
        matched = true;
        break;
      }
      if (verdict === 'unknown') {
        sawUnknownPkg = true;
      }
    }

    if (!matched) {
      if (sawUnknownPkg) {
        unknownProjTfms.push(rawProjTfm);
      } else {
        failedProjTfms.push(rawProjTfm);
      }
    }
  }

  if (failedProjTfms.length > 0) {
    return {
      status: 'incompatible',
      reason: `Package targets [${packageTfms.join(', ')}], which does not support project TFM(s) [${failedProjTfms.join(', ')}].`,
    };
  }

  if (unknownProjTfms.length > 0) {
    return {
      status: 'unknown',
      reason: `TFM compatibility could not be established reliably for [${unknownProjTfms.join(', ')}] against package TFMs [${packageTfms.join(', ')}].`,
    };
  }

  return {
    status: 'compatible',
    reason: `Package TFMs [${packageTfms.join(', ')}] satisfy all project TFM(s) [${projectTfms.join(', ')}].`,
  };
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
  unresolvedVersionExpression?: string | null;
  hasUnresolvedTargetFramework?: boolean;
}): CompatibilityAssessment {
  const {
    ecosystem,
    declaredVersion,
    resolvedVersion,
    metadata,
    projectNodeConstraint,
    projectDotnetTfms,
    unresolvedVersionExpression,
    hasUnresolvedTargetFramework,
  } = options;

  if (unresolvedVersionExpression || (declaredVersion && declaredVersion.includes('$('))) {
    return {
      latestCompatibleVersion: null,
      compatibility: 'unknown',
      reason: `Unresolved MSBuild expression "${unresolvedVersionExpression ?? declaredVersion}" prevents reliable compatibility evaluation.`,
    };
  }

  if (ecosystem === 'dotnet' && hasUnresolvedTargetFramework) {
    return {
      latestCompatibleVersion: null,
      compatibility: 'unknown',
      reason: 'Project contains unresolved MSBuild TargetFramework expression(s); compatibility cannot be established reliably.',
    };
  }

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
  const trimmedDeclared = declaredVersion?.trim() ?? null;
  const isExplicitInterval =
    trimmedDeclared !== null && /^[[(].*[)\]]$/.test(trimmedDeclared);
  const floatSpec = trimmedDeclared ? parseNuGetFloatingSpec(trimmedDeclared) : null;
  const isBoundedFloat =
    floatSpec !== null && floatSpec.fixedParts.length > 0;
  const isWildcardAny =
    floatSpec !== null && floatSpec.fixedParts.length === 0;

  if (isWildcardAny) {
    if (updateAgainstCurrent === 'up-to-date') {
      const tfmEval = evaluateNugetTfmCompatibility(
        projectDotnetTfms,
        metadata.versionDetails?.[latestStable]?.targetFrameworks ?? [],
      );
      return tfmEval.status === 'compatible'
        ? {
            latestCompatibleVersion: latestStable,
            compatibility: 'compatible',
            reason: `Package is at latest stable ${latestStable} and ${tfmEval.reason}`,
          }
        : {
            latestCompatibleVersion: null,
            compatibility: tfmEval.status,
            reason: tfmEval.reason,
          };
    }
    return {
      latestCompatibleVersion: null,
      compatibility: 'unknown',
      reason: `Unbounded NuGet wildcard "${trimmedDeclared}" cannot establish compatibility across versions automatically.`,
    };
  }

  if ((isExplicitInterval || isBoundedFloat) && trimmedDeclared) {
    const versionPool =
      floatSpec?.allowPrerelease
        ? sortVersionsDescending(metadata.versions)
        : candidateVersions;
    const inRange = versionPool.filter((ver) =>
      satisfiesNuGetRange(ver, trimmedDeclared),
    );
    const tfmCheckedInRange = inRange.filter((ver) => {
      const tfms = metadata.versionDetails?.[ver]?.targetFrameworks;
      if (!tfms || tfms.length === 0 || projectDotnetTfms.length === 0) {
        return false;
      }
      return evaluateNugetTfmCompatibility(projectDotnetTfms, tfms).status === 'compatible';
    });

    const latestSatisfiesRange = satisfiesNuGetRange(latestStable, trimmedDeclared);
    if (latestSatisfiesRange) {
      const tfmEval = evaluateNugetTfmCompatibility(
        projectDotnetTfms,
        metadata.versionDetails?.[latestStable]?.targetFrameworks ?? [],
      );
      if (tfmEval.status === 'compatible') {
        return {
          latestCompatibleVersion: latestStable,
          compatibility: 'compatible',
          reason: `Latest stable ${latestStable} satisfies NuGet range "${trimmedDeclared}" and ${tfmEval.reason}`,
        };
      }
      if (tfmEval.status === 'incompatible') {
        const safeFallback = tfmCheckedInRange[0] ?? null;
        return {
          latestCompatibleVersion: safeFallback,
          compatibility: 'incompatible',
          reason: safeFallback
            ? `Latest stable ${latestStable} failed TFM compatibility (${tfmEval.reason}); highest compatible in range is ${safeFallback}.`
            : `Latest stable ${latestStable} failed TFM compatibility (${tfmEval.reason}).`,
        };
      }
      return {
        latestCompatibleVersion: null,
        compatibility: 'unknown',
        reason: `Latest stable ${latestStable} matches NuGet range "${trimmedDeclared}", but ${tfmEval.reason}`,
      };
    }

    // Latest stable is outside the declared range / floating bound
    const highestTfmKnownNonIncompatible =
      tfmCheckedInRange[0] ??
      inRange.find((ver) => {
        const tfms = metadata.versionDetails?.[ver]?.targetFrameworks;
        if (!tfms || tfms.length === 0 || projectDotnetTfms.length === 0) {
          return true;
        }
        return evaluateNugetTfmCompatibility(projectDotnetTfms, tfms).status !== 'incompatible';
      }) ??
      null;

    if (highestTfmKnownNonIncompatible !== null) {
      return {
        latestCompatibleVersion: highestTfmKnownNonIncompatible,
        compatibility: 'incompatible',
        reason: `Latest stable ${latestStable} falls outside NuGet range "${trimmedDeclared}"; highest candidate in range is ${highestTfmKnownNonIncompatible}.`,
      };
    }

    return {
      latestCompatibleVersion: null,
      compatibility: 'unknown',
      reason: `No compatible version found matching NuGet range "${trimmedDeclared}".`,
    };
  }

  // Bare NuGet version (minimum inclusive >= declared) or transitive NuGet entry
  if (updateAgainstCurrent === 'up-to-date') {
    const tfmEval = evaluateNugetTfmCompatibility(
      projectDotnetTfms,
      metadata.versionDetails?.[latestStable]?.targetFrameworks ?? [],
    );
    if (tfmEval.status === 'compatible') {
      return {
        latestCompatibleVersion: latestStable,
        compatibility: 'compatible',
        reason: `Package is already at latest stable ${latestStable} and ${tfmEval.reason}`,
      };
    }
    if (tfmEval.status === 'incompatible') {
      return {
        latestCompatibleVersion: null,
        compatibility: 'incompatible',
        reason: tfmEval.reason,
      };
    }
    return {
      latestCompatibleVersion: null,
      compatibility: 'unknown',
      reason: `Package is at ${latestStable}, but ${tfmEval.reason}`,
    };
  }

  if (updateAgainstCurrent === 'patch' || updateAgainstCurrent === 'minor') {
    const tfmEval = evaluateNugetTfmCompatibility(
      projectDotnetTfms,
      metadata.versionDetails?.[latestStable]?.targetFrameworks ?? [],
    );
    if (tfmEval.status === 'incompatible') {
      const currentParsed = currentBaseline ? parseNuGetVersion(currentBaseline) : null;
      const earlierCompat = currentParsed
        ? candidateVersions.find((ver) => {
            if (ver === latestStable) return false;
            const p = parseNuGetVersion(ver);
            if (!p || p.major !== currentParsed.major || compareNuGetVersion(p, currentParsed) < 0) {
              return false;
            }
            const tfms = metadata.versionDetails?.[ver]?.targetFrameworks ?? [];
            return evaluateNugetTfmCompatibility(projectDotnetTfms, tfms).status === 'compatible';
          }) ?? null
        : null;
      return {
        latestCompatibleVersion: earlierCompat,
        compatibility: 'incompatible',
        reason: tfmEval.reason,
      };
    }
    if (tfmEval.status === 'unknown') {
      return {
        latestCompatibleVersion: null,
        compatibility: 'unknown',
        reason: `${updateAgainstCurrent.toUpperCase()} update ${latestStable} available, but ${tfmEval.reason}`,
      };
    }

    return {
      latestCompatibleVersion: latestStable,
      compatibility: 'compatible',
      reason: `${updateAgainstCurrent.toUpperCase()} update ${latestStable} stays within the same major version and ${tfmEval.reason}`,
    };
  }

  // Major NuGet bump without an explicit upper bound: find highest same-major candidate
  const currentParsed = currentBaseline ? parseNuGetVersion(currentBaseline) : null;
  if (currentParsed) {
    const sameMajorCompat = candidateVersions.find((ver) => {
      const p = parseNuGetVersion(ver);
      if (!p || p.major !== currentParsed.major || compareNuGetVersion(p, currentParsed) < 0) {
        return false;
      }
      const tfms = metadata.versionDetails?.[ver]?.targetFrameworks;
      if (tfms && tfms.length > 0 && projectDotnetTfms.length > 0) {
        return evaluateNugetTfmCompatibility(projectDotnetTfms, tfms).status !== 'incompatible';
      }
      return true;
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

export function isNugetTfmCompatible(
  projectTfm: string,
  packageTfms: readonly string[],
): boolean {
  return evaluateNugetTfmCompatibility([projectTfm], packageTfms).status === 'compatible';
}
