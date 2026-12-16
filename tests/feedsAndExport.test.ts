import {describe, expect, it} from 'vitest';
import {DetectionStatus} from '../src/DevDoctor.Core/index.ts';
import {
  SqliteStore,
  VersionFeedService,
  exportTeamManifest,
  exportWinGetConfigurationYaml,
} from '../src/DevDoctor.Infrastructure/index.ts';

describe('Release feeds offline cache and exports (M6 & M7)', () => {
  it('fetches live feeds, caches in SQLite, and serves stale cache when offline', async () => {
    const store = new SqliteStore(':memory:');
    try {
      const liveService = new VersionFeedService(store, async (url) => {
        if (url.includes('dotnet')) {
          return {
            ok: true,
            status: 200,
            json: async () => ({
              'releases-index': [
                {'channel-version': '10.0', 'latest-sdk': '10.0.100', 'release-type': 'lts', 'support-phase': 'active'},
              ],
            }),
          };
        }
        return {
          ok: true,
          status: 200,
          json: async () => [
            {version: 'v23.4.0', lts: false},
            {version: 'v22.14.0', lts: 'Jod'},
          ],
        };
      });

      const liveSnapshot = await liveService.getFeeds({forceRefresh: true, nowMs: 1_000_000});
      expect(liveSnapshot.dotnet.latestVersion).toBe('10.0.100');
      expect(liveSnapshot.dotnet.isStale).toBe(false);
      expect(liveSnapshot.nodejs.latestVersion).toBe('23.4.0');
      expect(liveSnapshot.nodejs.ltsVersion).toBe('22.14.0');
      expect(liveSnapshot.nodejs.isStale).toBe(false);

      // Now simulate offline network after cache expires (>24h)
      const offlineService = new VersionFeedService(store, async () => {
        throw new Error('ENOTFOUND');
      });

      const staleSnapshot = await offlineService.getFeeds({
        forceRefresh: true,
        nowMs: 1_000_000 + 48 * 60 * 60 * 1000,
      });

      expect(staleSnapshot.dotnet.source).toBe('cache-stale');
      expect(staleSnapshot.dotnet.isStale).toBe(true);
      expect(staleSnapshot.dotnet.latestVersion).toBe('10.0.100');
      expect(staleSnapshot.nodejs.source).toBe('cache-stale');
      expect(staleSnapshot.nodejs.isStale).toBe(true);
      expect(staleSnapshot.nodejs.ltsVersion).toBe('22.14.0');
    } finally {
      store.close();
    }
  });

  it('exports valid WinGet DSC YAML and Team Manifest JSON', () => {
    const detections = [
      {
        toolId: 'git',
        displayName: 'Git',
        status: DetectionStatus.Installed,
        versions: [{version: '2.47.1', path: 'C:\\Program Files\\Git\\cmd\\git.exe', isActive: true, kind: 'cli' as const}],
        activeVersion: '2.47.1',
        activePath: 'C:\\Program Files\\Git\\cmd\\git.exe',
        detectionMethod: 'executable-probe',
        warnings: [],
      },
    ];

    const yaml = exportWinGetConfigurationYaml(detections, null);
    expect(yaml).toContain('configurationVersion: 0.2.0');
    expect(yaml).toContain('id: Git.Git');

    const manifest = exportTeamManifest(detections, null);
    expect(manifest.schemaVersion).toBe('1.0');
    expect(manifest.tools.find((t) => t.toolId === 'git')?.detectedVersion).toBe('2.47.1');
  });
});
