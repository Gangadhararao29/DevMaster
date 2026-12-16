import {spawn} from 'node:child_process';
import {
  BUILTIN_TOOL_CATALOGUE,
  ToolScanner,
  discoverExecutables,
  satisfiesRange,
  type DetectionResult,
  type IEnvironmentProvider,
  type IFileSystem,
  type IProcessRunner,
  type IRegistryReader,
  type KnownDirectoryKey,
  type PlanAction,
  type RegistryPathSnapshot,
} from '../../DevDoctor.Core/index.ts';

export interface ExecutionStreamEvent {
  readonly type: 'progress' | 'log' | 'verifying' | 'complete';
  readonly actionId: string;
  readonly toolId: string;
  readonly message: string;
  readonly status?: PlanAction['status'];
  readonly verification?: DetectionResult;
}

export interface PackageAvailabilityResult {
  readonly packageId: string;
  readonly available: boolean;
  readonly source: 'winget' | 'npm' | 'unsupported-platform';
  readonly latestVersion?: string | null;
  readonly message: string;
}

const VALID_WINGET_ID = /^[A-Za-z0-9._-]+$/;
const VALID_EXACT_VERSION = /^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.]+)?$/;
const INSTALL_TIMEOUT_MS = 10 * 60 * 1000;
const MAX_LOG_LINES = 500;

function appendBoundedLog(logs: string[], line: string): void {
  if (logs.length >= MAX_LOG_LINES) {
    logs.shift();
  }
  logs.push(line);
}

export class RefreshedEnvironmentProvider implements IEnvironmentProvider {
  readonly platform: string;
  readonly pathSeparator: string;
  private readonly baseEnv: IEnvironmentProvider;
  private readonly mergedPathEntries: readonly string[];

  constructor(baseEnv: IEnvironmentProvider, registrySnapshot: RegistryPathSnapshot) {
    this.baseEnv = baseEnv;
    this.platform = baseEnv.platform;
    this.pathSeparator = baseEnv.pathSeparator;

    const rawEntries = [
      ...(registrySnapshot.machinePath?.split(baseEnv.pathSeparator) ?? []),
      ...(registrySnapshot.userPath?.split(baseEnv.pathSeparator) ?? []),
      ...baseEnv.getPathEntries(),
    ];

    const seen = new Set<string>();
    const deduped: string[] = [];
    for (const raw of rawEntries) {
      const trimmed = raw.trim();
      if (!trimmed) continue;
      const key = this.platform === 'win32' ? trimmed.toLowerCase() : trimmed;
      if (!seen.has(key)) {
        seen.add(key);
        deduped.push(trimmed);
      }
    }
    this.mergedPathEntries = deduped;
  }

  getPathEntries(): readonly string[] {
    return this.mergedPathEntries;
  }

  getKnownDirectory(key: KnownDirectoryKey): string | undefined {
    return this.baseEnv.getKnownDirectory(key);
  }
}

export interface IActionExecutor {
  executeAndVerify(
    action: PlanAction,
    onEvent: (event: ExecutionStreamEvent) => void,
    options?: {signal?: AbortSignal},
  ): Promise<{action: PlanAction; verification: DetectionResult}>;
  checkPackageAvailability?(
    toolId: string,
    targetVersion?: string,
  ): Promise<PackageAvailabilityResult>;
}

export class WinGetActionExecutor implements IActionExecutor {
  private readonly processRunner: IProcessRunner;
  private readonly fs: IFileSystem;
  private readonly env: IEnvironmentProvider;
  private readonly registry: IRegistryReader;

  constructor(
    processRunner: IProcessRunner,
    fs: IFileSystem,
    env: IEnvironmentProvider,
    registry: IRegistryReader,
  ) {
    this.processRunner = processRunner;
    this.fs = fs;
    this.env = env;
    this.registry = registry;
  }

