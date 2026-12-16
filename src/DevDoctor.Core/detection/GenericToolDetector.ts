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
import {discoverExecutables} from './PathResolver.ts';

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
      };
    }

    const regex = new RegExp(tool.parsePattern, 'm');
    const versions: DetectedVersion[] = [];
    let failedProbes = 0;
    let ignoredStoreStubProbes = 0;
    let firstValidCandidateSeen = false;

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

      if (result.timedOut || result.exitCode !== 0) {
        failedProbes += 1;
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
        warnings.push(`Could not parse version output from ${candidate.path}.`);
        continue;
      }

      const isActive =
        candidate.source === 'path' &&
        (candidate.isFirstOnPath || (!firstValidCandidateSeen && ignoredStoreStubProbes > 0));
      if (isActive) {
        firstValidCandidateSeen = true;
      }

      versions.push({
        version: parsedVersion,
        path: candidate.path,
        isActive,
        kind: 'cli',
      });
    }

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
      };
    }

    if (versions.length === 0 && failedProbes > 0) {
      return {
        toolId: tool.id,
        displayName: tool.displayName,
        status: DetectionStatus.Unknown,
        versions: [],
        activeVersion: null,
        activePath: null,
        detectionMethod: 'executable-probe',
        warnings,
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

    return {
      toolId: tool.id,
      displayName: tool.displayName,
      status: DetectionStatus.Installed,
      versions,
      activeVersion: activeEntry?.version ?? null,
      activePath: activeEntry?.path ?? null,
      detectionMethod: 'executable-probe',
      warnings,
    };
  }
}
