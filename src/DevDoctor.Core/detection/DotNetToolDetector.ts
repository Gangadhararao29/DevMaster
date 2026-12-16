import type {
  IEnvironmentProvider,
  IFileSystem,
  IProcessRunner,
} from '../abstractions/EnvironmentAbstractions.ts';
import {
  DetectionStatus,
  type DetectedVersion,
  type DetectionResult,
} from '../models/DetectionResult.ts';
import type {ToolDefinition} from '../models/ToolDefinition.ts';
import type {IToolDetector} from './IToolDetector.ts';
import {discoverExecutables, joinPath, normalizePathKey} from './PathResolver.ts';

const DOTNET_PROBE_TIMEOUT_MS = 5000;
const SDK_LINE_REGEX = /^([^\s\[]+)\s+\[(.+)\]$/;
const RUNTIME_LINE_REGEX = /^([^\s]+)\s+([^\s\[]+)\s+\[(.+)\]$/;

export class DotNetToolDetector implements IToolDetector {
  private readonly processRunner: IProcessRunner;
  private readonly fs: IFileSystem;
  private readonly env: IEnvironmentProvider;

  constructor(
    processRunner: IProcessRunner,
    fs: IFileSystem,
    env: IEnvironmentProvider,
  ) {
    this.processRunner = processRunner;
    this.fs = fs;
    this.env = env;
  }

  supports(tool: ToolDefinition): boolean {
    return tool.detectorKind === 'dotnet';
  }

  async detect(tool: ToolDefinition): Promise<DetectionResult> {
    const {candidates, skippedStubs} = await discoverExecutables(
      tool.executables,
      tool.knownInstallLocations,
      this.fs,
      this.env,
    );

    const warnings: string[] = [];
    for (const stub of skippedStubs) {
      warnings.push(`Ignored Microsoft Store execution alias stub at ${stub}.`);
    }

    if (candidates.length === 0) {
      return {
        toolId: tool.id,
        displayName: tool.displayName,
        status: DetectionStatus.Missing,
        versions: [],
        activeVersion: null,
        activePath: null,
        detectionMethod: 'dotnet-cli',
        warnings,
      };
    }

    const discoveredVersions: DetectedVersion[] = [];
    const seenKeys = new Set<string>();
    let activeVersion: string | null = null;
    let activePath: string | null = null;
    let successfulHostProbes = 0;
    let failedHostProbes = 0;

    for (const candidate of candidates) {
      const [sdksResult, runtimesResult, activeVersionResult] = await Promise.all([
        this.processRunner.run({
          executable: candidate.path,
          args: ['--list-sdks'],
          timeoutMs: DOTNET_PROBE_TIMEOUT_MS,
        }),
        this.processRunner.run({
          executable: candidate.path,
          args: ['--list-runtimes'],
          timeoutMs: DOTNET_PROBE_TIMEOUT_MS,
        }),
        candidate.isFirstOnPath
          ? this.processRunner.run({
              executable: candidate.path,
              args: ['--version'],
              timeoutMs: DOTNET_PROBE_TIMEOUT_MS,
            })
          : Promise.resolve(null),
      ]);

      const sdksFailed = sdksResult.timedOut || sdksResult.exitCode !== 0;
      const runtimesFailed = runtimesResult.timedOut || runtimesResult.exitCode !== 0;

      if (sdksFailed && runtimesFailed) {
        failedHostProbes += 1;
        const reason = sdksResult.timedOut
          ? 'timed out'
          : sdksResult.errorMessage || `exit code ${sdksResult.exitCode}`;
        warnings.push(`Failed to probe dotnet host at ${candidate.path} (${reason}).`);
        continue;
      }

      successfulHostProbes += 1;

      let candidateActiveVersion: string | null = null;
      if (candidate.isFirstOnPath) {
        activePath = candidate.path;
        if (
          activeVersionResult &&
          !activeVersionResult.timedOut &&
          activeVersionResult.exitCode === 0
        ) {
          const parsedActive = activeVersionResult.stdout.trim().split(/\r?\n/)[0]?.trim();
          if (parsedActive) {
            candidateActiveVersion = parsedActive;
            activeVersion = parsedActive;
          }
        }
      }

      if (!sdksFailed) {
        for (const rawLine of sdksResult.stdout.split(/\r?\n/)) {
          const line = rawLine.trim();
          if (!line) {
            continue;
          }
          const match = SDK_LINE_REGEX.exec(line);
          if (!match) {
            continue;
          }
          const version = match[1].trim();
          const sdkRoot = match[2].trim();
          const fullSdkPath = joinPath(sdkRoot, version, this.env.platform);
          const dedupeKey = `sdk|${version}|${normalizePathKey(fullSdkPath, this.env.platform)}`;
          if (seenKeys.has(dedupeKey)) {
            continue;
          }
          seenKeys.add(dedupeKey);
          discoveredVersions.push({
            version,
            path: fullSdkPath,
            isActive:
              candidate.isFirstOnPath &&
              candidateActiveVersion !== null &&
              version === candidateActiveVersion,
            kind: 'sdk',
          });
        }
      } else {
        warnings.push(`Could not list .NET SDKs from ${candidate.path}.`);
      }

      if (!runtimesFailed) {
        for (const rawLine of runtimesResult.stdout.split(/\r?\n/)) {
          const line = rawLine.trim();
          if (!line) {
            continue;
          }
          const match = RUNTIME_LINE_REGEX.exec(line);
          if (!match) {
            continue;
          }
          const runtimeName = match[1].trim();
          const version = match[2].trim();
          const runtimeRoot = match[3].trim();
          const fullRuntimePath = joinPath(runtimeRoot, version, this.env.platform);
          const dedupeKey = `runtime|${runtimeName}|${version}|${normalizePathKey(fullRuntimePath, this.env.platform)}`;
          if (seenKeys.has(dedupeKey)) {
            continue;
          }
          seenKeys.add(dedupeKey);
          discoveredVersions.push({
            version,
            path: fullRuntimePath,
            isActive: false,
            kind: 'runtime',
            runtimeName,
          });
        }
      } else {
        warnings.push(`Could not list .NET runtimes from ${candidate.path}.`);
      }
    }

    if (successfulHostProbes === 0 && failedHostProbes > 0) {
      return {
        toolId: tool.id,
        displayName: tool.displayName,
        status: DetectionStatus.Unknown,
        versions: [],
        activeVersion: null,
        activePath: null,
        detectionMethod: 'dotnet-cli',
        warnings,
      };
    }

    if (!activePath && discoveredVersions.length > 0) {
      warnings.push('.NET is installed on disk, but dotnet is not on PATH.');
    }

    const sdkEntries = discoveredVersions.filter((v) => v.kind === 'sdk');
    if (sdkEntries.length === 0 && discoveredVersions.length > 0) {
      warnings.push('No .NET SDKs were found; only .NET runtimes are installed.');
    }
    if (candidates.length > 1) {
      warnings.push(`Multiple dotnet hosts detected (${candidates.length} locations).`);
    }

    return {
      toolId: tool.id,
      displayName: tool.displayName,
      status:
        discoveredVersions.length > 0
          ? DetectionStatus.Installed
          : DetectionStatus.Unknown,
      versions: discoveredVersions,
      activeVersion,
      activePath,
      detectionMethod: 'dotnet-cli',
      warnings,
    };
  }
}