  async checkPackageAvailability(
    toolId: string,
    targetVersion?: string,
  ): Promise<PackageAvailabilityResult> {
    const catalogueEntry = BUILTIN_TOOL_CATALOGUE.find((t) => t.id === toolId);
    if (!catalogueEntry) {
      return {
        packageId: toolId,
        available: false,
        source: 'unsupported-platform',
        message: `Tool "${toolId}" is not in the built-in catalogue.`,
      };
    }

    if (catalogueEntry.installStrategy === 'npm-global') {
      const npmDef = BUILTIN_TOOL_CATALOGUE.find((t) => t.id === 'npm');
      if (!npmDef) {
        return {
          packageId: '@angular/cli',
          available: false,
          source: 'npm',
          message: 'npm tool definition missing.',
        };
      }
      const {candidates} = await discoverExecutables(
        npmDef.executables,
        npmDef.knownInstallLocations,
        this.fs,
        this.env,
      );
      if (!candidates[0]) {
        return {
          packageId: '@angular/cli',
          available: false,
          source: 'npm',
          message: 'npm executable not found on this machine.',
        };
      }
      const probe = await this.processRunner.run({
        executable: candidates[0].path,
        args: ['view', '@angular/cli', 'version'],
        timeoutMs: 5000,
      });
      return {
        packageId: '@angular/cli',
        available: probe.exitCode === 0 && !probe.timedOut,
        source: 'npm',
        latestVersion: probe.exitCode === 0 ? probe.stdout.trim() : null,
        message:
          probe.exitCode === 0
            ? `@angular/cli ${probe.stdout.trim()} is available from npm.`
            : 'Could not query npm registry for @angular/cli.',
      };
    }

    if (this.env.platform !== 'win32') {
      return {
        packageId: catalogueEntry.wingetPackageId,
        available: false,
        source: 'unsupported-platform',
        message: `WinGet availability checks require Windows (current platform: ${this.env.platform}).`,
      };
    }

    const args = [
      'show',
      '--id',
      catalogueEntry.wingetPackageId,
      '--exact',
      '--accept-source-agreements',
      ...(targetVersion && VALID_EXACT_VERSION.test(targetVersion)
        ? ['--version', targetVersion]
        : []),
    ];
    const probe = await this.processRunner.run({
      executable: 'winget',
      args,
      timeoutMs: 8000,
    });
    const verMatch = /Version:\s*([^\r\n]+)/i.exec(probe.stdout);
    return {
      packageId: catalogueEntry.wingetPackageId,
      available: probe.exitCode === 0 && !probe.timedOut,
      source: 'winget',
      latestVersion: verMatch?.[1]?.trim() ?? null,
      message:
        probe.exitCode === 0
          ? `${catalogueEntry.wingetPackageId} is available in WinGet.`
          : probe.stderr.trim() || `Package ${catalogueEntry.wingetPackageId} check failed.`,
    };
  }

