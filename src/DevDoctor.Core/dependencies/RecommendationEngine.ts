import {compareSemver, parseSemver} from '../analysis/SemverMatcher.ts';
import {joinPath} from '../detection/PathResolver.ts';
import {compareNuGetVersion, parseNuGetVersion} from './VersionCompatibility.ts';
import type {
  DependencyAnalysisReport,
  DependencyExecutionAction,
  DependencyExecutionPlan,
  DependencyRecommendation,
  NormalizedDependency,
  PackageManagerKind,
  VulnerabilityFinding,
} from './DependencyModels.ts';

const VALID_NODE_PKG = /^(?:@[A-Za-z0-9._-]+\/)?[A-Za-z0-9._-]+$/;
const VALID_DOTNET_PKG = /^[A-Za-z0-9._-]+$/;
const VALID_VERSION = /^[0-9A-Za-z.+-]+$/;
const DEFAULT_DEP_PLAN_TTL_MS = 15 * 60 * 1000;

export class RecommendationEngine {
  generateRecommendations(options: {
    dependencies: readonly NormalizedDependency[];
    vulnerabilities: readonly VulnerabilityFinding[];
    missingLockfiles: readonly string[];
    packageManagers: readonly PackageManagerKind[];
  }): DependencyRecommendation[] {
    const {dependencies, vulnerabilities, missingLockfiles} = options;
    const recommendations: DependencyRecommendation[] = [];
    const seenKeys = new Set<string>();

    // 1. Missing lockfiles
    for (const missing of missingLockfiles) {
      const isNuget = missing.endsWith('packages.lock.json');
      const pm: PackageManagerKind = isNuget
        ? 'nuget'
        : missing.includes('pnpm')
          ? 'pnpm'
          : missing.includes('yarn')
            ? 'yarn'
            : 'npm';

      const command = isNuget
        ? 'dotnet restore --use-lock-file'
        : pm === 'pnpm'
          ? 'pnpm install --lockfile-only'
          : pm === 'yarn'
            ? 'yarn install --mode update-lockfile'
            : 'npm install --package-lock-only';

      recommendations.push({
        id: `rec:lockfile:${missing}`,
        packageName: missing,
        ecosystem: isNuget ? 'dotnet' : 'nodejs',
        category: 'lockfile',
        severity: 'warning',
        currentVersion: null,
        recommendedVersion: null,
        explanation: `Missing lockfile (${missing}) prevents deterministic transitive version resolution and complete security auditing.`,
        command,
        packageManager: pm,
        expectedImpact: 'Generates a reproducible dependency lockfile without altering application code.',
        breakingChangeWarning: null,
        source: 'Lockfile presence check',
        requiresUserApproval: true,
        sourceManifest: missing,
        workingDirectory: dirnameFromRel(missing),
      });
    }

    // 2. Vulnerability recommendations first
    for (const vuln of vulnerabilities) {
      const matchedDep =
        (vuln.dependencyId
          ? dependencies.find((d) => d.id === vuln.dependencyId)
          : undefined) ??
        (vuln.sourceManifest
          ? dependencies.find(
              (d) =>
                d.ecosystem === vuln.ecosystem &&
                d.name.toLowerCase() === vuln.packageName.toLowerCase() &&
                d.sourceManifest === vuln.sourceManifest,
            )
          : undefined) ??
        dependencies.find(
          (d) =>
            d.ecosystem === vuln.ecosystem &&
            d.name.toLowerCase() === vuln.packageName.toLowerCase(),
        );

      const pm =
        matchedDep?.packageManager ??
        vuln.packageManager ??
        (vuln.ecosystem === 'dotnet' ? 'nuget' : 'npm');
      const targetVer =
        vuln.patchedVersion ?? matchedDep?.latestCompatibleVersion ?? matchedDep?.latestStableVersion ?? null;

      const manifestScope = matchedDep?.sourceManifest ?? vuln.sourceManifest ?? '';
      const key = `sec:${vuln.ecosystem}:${vuln.packageName.toLowerCase()}:${manifestScope}`;
      if (seenKeys.has(key)) continue;
      seenKeys.add(key);

      const command = buildUpgradeCommand(
        pm,
        vuln.packageName,
        targetVer,
        matchedDep?.scope === 'development',
        matchedDep?.sourceManifest ?? vuln.sourceManifest ?? null,
        matchedDep?.centrallyManaged ?? false,
      );

      recommendations.push({
        id: `rec:sec:${vuln.id}`,
        packageName: vuln.packageName,
        ecosystem: vuln.ecosystem,
        category: 'security',
        severity:
          vuln.severity === 'critical'
            ? 'critical'
            : vuln.severity === 'high'
              ? 'high'
              : 'warning',
        currentVersion: vuln.affectedVersion,
        recommendedVersion: targetVer ?? null,
        explanation: `${vuln.advisoryIds.join(', ') || vuln.title} (${vuln.severity.toUpperCase()}) affects ${vuln.packageName} ${vuln.affectedVersion ?? ''} (${vuln.classification}).`,
        command,
        packageManager: pm,
        expectedImpact: vuln.patchedVersion
          ? `Upgrades to patched release ${vuln.patchedVersion} resolving advisory.`
          : 'Updates package to address security advisory.',
        breakingChangeWarning:
          matchedDep?.updateKind === 'major' || matchedDep?.compatibility === 'incompatible'
            ? 'Recommended version may cross a major boundary or exceed current manifest constraints; review release notes and run tests.'
            : null,
        source: vuln.source,
        requiresUserApproval: true,
        ...(matchedDep ? {dependencyId: matchedDep.id} : vuln.dependencyId ? {dependencyId: vuln.dependencyId} : {}),
        ...(manifestScope ? {sourceManifest: manifestScope} : {}),
        workingDirectory: vuln.ecosystem === 'nodejs' ? dirnameFromRel(manifestScope) : '',
      });
    }

    // 3. Deprecated and outdated dependencies
    for (const dep of dependencies) {
      if (dep.deprecatedMessage) {
        const key = `dep:${dep.id}`;
        if (!seenKeys.has(key)) {
          seenKeys.add(key);
          const currentVer = dep.resolvedVersion ?? dep.declaredVersion;
          const candidateTarget = dep.latestCompatibleVersion ?? dep.latestStableVersion;
          const hasNewerVersion = Boolean(candidateTarget && candidateTarget !== currentVer);
          recommendations.push({
            id: `rec:deprecated:${dep.id}`,
            packageName: dep.name,
            ecosystem: dep.ecosystem,
            category: 'deprecated',
            severity: 'warning',
            currentVersion: currentVer,
            recommendedVersion: hasNewerVersion ? candidateTarget : null,
            explanation: `${dep.name} is marked deprecated by its registry: "${dep.deprecatedMessage}".`,
            command: hasNewerVersion
              ? buildUpgradeCommand(
                  dep.packageManager,
                  dep.name,
                  candidateTarget,
                  dep.scope === 'development',
                  dep.sourceManifest,
                  dep.centrallyManaged ?? false,
                )
              : buildInspectDeprecatedCommand(dep.packageManager, dep.name),
            packageManager: dep.packageManager,
            expectedImpact: hasNewerVersion
              ? `Updates deprecated dependency to ${candidateTarget}.`
              : 'Inspect deprecation notice and migrate to a maintained replacement package.',
            breakingChangeWarning:
              'Deprecated packages often require migrating to a successor package if no newer supported release exists.',
            source: dep.ecosystem === 'dotnet' ? 'NuGet metadata' : 'npm registry metadata',
            requiresUserApproval: true,
            dependencyId: dep.id,
            sourceManifest: dep.sourceManifest,
            workingDirectory: dep.ecosystem === 'nodejs' ? dirnameFromRel(dep.sourceManifest) : '',
          });
        }
      }

      if (dep.status !== 'outdated' || dep.classification === 'transitive') {
        continue;
      }

      const secKeyScoped = `sec:${dep.ecosystem}:${dep.name.toLowerCase()}:${dep.sourceManifest}`;
      const secKeyUnscoped = `sec:${dep.ecosystem}:${dep.name.toLowerCase()}:`;
      if (seenKeys.has(secKeyScoped) || seenKeys.has(secKeyUnscoped)) {
        continue;
      }

      const currentVer = dep.resolvedVersion ?? dep.declaredVersion;
      const safeTarget =
        dep.compatibility === 'compatible'
          ? dep.latestStableVersion
          : dep.latestCompatibleVersion;

      // Never invent a recommendation if neither safe compatible target nor stable target can be established
      if (!safeTarget && dep.compatibility === 'unknown') {
        continue;
      }

      const recommendedVersion = safeTarget ?? dep.latestStableVersion;
      if (!recommendedVersion || recommendedVersion === currentVer) {
        continue;
      }

      const isMajorJump =
        dep.updateKind === 'major' && recommendedVersion === dep.latestStableVersion;

      recommendations.push({
        id: `rec:outdated:${dep.id}`,
        packageName: dep.name,
        ecosystem: dep.ecosystem,
        category: 'outdated',
        severity: isMajorJump ? 'warning' : 'info',
        currentVersion: currentVer,
        recommendedVersion,
        explanation:
          dep.compatibility === 'incompatible' && dep.latestCompatibleVersion
            ? `${dep.name} (${currentVer ?? 'declared'}) has newer compatible version ${dep.latestCompatibleVersion} within current bounds (latest stable is ${dep.latestStableVersion}).`
            : `${dep.name} (${currentVer ?? 'declared'}) can be updated to ${recommendedVersion} (${dep.updateKind}).`,
        command: buildUpgradeCommand(
          dep.packageManager,
          dep.name,
          recommendedVersion,
          dep.scope === 'development',
          dep.sourceManifest,
          dep.centrallyManaged ?? false,
        ),
        packageManager: dep.packageManager,
        expectedImpact: `Updates ${dep.name} to ${recommendedVersion} (${dep.compatibilityReason}).`,
        breakingChangeWarning: isMajorJump
          ? `Major version upgrade to ${recommendedVersion} may introduce breaking API changes.`
          : null,
        source: dep.ecosystem === 'dotnet' ? 'NuGet V3 package feed' : 'npm registry metadata',
        requiresUserApproval: true,
        dependencyId: dep.id,
        sourceManifest: dep.sourceManifest,
        workingDirectory: dep.ecosystem === 'nodejs' ? dirnameFromRel(dep.sourceManifest) : '',
      });
    }

    return recommendations;
  }
}

