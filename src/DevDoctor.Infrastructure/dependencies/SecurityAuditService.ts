import {
  determineAuditStatus,
  normalizeDotnetVulnerableJson,
  normalizeNpmAuditCliOutput,
  normalizeNpmBulkAdvisories,
  normalizeNuGetAdvisories,
  type Ecosystem,
  type IProcessRunner,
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
    hasNodeLockfile?: boolean;
    hasDotnetLockfile?: boolean;
    nowIso?: string;
  }): Promise<SecurityAuditResult> {
    const {dependencies, missingLockfiles, offline} = options;
    const scannedAt = options.nowIso ?? new Date().toISOString();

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
      error?: string;
    }> = [];
    const sources: string[] = [];
    const warnings: string[] = [];

    if (nodeDeps.length > 0) {
      const hasMissingNodeLock = missingLockfiles.some(
        (m) => !m.endsWith('packages.lock.json'),
      );
      let nodeResult = await this.auditNpmPackages(nodeDeps, dependencies, scannedAt);

      if (
        !nodeResult.completed &&
        this.processRunner &&
        options.projectFolder &&
        options.hasNodeLockfile
      ) {
        const cliFallback = await this.runReadOnlyNpmAuditCli(
          options.projectFolder,
          dependencies,
          scannedAt,
        );
        if (cliFallback.completed) {
          nodeResult = {
            completed: true,
            findings: cliFallback.findings,
          };
          sources.push('npm audit CLI');
        }
      } else if (nodeResult.completed) {
        sources.push('npm registry bulk advisory API');
      }

      findings.push(...nodeResult.findings);
      if (!nodeResult.completed && nodeResult.error) {
        warnings.push(`npm vulnerability audit unavailable: ${nodeResult.error}`);
      }
      ecosystemResults.push({
        ecosystem: 'nodejs',
        completed: nodeResult.completed,
        hasMissingLockfile: hasMissingNodeLock,
        error: nodeResult.error,
      });
    }

    if (dotnetDeps.length > 0) {
      const hasMissingDotnetLock = missingLockfiles.some((m) =>
        m.endsWith('packages.lock.json'),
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
          sources.push('dotnet list package CLI');
        }
      } else if (nugetResult.completed) {
        sources.push('NuGet advisory database');
      }

      findings.push(...nugetResult.findings);
      if (!nugetResult.completed && nugetResult.error) {
        warnings.push(`NuGet vulnerability audit unavailable: ${nugetResult.error}`);
      }
      ecosystemResults.push({
        ecosystem: 'dotnet',
        completed: nugetResult.completed,
        hasMissingLockfile: hasMissingDotnetLock,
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

  private async runReadOnlyNpmAuditCli(
    projectFolder: string,
    allDeps: readonly NormalizedDependency[],
    scannedAt: string,
  ): Promise<{completed: boolean; findings: VulnerabilityFinding[]}> {
    if (!this.processRunner) return {completed: false, findings: []};
    const res = await this.processRunner.run({
      executable: 'npm',
      args: ['audit', '--json'],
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
        findings: normalizeNpmAuditCliOutput(parsed, allDeps, scannedAt),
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

function extractCleanVersion(raw: string | null): string | null {
  if (!raw) return null;
  const match = /(\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?)/.exec(raw);
  return match?.[1] ?? null;
}
