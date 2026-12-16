import type {SqliteStore} from '../storage/SqliteStore.ts';

export interface ToolReleaseInfo {
  readonly toolId: 'dotnet' | 'nodejs';
  readonly latestVersion: string | null;
  readonly ltsVersion: string | null;
  readonly ltsLabel: string | null;
  readonly source: 'live' | 'cache-stale' | 'unavailable';
  readonly isStale: boolean;
  readonly fetchedAt: string | null;
  readonly error?: string;
}

export interface VersionFeedSnapshot {
  readonly dotnet: ToolReleaseInfo;
  readonly nodejs: ToolReleaseInfo;
}

export type FetchFn = (
  input: string,
  init?: {signal?: AbortSignal},
) => Promise<{ok: boolean; status: number; json: () => Promise<unknown>}>;

const DOTNET_FEED_URL =
  'https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/releases-index.json';
const NODE_FEED_URL = 'https://nodejs.org/dist/index.json';
const FEED_TIMEOUT_MS = 4000;
const STALE_AFTER_MS = 24 * 60 * 60 * 1000;

export class VersionFeedService {
  private readonly store: SqliteStore;
  private readonly fetchFn: FetchFn;

  constructor(store: SqliteStore, fetchFn: FetchFn = globalThis.fetch as FetchFn) {
    this.store = store;
    this.fetchFn = fetchFn;
  }

  async getFeeds(options: {forceRefresh?: boolean; nowMs?: number} = {}): Promise<VersionFeedSnapshot> {
    const nowMs = options.nowMs ?? Date.now();
    const [dotnet, nodejs] = await Promise.all([
      this.getDotNetFeed(options.forceRefresh ?? false, nowMs),
      this.getNodeFeed(options.forceRefresh ?? false, nowMs),
    ]);
    return {dotnet, nodejs};
  }

  private async getDotNetFeed(
    forceRefresh: boolean,
    nowMs: number,
  ): Promise<ToolReleaseInfo> {
    const cached = this.store.getFeedCache('dotnet');
    if (!forceRefresh && cached) {
      const ageMs = nowMs - Date.parse(cached.fetchedAt);
      if (Number.isFinite(ageMs) && ageMs >= 0 && ageMs < STALE_AFTER_MS) {
        const parsed = JSON.parse(cached.payloadJson) as {
          latestVersion: string | null;
          ltsVersion: string | null;
          ltsLabel: string | null;
        };
        return {
          toolId: 'dotnet',
          latestVersion: parsed.latestVersion,
          ltsVersion: parsed.ltsVersion,
          ltsLabel: parsed.ltsLabel,
          source: 'live',
          isStale: false,
          fetchedAt: cached.fetchedAt,
        };
      }
    }

    try {
      const data = (await this.fetchJsonWithTimeout(DOTNET_FEED_URL)) as {
        'releases-index'?: Array<{
          'channel-version'?: string;
          'latest-sdk'?: string;
          'release-type'?: string;
          'support-phase'?: string;
        }>;
      };

      const channels = (data['releases-index'] ?? []).filter(
        (c) => c['support-phase'] === 'active' || c['support-phase'] === 'lts',
      );
      const latestChannel = channels[0];
      const ltsChannel = channels.find((c) => c['release-type'] === 'lts');

      const summary = {
        latestVersion: latestChannel?.['latest-sdk'] ?? null,
        ltsVersion: ltsChannel?.['latest-sdk'] ?? null,
        ltsLabel: ltsChannel?.['channel-version']
          ? `.NET ${ltsChannel['channel-version']} LTS`
          : null,
      };
      const fetchedAt = new Date(nowMs).toISOString();
      this.store.saveFeedCache('dotnet', JSON.stringify(summary), fetchedAt);

      return {
        toolId: 'dotnet',
        ...summary,
        source: 'live',
        isStale: false,
        fetchedAt,
      };
    } catch (error) {
      if (cached) {
        const parsed = JSON.parse(cached.payloadJson) as {
          latestVersion: string | null;
          ltsVersion: string | null;
          ltsLabel: string | null;
        };
        return {
          toolId: 'dotnet',
          ...parsed,
          source: 'cache-stale',
          isStale: true,
          fetchedAt: cached.fetchedAt,
          error: error instanceof Error ? error.message : 'Feed refresh failed',
        };
      }

      return {
        toolId: 'dotnet',
        latestVersion: null,
        ltsVersion: null,
        ltsLabel: null,
        source: 'unavailable',
        isStale: true,
        fetchedAt: null,
        error: error instanceof Error ? error.message : 'Feed unavailable offline',
      };
    }
  }

  private async getNodeFeed(
    forceRefresh: boolean,
    nowMs: number,
  ): Promise<ToolReleaseInfo> {
    const cached = this.store.getFeedCache('nodejs');
    if (!forceRefresh && cached) {
      const ageMs = nowMs - Date.parse(cached.fetchedAt);
      if (Number.isFinite(ageMs) && ageMs >= 0 && ageMs < STALE_AFTER_MS) {
        const parsed = JSON.parse(cached.payloadJson) as {
          latestVersion: string | null;
          ltsVersion: string | null;
          ltsLabel: string | null;
        };
        return {
          toolId: 'nodejs',
          latestVersion: parsed.latestVersion,
          ltsVersion: parsed.ltsVersion,
          ltsLabel: parsed.ltsLabel,
          source: 'live',
          isStale: false,
          fetchedAt: cached.fetchedAt,
        };
      }
    }

    try {
      const releases = (await this.fetchJsonWithTimeout(NODE_FEED_URL)) as Array<{
        version?: string;
        lts?: string | false;
      }>;

      const latest = releases[0]?.version?.replace(/^v/, '') ?? null;
      const ltsEntry = releases.find((r) => typeof r.lts === 'string' && r.lts.length > 0);
      const summary = {
        latestVersion: latest,
        ltsVersion: ltsEntry?.version?.replace(/^v/, '') ?? null,
        ltsLabel: typeof ltsEntry?.lts === 'string' ? `LTS ${ltsEntry.lts}` : null,
      };

      const fetchedAt = new Date(nowMs).toISOString();
      this.store.saveFeedCache('nodejs', JSON.stringify(summary), fetchedAt);

      return {
        toolId: 'nodejs',
        ...summary,
        source: 'live',
        isStale: false,
        fetchedAt,
      };
    } catch (error) {
      if (cached) {
        const parsed = JSON.parse(cached.payloadJson) as {
          latestVersion: string | null;
          ltsVersion: string | null;
          ltsLabel: string | null;
        };
        return {
          toolId: 'nodejs',
          ...parsed,
          source: 'cache-stale',
          isStale: true,
          fetchedAt: cached.fetchedAt,
          error: error instanceof Error ? error.message : 'Feed refresh failed',
        };
      }

      return {
        toolId: 'nodejs',
        latestVersion: null,
        ltsVersion: null,
        ltsLabel: null,
        source: 'unavailable',
        isStale: true,
        fetchedAt: null,
        error: error instanceof Error ? error.message : 'Feed unavailable offline',
      };
    }
  }

  private async fetchJsonWithTimeout(url: string): Promise<unknown> {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), FEED_TIMEOUT_MS);
    try {
      const res = await this.fetchFn(url, {signal: controller.signal});
      if (!res.ok) {
        throw new Error(`HTTP ${res.status} fetching release feed`);
      }
      return await res.json();
    } finally {
      clearTimeout(timer);
    }
  }
}
