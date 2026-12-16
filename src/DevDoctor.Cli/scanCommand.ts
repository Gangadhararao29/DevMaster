import crypto from 'node:crypto';
import {
  DetectionStatus,
  EnvironmentHealthService,
  ToolScanner,
  analyzeEnvironmentPathDiagnostics,
  type DetectionResult,
  type EnvironmentHealthReport,
  type PathDiagnosticFinding,
} from '../DevDoctor.Core/index.ts';
import {
  NodeEnvironmentProvider,
  NodeFileSystem,
  ProcessRunner,
  RefreshedEnvironmentProvider,
  SqliteStore,
  VersionFeedService,
  WindowsRegistryReader,
  type VersionFeedSnapshot,
} from '../DevDoctor.Infrastructure/index.ts';
import {getDefaultDbPath} from '../DevDoctor.App/localServer.ts';

export function formatScanReport(
  results: readonly DetectionResult[],
  pathFindings: readonly PathDiagnosticFinding[] = [],
  feeds?: VersionFeedSnapshot,
  health?: EnvironmentHealthReport,
): string {
  const lines: string[] = ['Dev Doctor — Machine Scan', ''];

  for (const result of results) {
    const statusLabel = result.status.toUpperCase();
    lines.push(`${result.displayName} (${result.toolId}) [${statusLabel}]`);

    if (result.activeVersion || result.activePath) {
      lines.push(
        `  Active: ${result.activeVersion ?? 'unknown'} -> ${result.activePath ?? 'not on PATH'}`,
      );
    }

    const metaParts: string[] = [];
    if (result.installSource) metaParts.push(`Source: ${result.installSource}`);
    if (result.architecture) metaParts.push(`Arch: ${result.architecture}`);
    if (result.versionManager) metaParts.push(`Manager: ${result.versionManager}`);
    if (metaParts.length > 0) {
      lines.push(`  Metadata: ${metaParts.join(' | ')}`);
    }

    if (result.versions.length === 0) {
      if (result.status === DetectionStatus.Missing) {
        lines.push('  No installations found.');
      } else if (result.status === DetectionStatus.Unknown) {
        lines.push('  Installation status could not be verified.');
      } else if (result.status === DetectionStatus.Unhealthy) {
        lines.push('  Installation detected but unhealthy.');
      }
    } else {
      const sdks = result.versions.filter((v) => v.kind === 'sdk');
      const runtimes = result.versions.filter((v) => v.kind === 'runtime');
      const binaries = result.versions.filter((v) => v.kind === 'cli');

      if (sdks.length > 0) {
        lines.push('  SDKs:');
        for (const sdk of sdks) {
          const marker = sdk.isActive ? ' (active)' : '';
          lines.push(`    - ${sdk.version}${marker} | ${sdk.path}`);
        }
      }

      if (runtimes.length > 0) {
        lines.push('  Runtimes:');
        for (const rt of runtimes) {
          const name = rt.runtimeName ? `${rt.runtimeName} ` : '';
          lines.push(`    - ${name}${rt.version} | ${rt.path}`);
        }
      }

      if (binaries.length > 0) {
        lines.push('  Versions:');
        for (const bin of binaries) {
          const marker = bin.isActive ? ' (active)' : '';
          lines.push(`    - ${bin.version}${marker} | ${bin.path}`);
        }
      }
    }

    if (result.warnings.length > 0) {
      lines.push('  Warnings:');
      for (const warning of result.warnings) {
        lines.push(`    ! ${warning}`);
      }
    }

    lines.push('');
  }

  if (pathFindings.length > 0) {
    lines.push('PATH Diagnostics:');
    for (const finding of pathFindings) {
      lines.push(`  [${finding.severity.toUpperCase()}] (${finding.code}) ${finding.message}`);
    }
    lines.push('');
  }

  if (health) {
    lines.push(`Operational Health [${health.overallStatus.toUpperCase()}]:`);
    for (const check of health.checks) {
      lines.push(`  [${check.status.toUpperCase()}] ${check.title}: ${check.summary}`);
    }
    lines.push('');
  }

  if (feeds) {
    lines.push('Release Feeds (.NET & Node.js):');
    for (const feed of [feeds.dotnet, feeds.nodejs]) {
      const label = feed.toolId === 'dotnet' ? '.NET' : 'Node.js';
      const staleNote = feed.isStale ? ` [STALE: ${feed.source}]` : '';
      lines.push(
        `  ${label}: Latest ${feed.latestVersion ?? 'n/a'} | LTS ${feed.ltsVersion ?? 'n/a'}${staleNote}`,
      );
    }
  }

  return lines.join('\n').trimEnd();
}

export async function runScan(
  jsonOutput: boolean,
  options: {offline?: boolean; dbPath?: string; failOnUnhealthy?: boolean} = {},
): Promise<number> {
  const processRunner = new ProcessRunner();
  const fs = new NodeFileSystem();
  const baseEnv = new NodeEnvironmentProvider();
  const registry = new WindowsRegistryReader(processRunner);
  const registrySnapshot = await registry.readPathValues();
  const env =
    baseEnv.platform === 'win32'
      ? new RefreshedEnvironmentProvider(baseEnv, registrySnapshot)
      : baseEnv;

  const scanner = new ToolScanner(processRunner, fs, env);
  const results = await scanner.scanAll();
  const pathFindings = await analyzeEnvironmentPathDiagnostics(
    results,
    env,
    fs,
    registrySnapshot,
  );
  const healthService = new EnvironmentHealthService(processRunner, fs, env);
  const health = await healthService.evaluate(results, pathFindings, registrySnapshot);

  let feeds: VersionFeedSnapshot | undefined;
  const store = new SqliteStore(options.dbPath ?? getDefaultDbPath());
  try {
    const feedService = new VersionFeedService(
      store,
      options.offline
        ? async () => {
            throw new Error('Offline mode requested');
          }
        : undefined,
    );
    feeds = await feedService.getFeeds({forceRefresh: !options.offline});

    const installedCount = results.filter((d) => d.status === DetectionStatus.Installed).length;
    store.insertHistory({
      id: crypto.randomUUID(),
      scannedAt: new Date().toISOString(),
      kind: 'machine-scan',
      projectPath: null,
      projectName: null,
      ready: health.overallStatus === 'healthy',
      summary: `${installedCount}/${results.length} tools installed · ${health.overallStatus}`,
      payloadJson: JSON.stringify({detections: results, pathFindings, health}),
    });
  } finally {
    store.close();
  }

  if (jsonOutput) {
    process.stdout.write(
      `${JSON.stringify({results, pathFindings, health, feeds}, null, 2)}\n`,
    );
  } else {
    process.stdout.write(`${formatScanReport(results, pathFindings, feeds, health)}\n`);
  }

  if (options.failOnUnhealthy && health.overallStatus === 'unhealthy') {
    return 2;
  }
  return 0;
}
