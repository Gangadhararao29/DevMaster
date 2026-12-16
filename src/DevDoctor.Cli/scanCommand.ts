import {
  DetectionStatus,
  ToolScanner,
  analyzePathDiagnostics,
  type DetectionResult,
  type PathDiagnosticFinding,
} from '../DevDoctor.Core/index.ts';
import {
  NodeEnvironmentProvider,
  NodeFileSystem,
  ProcessRunner,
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

    if (result.versions.length === 0) {
      if (result.status === DetectionStatus.Missing) {
        lines.push('  No installations found.');
      } else if (result.status === DetectionStatus.Unknown) {
        lines.push('  Installation status could not be verified.');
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
  options: {offline?: boolean} = {},
): Promise<number> {
  const processRunner = new ProcessRunner();
  const fs = new NodeFileSystem();
  const env = new NodeEnvironmentProvider();
  const registry = new WindowsRegistryReader(processRunner);

  const scanner = new ToolScanner(processRunner, fs, env);
  const results = await scanner.scanAll();
  const registrySnapshot = await registry.readPathValues();
  const pathFindings = analyzePathDiagnostics(results, env, registrySnapshot);

  let feeds: VersionFeedSnapshot | undefined;
  const store = new SqliteStore(getDefaultDbPath());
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
  } finally {
    store.close();
  }

  if (jsonOutput) {
    process.stdout.write(
      `${JSON.stringify({results, pathFindings, feeds}, null, 2)}\n`,
    );
  } else {
    process.stdout.write(`${formatScanReport(results, pathFindings, feeds)}\n`);
  }
  return 0;
}
