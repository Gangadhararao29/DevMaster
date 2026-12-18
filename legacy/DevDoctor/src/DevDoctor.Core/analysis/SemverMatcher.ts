export interface Semver {
  readonly major: number;
  readonly minor: number;
  readonly patch: number;
  readonly prerelease: string | null;
}

export function parseSemver(raw: string): Semver | null {
  const cleaned = raw.trim().replace(/^v/i, '');
  const match = /^(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:-([A-Za-z0-9.-]+))?/.exec(cleaned);
  if (!match) {
    return null;
  }
  return {
    major: Number.parseInt(match[1], 10),
    minor: match[2] !== undefined ? Number.parseInt(match[2], 10) : 0,
    patch: match[3] !== undefined ? Number.parseInt(match[3], 10) : 0,
    prerelease: match[4] ?? null,
  };
}

export function compareSemver(a: Semver, b: Semver): number {
  if (a.major !== b.major) return a.major - b.major;
  if (a.minor !== b.minor) return a.minor - b.minor;
  if (a.patch !== b.patch) return a.patch - b.patch;
  if (a.prerelease === b.prerelease) return 0;
  if (a.prerelease === null) return 1;
  if (b.prerelease === null) return -1;
  return a.prerelease.localeCompare(b.prerelease);
}

export function satisfiesDotNetGlobalJson(
  candidateVersion: string,
  requiredVersion: string,
  rollForward = 'latestPatch',
  allowPrerelease = true,
): boolean {
  const candidate = parseSemver(candidateVersion);
  const required = parseSemver(requiredVersion);
  if (!candidate || !required) {
    return false;
  }
  if (!allowPrerelease && candidate.prerelease !== null) {
    return false;
  }

  switch (rollForward) {
    case 'disable':
      return (
        candidate.major === required.major &&
        candidate.minor === required.minor &&
        candidate.patch === required.patch
      );
    case 'patch':
    case 'latestPatch':
      return (
        candidate.major === required.major &&
        candidate.minor === required.minor &&
        candidate.patch >= required.patch
      );
    case 'feature':
    case 'latestFeature': {
      const reqBand = Math.floor(required.patch / 100);
      const candBand = Math.floor(candidate.patch / 100);
      return (
        candidate.major === required.major &&
        candidate.minor === required.minor &&
        candBand >= reqBand &&
        compareSemver(candidate, required) >= 0
      );
    }
    case 'minor':
    case 'latestMinor':
      return (
        candidate.major === required.major &&
        (candidate.minor > required.minor ||
          (candidate.minor === required.minor && candidate.patch >= required.patch))
      );
    case 'major':
    case 'latestMajor':
      return compareSemver(candidate, required) >= 0;
    default:
      return (
        candidate.major === required.major &&
        candidate.minor === required.minor &&
        candidate.patch >= required.patch
      );
  }
}

export function satisfiesRange(candidateVersion: string, rangeExpr: string): boolean {
  const candidate = parseSemver(candidateVersion);
  if (!candidate) {
    return false;
  }

  const trimmed = rangeExpr.trim();
  if (!trimmed || trimmed === '*' || trimmed.toLowerCase() === 'latest') {
    return true;
  }

  const nvmAlias = resolveNvmrcAlias(trimmed);
  if (nvmAlias) {
    return satisfiesSingleComparator(candidate, nvmAlias);
  }

  const orBranches = trimmed.split('||').map((branch) => branch.trim());
  return orBranches.some((branch) => {
    if (!branch) return false;
    const tokens = branch
      .split(/[\s,]+/)
      .map((t) => t.trim())
      .filter(Boolean);
    return tokens.every((token) => satisfiesSingleComparator(candidate, token));
  });
}

function resolveNvmrcAlias(expr: string): string | null {
  const lower = expr.toLowerCase();
  if (lower === 'lts/hydrogen') return '18.x';
  if (lower === 'lts/iron') return '20.x';
  if (lower === 'lts/jod') return '22.x';
  if (lower === 'lts/*' || lower === 'lts') return '>=20.0.0';
  if (lower === 'node') return '>=18.0.0';
  return null;
}

function satisfiesSingleComparator(candidate: Semver, token: string): boolean {
  const clean = token.trim().replace(/^==?/, '');
  if (!clean || clean === '*') {
    return true;
  }

  // Python compatible release operator ~=X.Y(.Z)
  if (clean.startsWith('~=')) {
    const rawBase = clean.slice(2).trim();
    const parts = rawBase.split('.');
    const base = parseSemver(rawBase);
    if (!base) return false;
    if (compareSemver(candidate, base) < 0) return false;
    if (parts.length <= 2) {
      return candidate.major === base.major;
    }
    return candidate.major === base.major && candidate.minor === base.minor;
  }

  // Handle X-ranges like 20, 20.x, 20.18.x, v22
  const bareMatch = /^v?(\d+)(?:\.(\d+|x|\*))?(?:\.(\d+|x|\*))?$/i.exec(clean);
  if (bareMatch) {
    const maj = Number.parseInt(bareMatch[1], 10);
    const minRaw = bareMatch[2];
    const patRaw = bareMatch[3];

    if (minRaw === undefined || minRaw === 'x' || minRaw === '*') {
      return candidate.major === maj;
    }
    const min = Number.parseInt(minRaw, 10);
    if (patRaw === undefined || patRaw === 'x' || patRaw === '*') {
      return candidate.major === maj && candidate.minor === min;
    }
    const pat = Number.parseInt(patRaw, 10);
    return candidate.major === maj && candidate.minor === min && candidate.patch === pat;
  }

  if (clean.startsWith('^')) {
    const base = parseSemver(clean.slice(1));
    if (!base) return false;
    if (compareSemver(candidate, base) < 0) return false;
    if (base.major > 0) return candidate.major === base.major;
    if (base.minor > 0) return candidate.major === 0 && candidate.minor === base.minor;
    return candidate.major === 0 && candidate.minor === 0 && candidate.patch === base.patch;
  }

  if (clean.startsWith('~')) {
    const base = parseSemver(clean.slice(1));
    if (!base) return false;
    return (
      compareSemver(candidate, base) >= 0 &&
      candidate.major === base.major &&
      candidate.minor === base.minor
    );
  }

  const opMatch = /^(>=|<=|>|<)(.+)$/.exec(clean);
  if (opMatch) {
    const op = opMatch[1];
    const target = parseSemver(opMatch[2]);
    if (!target) return false;
    const cmp = compareSemver(candidate, target);
    if (op === '>=') return cmp >= 0;
    if (op === '<=') return cmp <= 0;
    if (op === '>') return cmp > 0;
    if (op === '<') return cmp < 0;
  }

  const exact = parseSemver(clean);
  return exact ? compareSemver(candidate, exact) === 0 : false;
}
