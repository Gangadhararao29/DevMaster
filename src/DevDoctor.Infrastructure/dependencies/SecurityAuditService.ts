import {
  determineAuditStatus,
  joinPath,
  normalizeDotnetVulnerableJson,
  normalizeNpmAuditCliOutput,
  normalizeNpmBulkAdvisories,
  normalizeNuGetAdvisories,
  type DotnetAuditTarget,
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
    dotnetAuditTargets?: readonly DotnetAuditTarget[];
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
        const effectiveTargets = resolveEffectiveDotnetTargets(
          options.dotnetAuditTargets,
          dotnetDeps,
        );
        const cliFallback = await this.runReadOnlyDotnetVulnCli(
          options.projectFolder,
          dependencies,
          scannedAt,
          effectiveTargets,
        );
        if (cliFallback.completed || cliFallback.findings.length > 0) {
          addSource('dotnet list package CLI');
        }
        nugetResult = {
          completed: cliFallback.completed,
          incompleteCoverage: cliFallback.incompleteCoverage,
          findings: cliFallback.findings,
          warnings: cliFallback.warnings,
          error: cliFallback.error ?? nugetResult.error,
        };
      } else if (nugetResult.completed) {
        addSource('NuGet advisory database');
      }

      findings.push(...nugetResult.findings);
      warnings.push(...nugetResult.warnings);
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
        incompleteCoverage:
          hasUnresolvedDotnetVersions || nugetResult.incompleteCoverage,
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
  ): Promise<{
    completed: boolean;
    incompleteCoverage: boolean;
    findings: VulnerabilityFinding[];
    warnings: string[];
    error?: string;
  }> {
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
            incompleteCoverage: false,
            findings: normalizeNuGetAdvisories(matched, allDeps, scannedAt),
            warnings: [],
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
          incompleteCoverage: true,
          findings: [],
          warnings: [],
          error: `HTTP ${res.status} from NuGet vulnerability index`,
        };
      }

      const pages = (await res.json()) as unknown;
      if (!Array.isArray(pages)) {
        return {
          completed: false,
          incompleteCoverage: true,
          findings: [],
          warnings: [],
          error: 'NuGet vulnerability index did not return an advisory page array',
        };
      }

      const rawEntries = pages as Array<{['@id']?: unknown; ['@name']?: unknown}>;
      const pageUrls = rawEntries
        .map((p) => p?.['@id'])
        .filter((u): u is string => typeof u === 'string' && u.startsWith('https://'));
      const invalidIndexEntries = rawEntries.length - pageUrls.length;

      if (pageUrls.length === 0) {
        return {
          completed: false,
          incompleteCoverage: true,
          findings: [],
          warnings: [],
          error: 'NuGet vulnerability index contained no valid advisory pages',
        };
      }

      const pagesToFetch = pageUrls.slice(0, MAX_NUGET_VULN_PAGES);
      const truncatedPages = Math.max(0, pageUrls.length - pagesToFetch.length);

      const matchedAdvisories: Record<string, NuGetVulnerabilityRecord[]> = {};
      const fullAdvisoriesForCache: Record<string, NuGetVulnerabilityRecord[]> = {};
      let pagesFetched = 0;
      let failedPages = 0;

      for (const pageUrl of pagesToFetch) {
        try {
          const pageRes = await this.fetchFn(pageUrl, {
            method: 'GET',
            signal: controller.signal,
          });
          if (!pageRes.ok) {
            failedPages += 1;
            continue;
          }
          const pageJson = (await pageRes.json()) as unknown;
          if (!pageJson || typeof pageJson !== 'object' || Array.isArray(pageJson)) {
            failedPages += 1;
            continue;
          }
          pagesFetched += 1;
          for (const [pkgLower, entries] of Object.entries(
            pageJson as Record<string, readonly NuGetVulnerabilityRecord[]>,
          )) {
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
        } catch {
          failedPages += 1;
        }
      }

      if (pagesFetched === 0) {
        return {
          completed: false,
          incompleteCoverage: true,
          findings: [],
          warnings: [],
          error: 'Failed to retrieve NuGet vulnerability advisory pages',
        };
      }

      const incompleteReasons: string[] = [];
      if (failedPages > 0) {
        incompleteReasons.push(
          `${failedPages} of ${pagesToFetch.length} advisory page(s) failed`,
        );
      }
      if (truncatedPages > 0) {
        incompleteReasons.push(
          `${truncatedPages} additional advisory page(s) exceeded the ${MAX_NUGET_VULN_PAGES}-page scan cap (${pageUrls.length} total)`,
        );
      }
      if (invalidIndexEntries > 0) {
        incompleteReasons.push(
          `${invalidIndexEntries} invalid advisory index entry/entries skipped`,
        );
      }

      const incompleteCoverage = incompleteReasons.length > 0;
      const partialWarnings = incompleteCoverage
        ? [
            `NuGet advisory feed coverage is incomplete: ${incompleteReasons.join('; ')}. Clean status cannot be guaranteed.`,
          ]
        : [];

      // Only persist the advisory cache when every expected page completed without truncation or failures
      if (!incompleteCoverage) {
        this.store?.saveFeedCache(
          'nuget:vulnerability-map',
          JSON.stringify(fullAdvisoriesForCache),
          new Date().toISOString(),
        );
      }

      return {
        completed: true,
        incompleteCoverage,
        findings: normalizeNuGetAdvisories(matchedAdvisories, allDeps, scannedAt),
        warnings: partialWarnings,
      };
    } catch (error) {
      return {
        completed: false,
        incompleteCoverage: true,
        findings: [],
        warnings: [],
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
    targets: readonly DotnetAuditTarget[],
  ): Promise<{
    completed: boolean;
    incompleteCoverage: boolean;
    findings: VulnerabilityFinding[];
    warnings: string[];
    error?: string;
  }> {
    if (!this.processRunner) {
      return {
        completed: false,
        incompleteCoverage: true,
        findings: [],
        warnings: [],
        error: 'dotnet CLI process runner unavailable',
      };
    }

    const aggregatedFindings: VulnerabilityFinding[] = [];
    const seenFindingIds = new Set<string>();
    const warnings: string[] = [];
    let successfulRuns = 0;
    let failedRuns = 0;
    let incompleteCoverage = false;
    let lastError: string | undefined;

    const addFindings = (list: readonly VulnerabilityFinding[]) => {
      for (const item of list) {
        if (!seenFindingIds.has(item.id)) {
          seenFindingIds.add(item.id);
          aggregatedFindings.push(item);
        }
      }
    };

    const runSingleTarget = async (
      targetPath: string,
      expectedManifests: readonly string[],
    ): Promise<{ok: boolean; findings: VulnerabilityFinding[]; incomplete: boolean; error?: string}> => {
      const args = targetPath
        ? ['list', targetPath, 'package', '--vulnerable', '--include-transitive', '--format', 'json']
        : ['list', 'package', '--vulnerable', '--include-transitive', '--format', 'json'];
      const res = await this.processRunner!.run({
        executable: 'dotnet',
        args,
        cwd: projectFolder,
        timeoutMs: CLI_AUDIT_TIMEOUT_MS,
      });

      if (res.timedOut || !res.stdout.trim()) {
        return {
          ok: false,
          findings: [],
          incomplete: true,
          error:
            res.errorMessage ||
            res.stderr.trim() ||
            `dotnet list ${targetPath || 'package'} returned no JSON output`,
        };
      }

      try {
        const parsed = JSON.parse(res.stdout) as {
          problems?: Array<{level?: string; text?: string}>;
          projects?: Array<{path?: string; frameworks?: unknown[]}>;
        } | null;
        if (!parsed || typeof parsed !== 'object') {
          return {
            ok: false,
            findings: [],
            incomplete: true,
            error: `dotnet list ${targetPath || 'package'} returned invalid JSON payload`,
          };
        }

        const errorProblems = (parsed.problems ?? []).filter(
          (p) => p?.level?.toLowerCase() === 'error' || Boolean(p?.text && /unable to|restore|assets/i.test(p.text)),
        );
        for (const prob of errorProblems) {
          if (prob.text) {
            warnings.push(
              `.NET project vulnerability audit issue (${targetPath || 'project'}): ${prob.text}`,
            );
          }
        }

        const targetFindings = normalizeDotnetVulnerableJson(parsed, allDeps, scannedAt, {
          targetManifest: targetPath || undefined,
          projectFolder,
        });

        const returnedProjects = (parsed.projects ?? [])
          .map((p) => normalizeRelProjectPath(p?.path, projectFolder))
          .filter((p): p is string => Boolean(p));

        let missingExpected = false;
        if (expectedManifests.length > 0 && returnedProjects.length > 0) {
          for (const expected of expectedManifests) {
            const normExpected = expected.replaceAll('\\', '/').toLowerCase();
            const covered = returnedProjects.some(
              (ret) =>
                ret === normExpected ||
                ret.endsWith(`/${normExpected}`) ||
                normExpected.endsWith(`/${ret}`),
            );
            if (!covered) {
              missingExpected = true;
              warnings.push(
                `.NET project vulnerability audit skipped or omitted ${expected}; coverage is incomplete.`,
              );
            }
          }
        } else if (expectedManifests.length > 0 && returnedProjects.length === 0 && !targetPath.toLowerCase().endsWith('.sln')) {
          // Single-project query returned no projects array at all with nonzero/problem output
          if (errorProblems.length > 0 || (res.exitCode !== 0 && res.exitCode !== null)) {
            return {
              ok: false,
              findings: targetFindings,
              incomplete: true,
              error:
                errorProblems[0]?.text ||
                res.stderr.trim() ||
                `dotnet list failed for ${targetPath}`,
            };
          }
        }

        const hasProblemError = errorProblems.length > 0;
        const projectsWithoutFrameworks = (parsed.projects ?? []).some(
          (p) => p?.frameworks === undefined,
        );

        return {
          ok: true,
          findings: targetFindings,
          incomplete: hasProblemError || missingExpected || projectsWithoutFrameworks,
        };
      } catch {
        return {
          ok: false,
          findings: [],
          incomplete: true,
          error:
            res.stderr.trim() ||
            `Failed to parse dotnet list JSON for ${targetPath || 'project'}`,
        };
      }
    };

    for (const target of targets) {
      const outcome = await runSingleTarget(target.target, target.coveredManifests);
      if (outcome.ok) {
        successfulRuns += 1;
        addFindings(outcome.findings);
        if (outcome.incomplete) {
          incompleteCoverage = true;
        }
      } else if (
        target.target.toLowerCase().endsWith('.sln') &&
        target.coveredManifests.length > 0
      ) {
        // Solution-level dotnet list failed; fall back to auditing individual .csproj/.fsproj targets
        let anySubSucceeded = false;
        let allSubSucceeded = true;
        for (const manifest of target.coveredManifests) {
          const subOutcome = await runSingleTarget(manifest, [manifest]);
          if (subOutcome.ok) {
            anySubSucceeded = true;
            successfulRuns += 1;
            addFindings(subOutcome.findings);
            if (subOutcome.incomplete) {
              incompleteCoverage = true;
            }
          } else {
            allSubSucceeded = false;
            failedRuns += 1;
            incompleteCoverage = true;
            lastError = subOutcome.error ?? lastError;
            warnings.push(
              `.NET project vulnerability audit failed for ${manifest}: ${subOutcome.error ?? 'unknown error'}.`,
            );
          }
        }
        if (!anySubSucceeded && !allSubSucceeded) {
          lastError = outcome.error ?? lastError;
        }
      } else {
        failedRuns += 1;
        incompleteCoverage = true;
        lastError = outcome.error ?? lastError;
        if (target.target) {
          warnings.push(
            `.NET project vulnerability audit failed for ${target.target}: ${outcome.error ?? 'unknown error'}.`,
          );
        }
      }
    }

    return {
      completed: successfulRuns > 0,
      incompleteCoverage: incompleteCoverage || failedRuns > 0,
      findings: aggregatedFindings,
      warnings,
      error: successfulRuns === 0 ? lastError : undefined,
    };
  }
}

