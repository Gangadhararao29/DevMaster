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
  joinPath,
} from './PathResolver.ts';

const NODE_PROBE_TIMEOUT_MS = 5000;

export class NodeToolDetector implements IToolDetector {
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
    return tool.detectorKind === 'nodejs';
  }

  async detect(tool: ToolDefinition): Promise<DetectionResult> {
    const versionManagerCandidates = await this.discoverVersionManagerBinaries();

    const {candidates, skippedStubs} = await discoverExecutables(
      tool.executables,
      tool.knownInstallLocations,
      this.fs,
      this.env,
      versionManagerCandidates.map((p) => ({
        path: p,
        source: 'version-manager' as const,
      })),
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
        detectionMethod: 'node-binary-probe',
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
    const installPaths = candidates.map((c) => c.path);
    const pathCandidates = candidates.filter((c) => c.source === 'path');
    const pathVersions = new Set<string>();
    let failedProbes = 0;
    let firstPathProbeFailed = false;

    for (const candidate of candidates) {
      const result = await this.processRunner.run({
        executable: candidate.path,
        args: tool.versionArgs,
        timeoutMs: NODE_PROBE_TIMEOUT_MS,
      });

      if (result.timedOut || result.exitCode !== 0) {
        failedProbes += 1;
        if (candidate.isFirstOnPath) {
          firstPathProbeFailed = true;
        }
        const reason = result.timedOut
          ? 'timed out'
          : result.errorMessage || `exited with code ${result.exitCode}`;
        warnings.push(`Failed to probe Node.js at ${candidate.path}: ${reason}.`);
        continue;
      }

      const match = regex.exec(result.stdout.trim());
      const parsedVersion = match?.[1]?.trim();
      if (!parsedVersion) {
        failedProbes += 1;
        if (candidate.isFirstOnPath) {
          firstPathProbeFailed = true;
        }
        warnings.push(`Unrecognized Node.js version output from ${candidate.path}.`);
        continue;
      }

      if (candidate.source === 'path') {
        pathVersions.add(parsedVersion);
      }

      const vm = inferVersionManager(candidate.path);
      const src = inferInstallSource(candidate.path, tool.id, this.env.platform);
      const arch = inferArchitecture(candidate.path);
      const entry: DetectedVersion = {
        version: parsedVersion,
        path: candidate.path,
        isActive: candidate.isFirstOnPath,
        kind: 'cli',
        source: candidate.source,
        ...(vm ? {versionManager: vm} : {}),
        ...(src !== 'unknown' ? {installSource: src} : {}),
        ...(arch ? {architecture: arch} : {}),
      };
      versions.push(entry);
    }

    const shadowedPaths = pathCandidates
      .filter((c) => !c.isFirstOnPath)
      .map((c) => c.path);

    if (versions.length === 0 && failedProbes > 0) {
      return {
        toolId: tool.id,
        displayName: tool.displayName,
        status: DetectionStatus.Unknown,
        versions: [],
        activeVersion: null,
        activePath: null,
        detectionMethod: 'node-binary-probe',
        warnings,
        installPaths,
        versionManager: inferVersionManager(candidates[0].path),
        installSource: inferInstallSource(candidates[0].path, tool.id, this.env.platform),
        architecture: inferArchitecture(candidates[0].path),
        runtimeHealth: 'unknown',
        pathResolution: {
          onPath: pathCandidates.length > 0,
          resolvedPath: pathCandidates[0]?.path ?? null,
          shadowedPaths,
        },
      };
    }

    const activeEntry = versions.find((v) => v.isActive) ?? null;
    if (versions.length > 0 && !activeEntry) {
      warnings.push('Node.js is installed on disk, but not on PATH.');
    }
    if (versions.length > 1) {
      warnings.push(`Multiple Node.js versions detected (${versions.length}).`);
    }

    const hasPathConflict = pathCandidates.length > 1 && pathVersions.size > 1;
    if (hasPathConflict) {
      warnings.push(
        `Conflicting Node.js installations on PATH: ${pathCandidates.map((c) => c.path).join(' shadows ')}.`,
      );
    }

    let status: DetectionStatus = DetectionStatus.Installed;
    let runtimeHealth: 'healthy' | 'degraded' | 'unhealthy' = 'healthy';
    if (firstPathProbeFailed) {
      status = DetectionStatus.Unhealthy;
      runtimeHealth = 'unhealthy';
    } else if (hasPathConflict) {
      status = DetectionStatus.Conflict;
      runtimeHealth = 'degraded';
    } else if (!activeEntry) {
      runtimeHealth = 'degraded';
    }

    const primaryPath = activeEntry?.path ?? versions[0]?.path ?? candidates[0].path;
    const detectedVm =
      versions.map((v) => v.versionManager).find(Boolean) ??
      inferVersionManager(primaryPath);

    return {
      toolId: tool.id,
      displayName: tool.displayName,
      status,
      versions,
      activeVersion: activeEntry?.version ?? null,
      activePath: activeEntry?.path ?? null,
      detectionMethod: 'node-binary-probe',
      warnings,
      installPaths,
      versionManager: detectedVm ?? null,
      installSource: inferInstallSource(primaryPath, tool.id, this.env.platform),
      architecture: inferArchitecture(primaryPath),
      runtimeHealth,
      pathResolution: {
        onPath: Boolean(activeEntry),
        resolvedPath: activeEntry?.path ?? null,
        shadowedPaths,
      },
    };
  }

  private async discoverVersionManagerBinaries(): Promise<string[]> {
    const discovered: string[] = [];
    const platform = this.env.platform;
    const home = this.env.getKnownDirectory('Home') ?? this.env.getKnownDirectory('UserProfile');
    const appData = this.env.getKnownDirectory('AppData');
    const localAppData = this.env.getKnownDirectory('LocalAppData');
    const nvmHome = this.env.getKnownDirectory('NvmHome');

    if (platform === 'win32') {
      const nvmWinRoots = [
        nvmHome,
        appData ? joinPath(appData, 'nvm', platform) : undefined,
      ].filter((v): v is string => Boolean(v));

      for (const root of nvmWinRoots) {
        for (const entry of await this.safeReadDir(root)) {
          discovered.push(joinPath(joinPath(root, entry, platform), 'node.exe', platform));
        }
      }

      if (localAppData) {
        const voltaRoot = joinPath(localAppData, 'Volta\\tools\\image\\node', platform);
        for (const entry of await this.safeReadDir(voltaRoot)) {
          discovered.push(joinPath(joinPath(voltaRoot, entry, platform), 'node.exe', platform));
        }
      }

      if (appData) {
        const fnmRoot = joinPath(appData, 'fnm\\node-versions', platform);
        for (const entry of await this.safeReadDir(fnmRoot)) {
          discovered.push(
            joinPath(joinPath(fnmRoot, `${entry}\\installation`, platform), 'node.exe', platform),
          );
        }
      }
      return discovered;
    }

    const posixRoots: Array<{root: string; suffix: string}> = [];
    if (home) {
      posixRoots.push(
        {root: joinPath(home, '.nvm/versions/node', platform), suffix: 'bin/node'},
        {root: joinPath(home, '.fnm/node-versions', platform), suffix: 'installation/bin/node'},
        {root: joinPath(home, '.volta/tools/image/node', platform), suffix: 'bin/node'},
      );
    }
    posixRoots.push({root: '/usr/local/n/versions/node', suffix: 'bin/node'});

    for (const {root, suffix} of posixRoots) {
      for (const entry of await this.safeReadDir(root)) {
        discovered.push(joinPath(joinPath(root, entry, platform), suffix, platform));
      }
    }

    return discovered;
  }

  private async safeReadDir(dirPath: string): Promise<readonly string[]> {
    if (!(await this.fs.isDirectory(dirPath))) {
      return [];
    }
    return this.fs.readDirectory(dirPath);
  }
}
