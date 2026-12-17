import {
  determineAuditStatus,
  joinPath,
  normalizeDotnetVulnerableJson,
  normalizeNpmAuditCliOutput,
  normalizeNpmBulkAdvisories,
  normalizeNuGetAdvisories,
  type Ecosystem,
  type IProcessRunner,
  type NodeAuditScope,
  type NormalizedDependency,
  type NpmBulkAdvisoryItem,
  type NuGetVulnerabilityRecord,
  type VulnerabilityAuditStatus,
  type VulnerabilityFinding,
} from '../../DevDoctor.Core/index.ts';
import type {SqliteStore} from '../storage/SqliteStore.ts';
import type {RegistryFetchFn} from './PackageMetadataService.ts';

const NPM_BULK_ADVISORY_URL = 'https://registry.npmjs.org/-/npm/v1/security/advisories/bulk';
const NUGET_VULNERABILITY_INDEX_URL = 'https://api.nuget.org/v3/vulnerability/index.json';
const AUDIT_TIMEOUT_MS = 5000;
const CLI_AUDIT_TIMEOUT_MS = 12000;
const NUGET_VULN_CACHE_TTL_MS = 6 * 60 * 60 * 1000;
const MAX_NUGET_VULN_PAGES = 16;

export interface SecurityAuditResult {
  readonly status: VulnerabilityAuditStatus;
  readonly summary: string;
  readonly scannedAt: string | null;
  readonly sources: readonly string[];
  readonly findings: readonly VulnerabilityFinding[];
  readonly warnings: readonly string[];
}

export class SecurityAuditService {
  private readonly fetchFn: RegistryFetchFn;
  private readonly store?: SqliteStore;
  private readonly processRunner?: IProcessRunner;

  constructor(
    fetchFn: RegistryFetchFn = globalThis.fetch as unknown as RegistryFetchFn,
    options?: {
      store?: SqliteStore;
      processRunner?: IProcessRunner;
    },
  ) {
    this.fetchFn = fetchFn;
    this.store = options?.store;
    this.processRunner = options?.processRunner;
  }