  async executeAndVerify(
    action: PlanAction,
    onEvent: (event: ExecutionStreamEvent) => void,
    options: {signal?: AbortSignal} = {},
  ): Promise<{action: PlanAction; verification: DetectionResult}> {
    const catalogueEntry = BUILTIN_TOOL_CATALOGUE.find((t) => t.id === action.toolId);
    if (!catalogueEntry) {
      throw new Error(`Tool "${action.toolId}" is not in the built-in catalogue.`);
    }

    if (action.command.runner === 'diagnostic') {
      throw new Error(
        `Action "${action.actionId}" requires manual investigation and cannot auto-install.`,
      );
    }

    action.status = 'running';
    action.logs = [];
    onEvent({
      type: 'progress',
      actionId: action.actionId,
      toolId: action.toolId,
      message: `Starting ${action.actionKind} for ${action.displayName} (${action.wingetPackageId})`,
      status: 'running',
    });

    if (options.signal?.aborted) {
      action.status = 'cancelled';
      appendBoundedLog(action.logs, 'Execution cancelled before launch.');
      const fallbackScanner = new ToolScanner(this.processRunner, this.fs, this.env);
      const verification = await fallbackScanner.scanTool(action.toolId);
      onEvent({
        type: 'complete',
        actionId: action.actionId,
        toolId: action.toolId,
        message: 'Installation cancelled by user.',
        status: 'cancelled',
        verification,
      });
      return {action, verification};
    }

    const execResult =
      action.command.runner === 'npm'
        ? await this.runNpmGlobalInstall(action, onEvent, options.signal)
        : await this.runWinGetPackageInstall(
            action,
            catalogueEntry.wingetPackageId,
            onEvent,
            options.signal,
          );

    if (execResult.cancelled) {
      action.status = 'cancelled';
      const fallbackScanner = new ToolScanner(this.processRunner, this.fs, this.env);
      const verification = await fallbackScanner.scanTool(action.toolId);
      onEvent({
        type: 'complete',
        actionId: action.actionId,
        toolId: action.toolId,
        message: execResult.summary,
        status: 'cancelled',
        verification,
      });
      return {action, verification};
    }

    if (!execResult.success) {
      action.status = 'failed';
      const fallbackScanner = new ToolScanner(this.processRunner, this.fs, this.env);
      const verification = await fallbackScanner.scanTool(action.toolId);
      onEvent({
        type: 'complete',
        actionId: action.actionId,
        toolId: action.toolId,
        message: execResult.summary,
        status: 'failed',
        verification,
      });
      return {action, verification};
    }

    onEvent({
      type: 'verifying',
      actionId: action.actionId,
      toolId: action.toolId,
      message: 'Re-reading registry PATH and verifying installation...',
      status: 'running',
    });

    const registrySnapshot = await this.registry.readPathValues();
    const refreshedEnv = new RefreshedEnvironmentProvider(this.env, registrySnapshot);
    const scanner = new ToolScanner(this.processRunner, this.fs, refreshedEnv);
    const verification = await scanner.scanTool(action.toolId);

    const exactTarget = VALID_EXACT_VERSION.test(action.targetVersion)
      ? action.targetVersion
      : null;
    const versionMatches =
      !exactTarget ||
      verification.versions.some((v) => satisfiesRange(v.version, `>=${exactTarget}`));

    if (verification.status === 'installed' && versionMatches) {
      action.status = 'verified';
      appendBoundedLog(
        action.logs,
        `Verified ${action.displayName}: ${verification.activeVersion ?? verification.versions[0]?.version ?? 'installed'}`,
      );
      onEvent({
        type: 'complete',
        actionId: action.actionId,
        toolId: action.toolId,
        message: `Verified ${action.displayName} installation.`,
        status: 'verified',
        verification,
      });
    } else {
      action.status = 'failed';
      const detail =
        verification.status !== 'installed'
          ? `Installer exited cleanly, but ${action.displayName} could not be verified after refreshing PATH.`
          : `Installed version did not satisfy target ${exactTarget}.`;
      appendBoundedLog(action.logs, detail);
      onEvent({
        type: 'complete',
        actionId: action.actionId,
        toolId: action.toolId,
        message: `Verification failed for ${action.displayName}.`,
        status: 'failed',
        verification,
      });
    }

    return {action, verification};
  }

  private async runWinGetPackageInstall(
    action: PlanAction,
    packageId: string,
    onEvent: (event: ExecutionStreamEvent) => void,
    signal?: AbortSignal,
  ): Promise<{success: boolean; cancelled?: boolean; summary: string}> {
    if (!VALID_WINGET_ID.test(packageId)) {
      const msg = `Invalid WinGet package id: ${packageId}`;
      appendBoundedLog(action.logs, msg);
      return {success: false, summary: msg};
    }

    if (this.env.platform !== 'win32') {
      const msg = `WinGet package installation (${packageId}) is supported on Windows hosts only (current platform: ${this.env.platform}).`;
      appendBoundedLog(action.logs, msg);
      onEvent({
        type: 'log',
        actionId: action.actionId,
        toolId: action.toolId,
        message: msg,
      });
      return {success: false, summary: msg};
    }

    const versionIdx = action.command.args.indexOf('--version');
    const rawTargetVer = versionIdx >= 0 ? action.command.args[versionIdx + 1] : undefined;
    const exactVersion =
      rawTargetVer && VALID_EXACT_VERSION.test(rawTargetVer) ? rawTargetVer : null;

    // Consistent non-interactive PowerShell WinGet invocation using -Mode Silent
    const versionParam = exactVersion ? ` -Version '${exactVersion}'` : '';
    const psScript = [
      "$ErrorActionPreference = 'Stop'",
      `$pkgId = '${packageId}'`,
      "if (Get-Module -ListAvailable -Name 'Microsoft.WinGet.Client') {",
      '  Import-Module Microsoft.WinGet.Client -ErrorAction Stop',
      '  $pkg = Find-WinGetPackage -Id $pkgId -MatchOption Equals | Select-Object -First 1',
      '  if (-not $pkg) { throw "WinGet package $pkgId was not found in configured sources." }',
      action.actionKind === 'update'
        ? `  $res = Update-WinGetPackage -Id $pkgId -MatchOption Equals -Mode Silent${versionParam}`
        : `  $res = Install-WinGetPackage -Id $pkgId -MatchOption Equals -Mode Silent${versionParam}`,
      '  $res | ConvertTo-Json -Compress',
      '  if (-not $res.Succeeded) { exit 1 }',
      '} else {',
      "  throw 'Microsoft.WinGet.Client PowerShell module is not installed. Install it via Install-Module Microsoft.WinGet.Client.'",
      '}',
    ].join('; ');

    return this.streamChildProcess(
      'powershell.exe',
      ['-NoProfile', '-NonInteractive', '-Command', psScript],
      action,
      onEvent,
      signal,
    );
  }