export function buildUpgradeCommand(
  pm: PackageManagerKind,
  packageName: string,
  targetVersion: string | null,
  isDev: boolean,
  sourceManifest: string | null,
  centrallyManaged: boolean,
): string {
  const safeVersion = targetVersion?.trim() || 'latest';

  if (pm === 'nuget') {
    const cleanProject = sourceManifest?.split(' (')[0]?.trim();
    const projectArg =
      cleanProject && (cleanProject.endsWith('.csproj') || cleanProject.endsWith('.fsproj'))
        ? ` ${cleanProject}`
        : '';
    if (centrallyManaged) {
      return targetVersion
        ? `dotnet add${projectArg} package ${packageName} --version ${safeVersion} # or update PackageVersion in Directory.Packages.props`
        : `dotnet add${projectArg} package ${packageName} # or update Directory.Packages.props`;
    }
    return targetVersion
      ? `dotnet add${projectArg} package ${packageName} --version ${safeVersion}`
      : `dotnet add${projectArg} package ${packageName}`;
  }

  if (pm === 'pnpm') {
    const devFlag = isDev ? ' -D' : '';
    return `pnpm add${devFlag} ${packageName}@${safeVersion}`;
  }

  if (pm === 'yarn') {
    const devFlag = isDev ? ' -D' : '';
    return `yarn add${devFlag} ${packageName}@${safeVersion}`;
  }

  const devFlag = isDev ? ' --save-dev' : '';
  return `npm install${devFlag} ${packageName}@${safeVersion}`;
}