  async audit(options: {
    dependencies: readonly NormalizedDependency[];
    missingLockfiles: readonly string[];
    offline: boolean;
    projectFolder?: string;
    platform?: string;
    hasNodeLockfile?: boolean;
    hasDotnetLockfile?: boolean;
    nodeAuditScopes?: readonly NodeAuditScope[];
    nowIso?: string;
  }): Promise<SecurityAuditResult> {
    const {dependencies, missingLockfiles, offline} = options;
    const scannedAt = options.nowIso ?? new Date().toISOString();
    const platform =
      options.platform ??
      (options.projectFolder &&
      (/^[A-Za-z]:[\\/]/.test(options.projectFolder) || options.projectFolder.startsWith('\\\\'))
        ? 'win32'
        : 'linux');

    const nodeDeps = dependencies.filter((d) => d.ecosystem === 'nodejs');
    const dotnetDeps = dependencies.filter((d) => d.ecosystem === 'dotnet');

    const ecosystemsPresent: Ecosystem[] = [];
    if (nodeDeps.length > 0) ecosystemsPresent.push('nodejs');
    if (dotnetDeps.length > 0) ecosystemsPresent.push('dotnet');

    if (ecosystemsPresent.length === 0 || offline) {
      const decision = determineAuditStatus({
        offline,
        ecosystemsPresent,
        ecosystemResults: [],
        findings: [],
      });
      return {
        status: decision.status,
        summary: decision.summary,
        scannedAt: offline ? null : scannedAt,
        sources: [],
        findings: [],
        warnings: [],
      };
    }

    const findings: VulnerabilityFinding[] = [];
    const ecosystemResults: Array<{
      ecosystem: Ecosystem;
      completed: boolean;
      hasMissingLockfile: boolean;
      incompleteCoverage?: boolean;
      error?: string;
    }> = [];
    const sources: string[] = [];
    const warnings: string[] = [];
    const addSource = (src: string) => {
      if (!sources.includes(src)) sources.push(src);
    };

    if (nodeDeps.length > 0) {
      const hasMissingNodeLock = missingLockfiles.some(
        (m) => !m.endsWith('packages.lock.json'),
      );
      const hasUnresolvedNodeVersions = nodeDeps.some(
        (d) => !(d.resolvedVersion ?? extractCleanVersion(d.declaredVersion)),
      );
      const scopes = resolveEffectiveNodeScopes(
        options.nodeAuditScopes,
        nodeDeps,
        missingLockfiles,
        Boolean(options.hasNodeLockfile),
      );

      const nodeResult = await this.auditNpmPackages(nodeDeps, dependencies, scannedAt);

      if (nodeResult.completed) {
        addSource('npm registry bulk advisory API');
        findings.push(...nodeResult.findings);
        if (hasUnresolvedNodeVersions) {
          warnings.push(
            'Some Node.js dependencies lack resolved concrete versions; security audit coverage is incomplete.',
          );
        }
        ecosystemResults.push({
          ecosystem: 'nodejs',
          completed: true,
          hasMissingLockfile: hasMissingNodeLock,
          incompleteCoverage: hasUnresolvedNodeVersions,
        });
      } else {
        // Package-manager-aware fallback per Node scope (never run `npm audit` on pnpm or yarn)
        for (const scope of scopes) {
          const scopeDeps = dependencies.filter((d) => {
            if (d.ecosystem !== 'nodejs') return false;
            if (scope.lockfilePath && d.lockfilePath === scope.lockfilePath) return true;
            if (dirnameFromRel(d.sourceManifest) === scope.directoryRel) return true;
            return scopes.length === 1;
          });
          const scopeLabel = scope.directoryRel || 'project root';
          const hasMissingScopeLock =
            !scope.hasLockfile ||
            missingLockfiles.some(
              (m) => !m.endsWith('packages.lock.json') && dirnameFromRel(m) === scope.directoryRel,
            );
          const hasUnresolvedInScope = scopeDeps.some(
            (d) => !(d.resolvedVersion ?? extractCleanVersion(d.declaredVersion)),
          );
          const scopeFolder =
            options.projectFolder && scope.directoryRel
              ? joinPath(options.projectFolder, scope.directoryRel, platform)
              : options.projectFolder;

          if (scope.packageManager === 'npm') {
            if (scope.hasLockfile && this.processRunner && scopeFolder) {
              const cliFallback = await this.runReadOnlyNodeAuditCli(
                'npm',
                scopeFolder,
                scopeDeps.length > 0 ? scopeDeps : dependencies,
                scannedAt,
              );
              if (cliFallback.completed) {
                addSource('npm audit CLI');
                findings.push(...cliFallback.findings);
                ecosystemResults.push({
                  ecosystem: 'nodejs',
                  completed: true,
                  hasMissingLockfile: hasMissingScopeLock,
                  incompleteCoverage: hasUnresolvedInScope,
                });
                continue;
              }
            }
            const reason = !scope.hasLockfile
              ? 'no package-lock.json present for CLI fallback'
              : nodeResult.error ?? 'npm audit CLI unavailable';
            warnings.push(`npm vulnerability audit unavailable for ${scopeLabel}: ${reason}.`);
            ecosystemResults.push({
              ecosystem: 'nodejs',
              completed: false,
              hasMissingLockfile: hasMissingScopeLock,
              incompleteCoverage: true,
              error: reason,
            });
          } else if (scope.packageManager === 'pnpm') {
            if (scope.hasLockfile && this.processRunner && scopeFolder) {
              const cliFallback = await this.runReadOnlyNodeAuditCli(
                'pnpm',
                scopeFolder,
                scopeDeps.length > 0 ? scopeDeps : dependencies,
                scannedAt,
              );
              if (cliFallback.completed) {
                addSource('pnpm audit CLI');
                findings.push(...cliFallback.findings);
                ecosystemResults.push({
                  ecosystem: 'nodejs',
                  completed: true,
                  hasMissingLockfile: hasMissingScopeLock,
                  incompleteCoverage: hasUnresolvedInScope,
                });
                continue;
              }
            }
            const reason = !scope.hasLockfile
              ? 'missing pnpm-lock.yaml'
              : `${nodeResult.error ?? 'bulk advisory API unavailable'} and pnpm audit CLI fallback unavailable`;
            warnings.push(
              `pnpm vulnerability audit unavailable for ${scopeLabel}: ${reason} (npm audit is not used for pnpm projects).`,
            );
            ecosystemResults.push({
              ecosystem: 'nodejs',
              completed: false,
              hasMissingLockfile: hasMissingScopeLock,
              incompleteCoverage: true,
              error: reason,
            });
          } else {
            // Yarn or unknown package manager: never run npm audit
            const pmLabel = scope.packageManager === 'yarn' ? 'Yarn' : 'Node.js';
            const reason = `${nodeResult.error ?? 'bulk advisory API unavailable'}; ${pmLabel} CLI fallback is unavailable`;
            warnings.push(
              `${pmLabel} vulnerability audit unavailable for ${scopeLabel}: ${reason} (npm audit is not used for ${scope.packageManager} projects).`,
            );
            ecosystemResults.push({
              ecosystem: 'nodejs',
              completed: false,
              hasMissingLockfile: hasMissingScopeLock,
              incompleteCoverage: true,
              error: reason,
            });
          }
        }
      }
    }

    if (dotnetDeps.length > 0) {
      const hasMissingDotnetLock = missingLockfiles.some((m) =>
        m.endsWith('packages.lock.json'),
      );
      const hasUnresolvedDotnetVersions = dotnetDeps.some(
        (d) => !(d.resolvedVersion ?? extractCleanVersion(d.declaredVersion)),
      );
      let nugetResult = await this.auditNuGetPackages(dotnetDeps, dependencies, scannedAt);

      if (
        !nugetResult.completed &&
        this.processRunner &&
        options.projectFolder
      ) {
        const cliFallback = await this.runReadOnlyDotnetVulnCli(
          options.projectFolder,
          dependencies,
          scannedAt,
        );
        if (cliFallback.completed) {
          nugetResult = {
            completed: true,
            findings: cliFallback.findings,
          };
          addSource('dotnet list package CLI');
        }
      } else if (nugetResult.completed) {
        addSource('NuGet advisory database');
      }

      findings.push(...nugetResult.findings);
      if (!nugetResult.completed && nugetResult.error) {
        warnings.push(`NuGet vulnerability audit unavailable: ${nugetResult.error}`);
      } else if (nugetResult.completed && hasUnresolvedDotnetVersions) {
        warnings.push(
          'Some .NET dependencies have unresolved MSBuild version expressions; NuGet security audit coverage is incomplete.',
        );
      }
      ecosystemResults.push({
        ecosystem: 'dotnet',
        completed: nugetResult.completed,
        hasMissingLockfile: hasMissingDotnetLock,
        incompleteCoverage: hasUnresolvedDotnetVersions,
        error: nugetResult.error,
      });
    }

    const decision = determineAuditStatus({
      offline: false,
      ecosystemsPresent,
      ecosystemResults,
      findings,
    });

    return {
      status: decision.status,
      summary: decision.summary,
      scannedAt,
      sources,
      findings,
      warnings,
    };
  }