  private async runNpmGlobalInstall(
    action: PlanAction,
    onEvent: (event: ExecutionStreamEvent) => void,
    signal?: AbortSignal,
  ): Promise<{success: boolean; cancelled?: boolean; summary: string}> {
    const npmDef = BUILTIN_TOOL_CATALOGUE.find((t) => t.id === 'npm');
    if (!npmDef) {
      return {success: false, summary: 'npm tool definition missing.'};
    }

    const {candidates} = await discoverExecutables(
      npmDef.executables,
      npmDef.knownInstallLocations,
      this.fs,
      this.env,
    );

    const npmPath = candidates[0]?.path;
    if (!npmPath) {
      const msg = 'Cannot install Angular CLI because npm executable was not found.';
      appendBoundedLog(action.logs, msg);
      onEvent({
        type: 'log',
        actionId: action.actionId,
        toolId: action.toolId,
        message: msg,
      });
      return {success: false, summary: msg};
    }

    const safeArgs = [...action.command.args];
    if (this.env.platform === 'win32' && /\.(cmd|bat)$/i.test(npmPath)) {
      return this.streamChildProcess(
        process.env.ComSpec || 'cmd.exe',
        ['/d', '/c', npmPath, ...safeArgs],
        action,
        onEvent,
        signal,
      );
    }

    return this.streamChildProcess(npmPath, safeArgs, action, onEvent, signal);
  }

  private streamChildProcess(
    executable: string,
    args: readonly string[],
    action: PlanAction,
    onEvent: (event: ExecutionStreamEvent) => void,
    signal?: AbortSignal,
  ): Promise<{success: boolean; cancelled?: boolean; summary: string}> {
    return new Promise((resolve) => {
      let settled = false;
      const child = spawn(executable, [...args], {
        shell: false,
        windowsHide: true,
        stdio: ['ignore', 'pipe', 'pipe'],
      });

      const cleanup = () => {
        clearTimeout(timer);
        if (signal) {
          signal.removeEventListener('abort', onAbort);
        }
      };

      const onAbort = () => {
        if (settled) return;
        settled = true;
        cleanup();
        child.kill('SIGKILL');
        const msg = 'Installer cancelled by user.';
        appendBoundedLog(action.logs, msg);
        resolve({success: false, cancelled: true, summary: msg});
      };

      if (signal) {
        signal.addEventListener('abort', onAbort, {once: true});
      }

      const timer = setTimeout(() => {
        if (settled) return;
        settled = true;
        cleanup();
        child.kill('SIGKILL');
        const msg = `Installer timed out after ${Math.round(INSTALL_TIMEOUT_MS / 1000)}s.`;
        appendBoundedLog(action.logs, msg);
        resolve({success: false, summary: msg});
      }, INSTALL_TIMEOUT_MS);

      const handleChunk = (chunk: string) => {
        for (const line of chunk.split(/\r?\n/)) {
          const trimmed = line.trimEnd();
          if (!trimmed) continue;
          appendBoundedLog(action.logs, trimmed);
          onEvent({
            type: 'log',
            actionId: action.actionId,
            toolId: action.toolId,
            message: trimmed,
          });
        }
      };

      child.stdout?.setEncoding('utf8');
      child.stdout?.on('data', handleChunk);
      child.stderr?.setEncoding('utf8');
      child.stderr?.on('data', handleChunk);

      child.on('error', (error) => {
        if (settled) return;
        settled = true;
        cleanup();
        const msg = `Failed to launch installer: ${error.message}`;
        appendBoundedLog(action.logs, msg);
        resolve({success: false, summary: msg});
      });

      child.on('close', (code) => {
        if (settled) return;
        settled = true;
        cleanup();
        if (code === 0) {
          resolve({success: true, summary: 'Installer exited with code 0.'});
        } else {
          const msg = `Installer exited with code ${code ?? 'unknown'}.`;
          appendBoundedLog(action.logs, msg);
          resolve({success: false, summary: msg});
        }
      });
    });
  }
}