export function buildInspectDeprecatedCommand(
  pm: PackageManagerKind,
  packageName: string,
): string {
  if (pm === 'nuget') {
    return 'dotnet list package --deprecated';
  }
  if (pm === 'pnpm') {
    return `pnpm info ${packageName}`;
  }
  if (pm === 'yarn') {
    return `yarn info ${packageName}`;
  }
  return `npm view ${packageName}`;
}

export function buildDependencyExecutionPlan(options: {
  planId: string;
  projectPath: string;
  recommendations: readonly DependencyRecommendation[];
  dependencies: readonly NormalizedDependency[];
  platform?: string;
  ttlMs?: number;
  nowMs?: number;
}): DependencyExecutionPlan {
  const nowMs = options.nowMs ?? Date.now();
  const ttlMs = options.ttlMs ?? DEFAULT_DEP_PLAN_TTL_MS;
  const platform = options.platform ?? inferPlatformFromPath(options.projectPath);
  const actions: DependencyExecutionAction[] = [];

  for (let idx = 0; idx < options.recommendations.length; idx += 1) {
    const rec = options.recommendations[idx]!;
    const matchedDep =
      (rec.dependencyId
        ? options.dependencies.find((d) => d.id === rec.dependencyId)
        : undefined) ??
      (rec.sourceManifest
        ? options.dependencies.find(
            (d) =>
              d.ecosystem === rec.ecosystem &&
              d.name.toLowerCase() === rec.packageName.toLowerCase() &&
              d.sourceManifest === rec.sourceManifest,
          )
        : undefined) ??
      options.dependencies.find(
        (d) =>
          d.ecosystem === rec.ecosystem &&
          d.name.toLowerCase() === rec.packageName.toLowerCase(),
      );

    const isDev = matchedDep?.scope === 'development';
    const sourceManifest = matchedDep?.sourceManifest ?? rec.sourceManifest ?? null;
    const centrallyManaged = matchedDep?.centrallyManaged ?? false;

    const relWorkingDir =
      rec.workingDirectory !== undefined
        ? rec.workingDirectory
        : rec.ecosystem === 'nodejs' || rec.category === 'lockfile'
          ? dirnameFromRel(sourceManifest)
          : '';

    const workingDirResolution = resolveSafeWorkingDirectory(
      options.projectPath,
      relWorkingDir,
      platform,
    );

    const spec = workingDirResolution.valid
      ? resolveExecutableArgs(
          rec,
          isDev,
          sourceManifest,
          centrallyManaged,
        )
      : {
          executable: null,
          args: [] as string[],
          canAutoExecute: false,
          reasonUnavailable: workingDirResolution.error ?? 'Invalid target working directory.',
        };

    actions.push({
      actionId: `dep-act-${idx + 1}`,
      recommendationId: rec.id,
      packageName: rec.packageName,
      ecosystem: rec.ecosystem,
      packageManager: rec.packageManager,
      category: rec.category,
      currentVersion: rec.currentVersion,
      targetVersion: rec.recommendedVersion,
      sourceManifest,
      workingDirectory: workingDirResolution.workingDirectory,
      executable: spec.executable,
      args: spec.args,
      displayCommand: rec.command,
      canAutoExecute: spec.canAutoExecute,
      reasonUnavailable: spec.reasonUnavailable,
      breakingChangeWarning: rec.breakingChangeWarning,
      requiresUserApproval: true,
      status: 'pending',
      logs: [],
    });
  }

  return {
    planId: options.planId,
    projectPath: options.projectPath,
    createdAt: new Date(nowMs).toISOString(),
    expiresAt: new Date(nowMs + ttlMs).toISOString(),
    actions,
  };
}