  private async auditNpmPackages(
    nodeDeps: readonly NormalizedDependency[],
    allDeps: readonly NormalizedDependency[],
    scannedAt: string,
  ): Promise<{completed: boolean; findings: VulnerabilityFinding[]; error?: string}> {
    const payload: Record<string, string[]> = {};
    for (const dep of nodeDeps) {
      const ver = dep.resolvedVersion ?? extractCleanVersion(dep.declaredVersion);
      if (!ver) continue;
      const list = payload[dep.name] ?? [];
      if (!list.includes(ver)) list.push(ver);
      payload[dep.name] = list;
    }

    if (Object.keys(payload).length === 0) {
      return {completed: false, findings: [], error: 'No concrete package versions resolved.'};
    }

    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), AUDIT_TIMEOUT_MS);
    try {
      const res = await this.fetchFn(NPM_BULK_ADVISORY_URL, {
        method: 'POST',
        headers: {'Content-Type': 'application/json'},
        body: JSON.stringify(payload),
        signal: controller.signal,
      });
      if (!res.ok) {
        return {
          completed: false,
          findings: [],
          error: `HTTP ${res.status} from npm advisory endpoint`,
        };
      }
      const data = (await res.json()) as Record<string, readonly NpmBulkAdvisoryItem[]>;
      return {
        completed: true,
        findings: normalizeNpmBulkAdvisories(data, allDeps, scannedAt),
      };
    } catch (error) {
      return {
        completed: false,
        findings: [],
        error: error instanceof Error ? error.message : 'npm advisory fetch failed',
      };
    } finally {
      clearTimeout(timer);
    }
  }

  private async auditNuGetPackages(
    dotnetDeps: readonly NormalizedDependency[],
    allDeps: readonly NormalizedDependency[],
    scannedAt: string,
  ): Promise<{completed: boolean; findings: VulnerabilityFinding[]; error?: string}> {
    const targetNames = new Set(dotnetDeps.map((d) => d.name.toLowerCase()));

    // Check fresh SQLite cache of full NuGet advisory dictionary
    const cachedIndex = this.store?.getFeedCache('nuget:vulnerability-map');
    if (cachedIndex) {
      const ageMs = Date.now() - Date.parse(cachedIndex.fetchedAt);
      if (Number.isFinite(ageMs) && ageMs >= 0 && ageMs < NUGET_VULN_CACHE_TTL_MS) {
        try {
          const allRecords = JSON.parse(cachedIndex.payloadJson) as Record<
            string,
            readonly NuGetVulnerabilityRecord[]
          >;
          const matched: Record<string, NuGetVulnerabilityRecord[]> = {};
          for (const pkgLower of targetNames) {
            if (allRecords[pkgLower]) {
              matched[pkgLower] = [...allRecords[pkgLower]];
            }
          }
          return {
            completed: true,
            findings: normalizeNuGetAdvisories(matched, allDeps, scannedAt),
          };
        } catch {
          // Proceed to live fetch if cache entry is corrupt
        }
      }
    }

    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), AUDIT_TIMEOUT_MS);
    try {
      const res = await this.fetchFn(NUGET_VULNERABILITY_INDEX_URL, {
        method: 'GET',
        signal: controller.signal,
      });
      if (!res.ok) {
        return {
          completed: false,
          findings: [],
          error: `HTTP ${res.status} from NuGet vulnerability index`,
        };
      }

      const pages = (await res.json()) as Array<{['@id']?: string; ['@name']?: string}>;
      const pageUrls = (Array.isArray(pages) ? pages : [])
        .map((p) => p['@id'])
        .filter((u): u is string => typeof u === 'string' && u.startsWith('https://'));

      if (pageUrls.length === 0) {
        return {
          completed: false,
          findings: [],
          error: 'NuGet vulnerability index contained no advisory pages',
        };
      }

      const matchedAdvisories: Record<string, NuGetVulnerabilityRecord[]> = {};
      const fullAdvisoriesForCache: Record<string, NuGetVulnerabilityRecord[]> = {};
      let pagesFetched = 0;

      for (const pageUrl of pageUrls.slice(0, MAX_NUGET_VULN_PAGES)) {
        const pageRes = await this.fetchFn(pageUrl, {
          method: 'GET',
          signal: controller.signal,
        });
        if (!pageRes.ok) continue;
        pagesFetched += 1;
        const pageJson = (await pageRes.json()) as Record<
          string,
          readonly NuGetVulnerabilityRecord[]
        >;
        for (const [pkgLower, entries] of Object.entries(pageJson)) {
          if (!Array.isArray(entries)) continue;
          const key = pkgLower.toLowerCase();
          fullAdvisoriesForCache[key] = [
            ...(fullAdvisoriesForCache[key] ?? []),
            ...entries,
          ];
          if (targetNames.has(key)) {
            matchedAdvisories[key] = [
              ...(matchedAdvisories[key] ?? []),
              ...entries,
            ];
          }
        }
      }

      if (pagesFetched === 0) {
        return {
          completed: false,
          findings: [],
          error: 'Failed to retrieve NuGet vulnerability advisory pages',
        };
      }

      this.store?.saveFeedCache(
        'nuget:vulnerability-map',
        JSON.stringify(fullAdvisoriesForCache),
        new Date().toISOString(),
      );

      return {
        completed: true,
        findings: normalizeNuGetAdvisories(matchedAdvisories, allDeps, scannedAt),
      };
    } catch (error) {
      return {
        completed: false,
        findings: [],
        error: error instanceof Error ? error.message : 'NuGet advisory fetch failed',
      };
    } finally {
      clearTimeout(timer);
    }
  }

  private async runReadOnlyNodeAuditCli(
    pm: 'npm' | 'pnpm',
    workingDirectory: string,
    scopedDeps: readonly NormalizedDependency[],
    scannedAt: string,
  ): Promise<{completed: boolean; findings: VulnerabilityFinding[]}> {
    if (!this.processRunner) return {completed: false, findings: []};
    const res = await this.processRunner.run({
      executable: pm,
      args: ['audit', '--json'],
      cwd: workingDirectory,
      timeoutMs: CLI_AUDIT_TIMEOUT_MS,
    });
    if (res.timedOut || !res.stdout.trim()) {
      return {completed: false, findings: []};
    }
    try {
      const parsed = JSON.parse(res.stdout) as Record<string, unknown> | null;
      if (!parsed || typeof parsed !== 'object') {
        return {completed: false, findings: []};
      }
      // If audit CLI returned only an error object (e.g., ENOLOCK / ERR_PNPM_AUDIT_ERROR) without audit payload
      if (parsed.error && !parsed.vulnerabilities && !parsed.advisories) {
        return {completed: false, findings: []};
      }
      const sourceLabel = pm === 'pnpm' ? 'pnpm audit CLI' : 'npm audit CLI';
      return {
        completed: true,
        findings: normalizeNpmAuditCliOutput(parsed, scopedDeps, scannedAt, sourceLabel),
      };
    } catch {
      return {completed: false, findings: []};
    }
  }

  private async runReadOnlyDotnetVulnCli(
    projectFolder: string,
    allDeps: readonly NormalizedDependency[],
    scannedAt: string,
  ): Promise<{completed: boolean; findings: VulnerabilityFinding[]}> {
    if (!this.processRunner) return {completed: false, findings: []};
    const res = await this.processRunner.run({
      executable: 'dotnet',
      args: ['list', 'package', '--vulnerable', '--include-transitive', '--format', 'json'],
      cwd: projectFolder,
      timeoutMs: CLI_AUDIT_TIMEOUT_MS,
    });
    if (res.timedOut || !res.stdout.trim()) {
      return {completed: false, findings: []};
    }
    try {
      const parsed = JSON.parse(res.stdout) as unknown;
      return {
        completed: true,
        findings: normalizeDotnetVulnerableJson(parsed, allDeps, scannedAt),
      };
    } catch {
      return {completed: false, findings: []};
    }
  }
}

