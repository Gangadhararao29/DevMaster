import {
  separateStableAndPrerelease,
  type Ecosystem,
  type PackageMetadata,
  type PackageVersionDetail,
} from '../../DevDoctor.Core/index.ts';
import type {SqliteStore} from '../storage/SqliteStore.ts';

export type RegistryFetchFn = (
  input: string,
  init?: {
    method?: string;
    headers?: Record<string, string>;
    body?: string;
    signal?: AbortSignal;
  },
) => Promise<{ok: boolean; status: number; json: () => Promise<unknown>}>;

const NPM_REGISTRY_BASE = 'https://registry.npmjs.org';
const NUGET_FLATCONTAINER_BASE = 'https://api.nuget.org/v3-flatcontainer';
const NUGET_REGISTRATION_BASE = 'https://api.nuget.org/v3/registration5-gz-semver2';
const METADATA_TIMEOUT_MS = 4500;
const STALE_AFTER_MS = 12 * 60 * 60 * 1000;
const VALID_PACKAGE_NAME = /^[@A-Za-z0-9._/-]+$/;

interface CachedPackagePayload {
  readonly latestStableVersion: string | null;
  readonly latestPrereleaseVersion: string | null;
  readonly versions: readonly string[];
  readonly deprecatedMessage: string | null;
  readonly versionDetails?: Readonly<Record<string, PackageVersionDetail>>;
}

export class PackageMetadataService {
  private readonly store: SqliteStore;
  private readonly fetchFn: RegistryFetchFn;

  constructor(
    store: SqliteStore,
    fetchFn: RegistryFetchFn = globalThis.fetch as unknown as RegistryFetchFn,
  ) {
    this.store = store;
    this.fetchFn = fetchFn;
  }

  async getBatchMetadata(
    requests: ReadonlyArray<{ecosystem: Ecosystem; name: string}>,
    options: {offline?: boolean; forceRefresh?: boolean; nowMs?: number; concurrency?: number} = {},
  ): Promise<Map<string, PackageMetadata>> {
    const result = new Map<string, PackageMetadata>();
    const unique = new Map<string, {ecosystem: Ecosystem; name: string}>();
    for (const req of requests) {
      const key = `${req.ecosystem}:${req.name.toLowerCase()}`;
      if (!unique.has(key)) {
        unique.set(key, req);
      }
    }

    const items = [...unique.entries()];
    const concurrency = Math.max(1, Math.min(8, options.concurrency ?? 6));
    let cursor = 0;

    const worker = async () => {
      while (cursor < items.length) {
        const idx = cursor;
        cursor += 1;
        const [key, item] = items[idx]!;
        const meta = await this.getPackageMetadata(item.ecosystem, item.name, options);
        result.set(key, meta);
      }
    };

    await Promise.all(
      Array.from({length: Math.min(concurrency, Math.max(1, items.length))}, () => worker()),
    );
    return result;
  }

  async getPackageMetadata(
    ecosystem: Ecosystem,
    name: string,
    options: {offline?: boolean; forceRefresh?: boolean; nowMs?: number} = {},
  ): Promise<PackageMetadata> {
    const nowMs = options.nowMs ?? Date.now();
    const cleanName = name.trim();
    const cacheKey = `${ecosystem}:${cleanName.toLowerCase()}`;
    const cached = this.store.getPackageMetadataCache(cacheKey);

    if (!VALID_PACKAGE_NAME.test(cleanName) || cleanName.includes('..')) {
      return {
        ecosystem,
        name: cleanName,
        latestStableVersion: null,
        latestPrereleaseVersion: null,
        versions: [],
        deprecatedMessage: null,
        source: 'unavailable',
        isStale: true,
        fetchedAt: null,
        error: `Skipped invalid package name "${cleanName}".`,
      };
    }

    if (cached && !options.forceRefresh) {
      const ageMs = nowMs - Date.parse(cached.fetchedAt);
      const isFresh = Number.isFinite(ageMs) && ageMs >= 0 && ageMs < STALE_AFTER_MS;
      if (isFresh || options.offline) {
        const parsed = safeParseCachedPayload(cached.payloadJson);
        if (parsed) {
          return {
            ecosystem,
            name: cleanName,
            ...parsed,
            source: isFresh ? 'live' : 'cache-stale',
            isStale: !isFresh,
            fetchedAt: cached.fetchedAt,
          };
        }
      }
    }

    if (options.offline) {
      return {
        ecosystem,
        name: cleanName,
        latestStableVersion: null,
        latestPrereleaseVersion: null,
        versions: [],
        deprecatedMessage: null,
        source: 'unavailable',
        isStale: true,
        fetchedAt: null,
        error: 'Metadata unavailable in offline mode (not cached).',
      };
    }

    try {
      const fetched =
        ecosystem === 'nodejs'
          ? await this.fetchNpmMetadata(cleanName)
          : await this.fetchNuGetMetadata(cleanName);

      const fetchedAt = new Date(nowMs).toISOString();
      this.store.savePackageMetadataCache(
        cacheKey,
        ecosystem,
        cleanName,
        JSON.stringify(fetched),
        fetchedAt,
      );

      return {
        ecosystem,
        name: cleanName,
        ...fetched,
        source: 'live',
        isStale: false,
        fetchedAt,
      };
    } catch (error) {
      if (cached) {
        const parsed = safeParseCachedPayload(cached.payloadJson);
        if (parsed) {
          return {
            ecosystem,
            name: cleanName,
            ...parsed,
            source: 'cache-stale',
            isStale: true,
            fetchedAt: cached.fetchedAt,
            error: error instanceof Error ? error.message : 'Registry lookup failed',
          };
        }
      }

      return {
        ecosystem,
        name: cleanName,
        latestStableVersion: null,
        latestPrereleaseVersion: null,
        versions: [],
        deprecatedMessage: null,
        source: 'unavailable',
        isStale: true,
        fetchedAt: null,
        error: error instanceof Error ? error.message : 'Registry unavailable',
      };
    }
  }