function resolveEffectiveDotnetTargets(
  explicitTargets: readonly DotnetAuditTarget[] | undefined,
  dotnetDeps: readonly NormalizedDependency[],
): DotnetAuditTarget[] {
  if (explicitTargets && explicitTargets.length > 0) {
    return [...explicitTargets];
  }
  const byManifest = new Map<string, DotnetAuditTarget>();
  for (const dep of dotnetDeps) {
    const cleanManifest = dep.sourceManifest.split(' (')[0]?.trim() ?? '';
    const lower = cleanManifest.toLowerCase();
    if (
      (lower.endsWith('.csproj') || lower.endsWith('.fsproj')) &&
      !byManifest.has(lower)
    ) {
      byManifest.set(lower, {
        target: cleanManifest,
        coveredManifests: [cleanManifest],
      });
    }
  }
  if (byManifest.size > 0) {
    return [...byManifest.values()];
  }
  return [{target: '', coveredManifests: []}];
}

function normalizeRelProjectPath(
  rawPath: string | undefined,
  projectFolder: string,
): string | null {
  if (!rawPath) return null;
  const norm = rawPath.replaceAll('\\', '/').trim();
  const rootNorm = projectFolder.replaceAll('\\', '/').replace(/\/+$/, '');
  if (rootNorm && norm.toLowerCase().startsWith(`${rootNorm.toLowerCase()}/`)) {
    return norm.slice(rootNorm.length + 1).toLowerCase();
  }
  return norm.toLowerCase();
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
