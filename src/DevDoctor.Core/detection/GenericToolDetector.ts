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
import {
  discoverExecutables,
  inferArchitecture,
  inferInstallSource,
  inferVersionManager,
} from './PathResolver.ts';

const DEFAULT_PROBE_TIMEOUT_MS = 5000;

export class GenericToolDetector implements IToolDetector {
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
    return tool.detectorKind === 'generic';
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
        detectionMethod: 'executable-probe',
        warnings,
        installPaths: [],
        versionManager: null,
        installSource: null,
        architecture: null,
        runtimeHealth: 'unknown',
        pathResolution: {
          onPath: false,
          resolvedPath: null,
          shadowedPaths: [],
        },
      };
    }

    const regex = new RegExp(tool.parsePattern, 'm');
    const versions: DetectedVersion[] = [];
    const installPaths: string[] = [];
    const pathCandidates = candidates.filter((c) => c.source === 'path');
    const pathVersions = new Set<string>();
    let failedProbes = 0;
    let crashedProbes = 0;
    let ignoredStoreStubProbes = 0;
    let firstValidCandidateSeen = false;
    let firstRealPathProbeFailed = false;

    for (const candidate of candidates) {
      const result = await this.processRunner.run({
        executable: candidate.path,
        args: tool.versionArgs,
        timeoutMs: DEFAULT_PROBE_TIMEOUT_MS,
      });

      const combinedOutput = `${result.stdout}\n${result.stderr}`.trim();

      if (
        tool.storeAliasErrorPattern &&
        combinedOutput.toLowerCase().includes(tool.storeAliasErrorPattern.toLowerCase())
      ) {
        ignoredStoreStubProbes += 1;
        warnings.push(`Ignored Microsoft Store execution alias stub at ${candidate.path}.`);
        continue;
      }

      installPaths.push(candidate.path);

      if (result.timedOut || result.exitCode !== 0) {
        failedProbes += 1;
        if (!result.timedOut && result.exitCode !== 0) {
          crashedProbes += 1;
        }
        if (candidate.source === 'path' && !firstValidCandidateSeen) {
          firstRealPathProbeFailed = true;
        }
        const reason = result.timedOut
          ? 'timed out'
          : result.errorMessage || `exited with code ${result.exitCode}`;
        warnings.push(`Probe failed for ${candidate.path}: ${reason}.`);
        continue;
      }

      const match = regex.exec(combinedOutput);
      const parsedVersion = match?.[1]?.trim();

      if (!parsedVersion) {
        failedProbes += 1;
        if (candidate.source === 'path' && !firstValidCandidateSeen) {
          firstRealPathProbeFailed = true;
        }
        warnings.push(`Could not parse version output from ${candidate.path}.`);
        continue;
      }

      const isActive =
        candidate.source === 'path' &&
        (candidate.isFirstOnPath || (!firstValidCandidateSeen && ignoredStoreStubProbes > 0));
      if (isActive) {
        firstValidCandidateSeen = true;
      }

      if (candidate.source === 'path') {
        pathVersions.add(parsedVersion);
      }

      const vm = inferVersionManager(candidate.path);
      const src = inferInstallSource(candidate.path, tool.id, this.env.platform);
      const arch = inferArchitecture(candidate.path, combinedOutput);

      versions.push({
        version: parsedVersion,
        path: candidate.path,
        isActive,
        kind: 'cli',
        source: candidate.source,
        ...(vm ? {versionManager: vm} : {}),
        ...(src !== 'unknown' ? {installSource: src} : {}),
        ...(arch ? {architecture: arch} : {}),
      });
    }

    const shadowedPaths = pathCandidates
      .filter((c) => !c.isFirstOnPath)
      .map((c) => c.path);

    if (versions.length === 0 && failedProbes === 0 && ignoredStoreStubProbes > 0) {
      return {
        toolId: tool.id,
        displayName: tool.displayName,
        status: DetectionStatus.Missing,
        versions: [],
        activeVersion: null,
        activePath: null,
        detectionMethod: 'executable-probe',
        warnings,
        installPaths: [],
        versionManager: null,
        installSource: null,
        architecture: null,
        runtimeHealth: 'unknown',
        pathResolution: {
          onPath: false,
          resolvedPath: null,
          shadowedPaths: [],
        },
      };
    }

    if (versions.length === 0 && failedProbes > 0) {
      const isUnhealthy = crashedProbes > 0 && crashedProbes === failedProbes;
      return {
        toolId: tool.id,
        displayName: tool.displayName,
        status: isUnhealthy ? DetectionStatus.Unhealthy : DetectionStatus.Unknown,
        versions: [],
        activeVersion: null,
        activePath: null,
        detectionMethod: 'executable-probe',
        warnings,
        installPaths,
        versionManager: inferVersionManager(candidates[0].path),
        installSource: inferInstallSource(candidates[0].path, tool.id, this.env.platform),
        architecture: inferArchitecture(candidates[0].path),
        runtimeHealth: isUnhealthy ? 'unhealthy' : 'unknown',
        pathResolution: {
          onPath: pathCandidates.length > 0,
          resolvedPath: pathCandidates[0]?.path ?? null,
          shadowedPaths,
        },
      };
    }

    const activeEntry = versions.find((v) => v.isActive) ?? null;
    if (versions.length > 0 && !activeEntry) {
      warnings.push(`${tool.displayName} was found on disk, but not on PATH.`);
    }
    if (versions.length > 1) {
      warnings.push(
        `Multiple ${tool.displayName} installations detected (${versions.length}).`,
      );
    }

    const hasPathConflict = pathCandidates.length > 1 && pathVersions.size > 1;
    if (hasPathConflict) {
      warnings.push(
        `Conflicting ${tool.displayName} binaries on PATH: ${pathCandidates.map((c) => c.path).join(' shadows ')}.`,
      );
    }

    let status: DetectionStatus = DetectionStatus.Installed;
    let runtimeHealth: 'healthy' | 'degraded' | 'unhealthy' = 'healthy';
    if (firstRealPathProbeFailed) {
      status = DetectionStatus.Unhealthy;
      runtimeHealth = 'unhealthy';
    } else if (hasPathConflict) {
      status = DetectionStatus.Conflict;
      runtimeHealth = 'degraded';
    } else if (!activeEntry) {
      runtimeHealth = 'degraded';
    }

    const primaryPath = activeEntry?.path ?? versions[0]?.path ?? candidates[0].path;
    return {
      toolId: tool.id,
      displayName: tool.displayName,
      status,
      versions,
      activeVersion: activeEntry?.version ?? null,
      activePath: activeEntry?.path ?? null,
      detectionMethod: 'executable-probe',
      warnings,
      installPaths,
      versionManager: inferVersionManager(primaryPath),
      installSource: inferInstallSource(primaryPath, tool.id, this.env.platform),
      architecture: activeEntry?.architecture ?? versions[0]?.architecture ?? inferArchitecture(primaryPath),
      runtimeHealth,
      pathResolution: {
        onPath: Boolean(activeEntry),
        resolvedPath: activeEntry?.path ?? null,
        shadowedPaths,
      },
    };
  }
}