function resolveExecutableArgs(
  rec: DependencyRecommendation,
  isDev: boolean,
  sourceManifest: string | null,
  centrallyManaged: boolean,
): {
  executable: string | null;
  args: string[];
  canAutoExecute: boolean;
  reasonUnavailable: string | null;
} {
  if (rec.category === 'lockfile') {
    if (rec.packageManager === 'nuget') {
      return {
        executable: 'dotnet',
        args: ['restore', '--use-lock-file'],
        canAutoExecute: true,
        reasonUnavailable: null,
      };
    }
    if (rec.packageManager === 'pnpm') {
      return {
        executable: 'pnpm',
        args: ['install', '--lockfile-only'],
        canAutoExecute: true,
        reasonUnavailable: null,
      };
    }
    if (rec.packageManager === 'yarn') {
      return {
        executable: 'yarn',
        args: ['install', '--mode', 'update-lockfile'],
        canAutoExecute: true,
        reasonUnavailable: null,
      };
    }
    return {
      executable: 'npm',
      args: ['install', '--package-lock-only'],
      canAutoExecute: true,
      reasonUnavailable: null,
    };
  }

  if (rec.category === 'deprecated' && !rec.recommendedVersion) {
    return {
      executable: null,
      args: [],
      canAutoExecute: false,
      reasonUnavailable:
        'Package is deprecated with no newer release; manual migration to a replacement package is required.',
    };
  }

  if (rec.ecosystem === 'dotnet') {
    if (!VALID_DOTNET_PKG.test(rec.packageName) || rec.packageName.includes('..')) {
      return {
        executable: null,
        args: [],
        canAutoExecute: false,
        reasonUnavailable: `Invalid .NET package identifier "${rec.packageName}".`,
      };
    }
    if (rec.recommendedVersion && !VALID_VERSION.test(rec.recommendedVersion)) {
      return {
        executable: null,
        args: [],
        canAutoExecute: false,
        reasonUnavailable: `Invalid target version "${rec.recommendedVersion}".`,
      };
    }
    if (centrallyManaged) {
      return {
        executable: null,
        args: [],
        canAutoExecute: false,
        reasonUnavailable:
          'Package version is centrally managed via Directory.Packages.props; update PackageVersion in props file directly.',
      };
    }

    const args = ['add'];
    const cleanProject = sourceManifest?.split(' (')[0]?.trim();
    if (
      cleanProject &&
      (cleanProject.endsWith('.csproj') || cleanProject.endsWith('.fsproj')) &&
      !cleanProject.includes('..') &&
      !cleanProject.startsWith('/') &&
      !cleanProject.startsWith('\\')
    ) {
      args.push(cleanProject);
    }
    args.push('package', rec.packageName);
    if (rec.recommendedVersion) {
      args.push('--version', rec.recommendedVersion);
    }
    return {
      executable: 'dotnet',
      args,
      canAutoExecute: true,
      reasonUnavailable: null,
    };
  }

  // Node.js package managers
  if (!VALID_NODE_PKG.test(rec.packageName) || rec.packageName.includes('..')) {
    return {
      executable: null,
      args: [],
      canAutoExecute: false,
      reasonUnavailable: `Invalid npm package name "${rec.packageName}".`,
    };
  }
  const targetVer = rec.recommendedVersion ?? 'latest';
  if (targetVer !== 'latest' && !VALID_VERSION.test(targetVer)) {
    return {
      executable: null,
      args: [],
      canAutoExecute: false,
      reasonUnavailable: `Invalid target version "${targetVer}".`,
    };
  }

  const pkgSpec = `${rec.packageName}@${targetVer}`;
  if (rec.packageManager === 'pnpm') {
    return {
      executable: 'pnpm',
      args: ['add', ...(isDev ? ['-D'] : []), pkgSpec],
      canAutoExecute: true,
      reasonUnavailable: null,
    };
  }
  if (rec.packageManager === 'yarn') {
    return {
      executable: 'yarn',
      args: ['add', ...(isDev ? ['-D'] : []), pkgSpec],
      canAutoExecute: true,
      reasonUnavailable: null,
    };
  }
  return {
    executable: 'npm',
    args: ['install', ...(isDev ? ['--save-dev'] : []), pkgSpec],
    canAutoExecute: true,
    reasonUnavailable: null,
  };
}