function resolveEffectiveNodeScopes(
  explicitScopes: readonly NodeAuditScope[] | undefined,
  nodeDeps: readonly NormalizedDependency[],
  missingLockfiles: readonly string[],
  hasNodeLockfile: boolean,
): NodeAuditScope[] {
  if (explicitScopes && explicitScopes.length > 0) {
    return [...explicitScopes];
  }

  const byDir = new Map<string, NodeAuditScope>();
  const missingNodeDirs = new Set(
    missingLockfiles
      .filter((m) => !m.endsWith('packages.lock.json'))
      .map((m) => dirnameFromRel(m)),
  );

  for (const dep of nodeDeps) {
    const dir = dirnameFromRel(dep.lockfilePath ?? dep.sourceManifest);
    if (!byDir.has(dir)) {
      byDir.set(dir, {
        directoryRel: dir,
        packageManager: dep.packageManager,
        hasLockfile: Boolean(dep.lockfilePath) || (dir === '' && hasNodeLockfile && !missingNodeDirs.has(dir)),
        lockfilePath: dep.lockfilePath,
      });
    }
  }

  if (byDir.size === 0) {
    const firstPm = nodeDeps[0]?.packageManager ?? 'npm';
    return [
      {
        directoryRel: '',
        packageManager: firstPm,
        hasLockfile: hasNodeLockfile && !missingNodeDirs.has(''),
        lockfilePath: null,
      },
    ];
  }

  return [...byDir.values()];
}

function dirnameFromRel(relPath: string | null | undefined): string {
  if (!relPath) return '';
  const clean = relPath.split(' (')[0]?.trim() ?? relPath;
  const normalized = clean.replaceAll('\\', '/');
  const idx = normalized.lastIndexOf('/');
  return idx > 0 ? normalized.slice(0, idx) : '';
}

function extractCleanVersion(raw: string | null): string | null {
  if (!raw || raw.includes('$(')) return null;
  const match = /(\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?)/.exec(raw);
  return match?.[1] ?? null;
}