  private async fetchNpmMetadata(name: string): Promise<CachedPackagePayload> {
    const encoded = encodeNpmPackageName(name);
    const data = (await this.fetchJsonWithTimeout(`${NPM_REGISTRY_BASE}/${encoded}`, {
      Accept: 'application/vnd.npm.install-v1+json, application/json',
    })) as {
      'dist-tags'?: Record<string, string>;
      versions?: Record<
        string,
        {
          deprecated?: string;
          engines?: {node?: string};
        }
      >;
    };

    const allVersions = Object.keys(data.versions ?? {});
    const split = separateStableAndPrerelease(allVersions);
    const distLatest = data['dist-tags']?.latest?.trim();
    const latestStableVersion =
      distLatest && !distLatest.includes('-')
        ? distLatest
        : split.latestStable;

    const latestMeta = latestStableVersion ? data.versions?.[latestStableVersion] : undefined;
    const versionDetails: Record<string, PackageVersionDetail> = {};
    // Keep compact per-version engine/deprecation metadata for compatibility checks
    for (const ver of split.stableVersions.slice(0, 60)) {
      const meta = data.versions?.[ver];
      if (!meta) continue;
      if (meta.deprecated || meta.engines?.node) {
        versionDetails[ver] = {
          ...(meta.deprecated ? {deprecated: meta.deprecated} : {}),
          ...(meta.engines?.node ? {enginesNode: meta.engines.node} : {}),
        };
      }
    }

    return {
      latestStableVersion: latestStableVersion ?? null,
      latestPrereleaseVersion: split.latestPrerelease,
      versions: [...split.stableVersions, ...split.prereleaseVersions].slice(0, 120),
      deprecatedMessage:
        typeof latestMeta?.deprecated === 'string' && latestMeta.deprecated.trim()
          ? latestMeta.deprecated.trim()
          : null,
      versionDetails,
    };
  }

  private async fetchNuGetMetadata(name: string): Promise<CachedPackagePayload> {
    const lowerName = encodeURIComponent(name.toLowerCase());
    const indexData = (await this.fetchJsonWithTimeout(
      `${NUGET_FLATCONTAINER_BASE}/${lowerName}/index.json`,
    )) as {versions?: string[]};

    const allVersions = Array.isArray(indexData.versions) ? indexData.versions : [];
    const split = separateStableAndPrerelease(allVersions);

    let deprecatedMessage: string | null = null;
    const versionDetails: Record<string, PackageVersionDetail> = {};

    // Best-effort registration check for deprecation & TFMs (ignore if registration fails or is paged externally)
    try {
      const reg = (await this.fetchJsonWithTimeout(
        `${NUGET_REGISTRATION_BASE}/${lowerName}/index.json`,
      )) as {
        items?: Array<{
          items?: Array<{
            catalogEntry?: {
              version?: string;
              deprecation?: {message?: string; reasons?: string[]};
              dependencyGroups?: Array<{targetFramework?: string}>;
            };
          }>;
        }>;
      };

      for (const page of reg.items ?? []) {
        for (const leaf of page.items ?? []) {
          const entry = leaf.catalogEntry;
          if (!entry?.version) continue;
          const tfms = (entry.dependencyGroups ?? [])
            .map((g) => g.targetFramework)
            .filter((t): t is string => Boolean(t));
          const depMsg = entry.deprecation
            ? entry.deprecation.message ||
              (entry.deprecation.reasons?.join(', ') ?? 'Deprecated NuGet package')
            : null;
          if (depMsg && entry.version === split.latestStable) {
            deprecatedMessage = depMsg;
          }
          if (tfms.length > 0 || depMsg) {
            versionDetails[entry.version] = {
              ...(depMsg ? {deprecated: depMsg} : {}),
              ...(tfms.length > 0 ? {targetFrameworks: tfms} : {}),
            };
          }
        }
      }
    } catch {
      // Flatcontainer version list already succeeded; keep registration enrichment best-effort.
    }

    return {
      latestStableVersion: split.latestStable,
      latestPrereleaseVersion: split.latestPrerelease,
      versions: [...split.stableVersions, ...split.prereleaseVersions].slice(0, 120),
      deprecatedMessage,
      versionDetails,
    };
  }

  private async fetchJsonWithTimeout(
    url: string,
    headers?: Record<string, string>,
  ): Promise<unknown> {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), METADATA_TIMEOUT_MS);
    try {
      const res = await this.fetchFn(url, {
        method: 'GET',
        headers,
        signal: controller.signal,
      });
      if (!res.ok) {
        throw new Error(`HTTP ${res.status} querying package metadata`);
      }
      return await res.json();
    } finally {
      clearTimeout(timer);
    }
  }
}

function encodeNpmPackageName(name: string): string {
  if (name.startsWith('@')) {
    const slash = name.indexOf('/');
    if (slash > 0) {
      return `@${encodeURIComponent(name.slice(1, slash))}%2F${encodeURIComponent(name.slice(slash + 1))}`;
    }
  }
  return encodeURIComponent(name);
}

function safeParseCachedPayload(raw: string): CachedPackagePayload | null {
  try {
    return JSON.parse(raw) as CachedPackagePayload;
  } catch {
    return null;
  }
}