function dirnameFromRel(relPath: string | null | undefined): string {
  if (!relPath) return '';
  const clean = relPath.split(' (')[0]?.trim() ?? relPath;
  const normalized = clean.replaceAll('\\', '/');
  const idx = normalized.lastIndexOf('/');
  return idx > 0 ? normalized.slice(0, idx) : '';
}

function inferPlatformFromPath(projectPath: string): string {
  return /^[A-Za-z]:[\\/]/.test(projectPath) || projectPath.startsWith('\\\\')
    ? 'win32'
    : 'linux';
}

function resolveSafeWorkingDirectory(
  projectPath: string,
  relDir: string,
  platform: string,
): {valid: boolean; workingDirectory: string; error?: string} {
  const trimmed = relDir.trim();
  if (!trimmed || trimmed === '.') {
    return {valid: true, workingDirectory: projectPath};
  }
  if (
    trimmed.startsWith('/') ||
    trimmed.startsWith('\\') ||
    /^[A-Za-z]:/.test(trimmed)
  ) {
    return {
      valid: false,
      workingDirectory: projectPath,
      error: `Unsafe absolute working directory "${trimmed}".`,
    };
  }
  const segments = trimmed.split(/[\\/]/).filter(Boolean);
  if (segments.some((s) => s === '..')) {
    return {
      valid: false,
      workingDirectory: projectPath,
      error: `Unsafe path traversal in working directory "${trimmed}".`,
    };
  }
  return {
    valid: true,
    workingDirectory: joinPath(projectPath, segments.join('/'), platform),
  };
}

export function verifyDependencyExecutionOutcome(options: {
  action: DependencyExecutionAction;
  refreshedReport: DependencyAnalysisReport;
}): {
  status: 'verified' | 'failed' | 'inconclusive';
  message: string;
} {
  const {action, refreshedReport} = options;

  if (action.category === 'lockfile') {
    const targetLock = normalizeRelForCompare(action.sourceManifest ?? action.packageName);
    const stillMissing = refreshedReport.missingLockfiles.some(
      (m) => normalizeRelForCompare(m) === targetLock,
    );
    if (stillMissing) {
      return {
        status: 'failed',
        message: `Command exited cleanly, but lockfile ${targetLock} is still missing.`,
      };
    }
    const nowDetected = refreshedReport.detectedLockfiles.some(
      (l) => normalizeRelForCompare(l) === targetLock,
    );
    if (nowDetected) {
      return {
        status: 'verified',
        message: `Generated and verified lockfile ${targetLock}.`,
      };
    }
    return {
      status: 'inconclusive',
      message: `Command exited cleanly, but presence of ${targetLock} could not be confirmed.`,
    };
  }

  const pkgLower = action.packageName.toLowerCase();
  const cleanActionManifest = cleanManifestForCompare(action.sourceManifest);
  const directMatches = refreshedReport.dependencies.filter(
    (d) =>
      d.ecosystem === action.ecosystem &&
      d.name.toLowerCase() === pkgLower &&
      (!cleanActionManifest ||
        cleanManifestForCompare(d.sourceManifest) === cleanActionManifest),
  );
  const refreshedDep =
    directMatches.find((d) => d.classification === 'direct') ?? directMatches[0];

  if (!refreshedDep) {
    return {
      status: 'inconclusive',
      message: `Executed ${action.displayCommand}, but ${action.packageName} was not found in the refreshed inventory for ${action.sourceManifest ?? 'the project'}.`,
    };
  }

  const resolvedVer = refreshedDep.resolvedVersion;
  if (resolvedVer === null) {
    if (
      action.targetVersion &&
      refreshedDep.declaredVersion &&
      refreshedDep.declaredVersion !== action.currentVersion &&
      refreshedDep.declaredVersion.includes(action.targetVersion)
    ) {
      return {
        status: 'inconclusive',
        message: `Manifest version updated to ${refreshedDep.declaredVersion}, but no lockfile is present to verify the resolved version of ${action.packageName}.`,
      };
    }
    return {
      status: 'failed',
      message: `Command exited cleanly, but ${action.packageName} has no resolved lockfile version matching target ${action.targetVersion ?? 'update'}.`,
    };
  }

  if (action.targetVersion) {
    if (
      action.currentVersion &&
      resolvedVer === action.currentVersion &&
      action.currentVersion !== action.targetVersion
    ) {
      return {
        status: 'failed',
        message: `Command exited cleanly, but resolved version of ${action.packageName} remained ${resolvedVer} (expected ${action.targetVersion}).`,
      };
    }

    const cmp = compareVersionsForVerification(resolvedVer, action.targetVersion);
    if (cmp === null) {
      if (resolvedVer !== action.targetVersion) {
        return {
          status: 'inconclusive',
          message: `Executed ${action.displayCommand}, resolved ${action.packageName} at ${resolvedVer}, which could not be compared reliably against ${action.targetVersion}.`,
        };
      }
    } else if (cmp < 0) {
      return {
        status: 'failed',
        message: `Command exited cleanly, but ${action.packageName} resolved to ${resolvedVer}, below target ${action.targetVersion}.`,
      };
    } else if (cmp > 0 && action.category !== 'security') {
      return {
        status: 'failed',
        message: `Command exited cleanly, but ${action.packageName} resolved to ${resolvedVer} instead of requested target ${action.targetVersion}.`,
      };
    }
  } else if (action.currentVersion && resolvedVer === action.currentVersion) {
    return {
      status: 'failed',
      message: `Command exited cleanly, but resolved version of ${action.packageName} remained ${resolvedVer}.`,
    };
  }

  if (action.category === 'security') {
    const remainingVulns = refreshedReport.vulnerabilities.filter((v) => {
      if (v.ecosystem !== action.ecosystem) return false;
      if (v.packageName.toLowerCase() !== pkgLower) return false;
      if (v.dependencyId && v.dependencyId === refreshedDep.id) return true;
      if (v.sourceManifest && refreshedDep.sourceManifest) {
        return (
          cleanManifestForCompare(v.sourceManifest) ===
          cleanManifestForCompare(refreshedDep.sourceManifest)
        );
      }
      return !action.sourceManifest || !v.sourceManifest;
    });

    if (remainingVulns.length > 0) {
      const advLabel =
        remainingVulns[0]!.advisoryIds.join(', ') || remainingVulns[0]!.title;
      return {
        status: 'failed',
        message: `Updated ${action.packageName} to ${resolvedVer}, but security advisory (${advLabel}) still affects this dependency.`,
      };
    }

    if (refreshedReport.auditStatus === 'scan-unavailable') {
      return {
        status: 'inconclusive',
        message: `Updated ${action.packageName} to ${resolvedVer}, but the security audit was unavailable to verify advisory clearance.`,
      };
    }

    if (hasIncompleteAuditForEcosystem(action, refreshedReport)) {
      return {
        status: 'inconclusive',
        message: `Updated ${action.packageName} to ${resolvedVer}, but security audit coverage for ${action.ecosystem === 'dotnet' ? '.NET' : action.packageManager} was incomplete to confirm advisory clearance.`,
      };
    }

    return {
      status: 'verified',
      message: `Updated ${action.packageName} to ${resolvedVer} and verified advisory clearance.`,
    };
  }

  return {
    status: 'verified',
    message: `Updated ${action.packageName} to ${resolvedVer} and verified against refreshed manifest/lockfile.`,
  };
}

function normalizeRelForCompare(relPath: string): string {
  return relPath.replaceAll('\\', '/').trim().toLowerCase();
}

function cleanManifestForCompare(relPath: string | null | undefined): string {
  if (!relPath) return '';
  return normalizeRelForCompare(relPath.split(' (')[0] ?? relPath);
}

function compareVersionsForVerification(a: string, b: string): number | null {
  const na = parseNuGetVersion(a);
  const nb = parseNuGetVersion(b);
  if (na && nb) {
    return compareNuGetVersion(na, nb);
  }
  const sa = parseSemver(a);
  const sb = parseSemver(b);
  if (sa && sb) {
    return compareSemver(sa, sb);
  }
  return a === b ? 0 : null;
}

function hasIncompleteAuditForEcosystem(
  action: DependencyExecutionAction,
  report: DependencyAnalysisReport,
): boolean {
  if (action.ecosystem === 'nodejs') {
    const hasNodeSource = report.auditSources.some(
      (s) => s.includes('npm') || s.includes('pnpm'),
    );
    if (!hasNodeSource) return true;
    const scopeDir = dirnameFromRel(action.sourceManifest);
    const scopeLabel = scopeDir || 'project root';
    return report.warnings.some(
      (w) =>
        w.includes(`vulnerability audit unavailable for ${scopeLabel}`) ||
        (w.includes('security audit coverage is incomplete') &&
          report.auditSources.length === 0),
    );
  }

  const hasDotnetSource = report.auditSources.some(
    (s) => s.includes('NuGet') || s.includes('dotnet'),
  );
  if (!hasDotnetSource) return true;
  return report.warnings.some(
    (w) =>
      w.includes('NuGet advisory feed coverage is incomplete') ||
      w.includes('NuGet vulnerability audit unavailable') ||
      w.includes('.NET project vulnerability audit'),
  );
}
