import {spawn} from 'node:child_process';
import {
  BUILTIN_TOOL_CATALOGUE,
  ToolScanner,
  discoverExecutables,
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

const VALID_WINGET_ID = /^[A-Za-z0-9._-]+$/;
const INSTALL_TIMEOUT_MS = 10 * 60 * 1000;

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
  ): Promise<{action: PlanAction; verification: DetectionResult}>;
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

  async executeAndVerify(
    action: PlanAction,
    onEvent: (event: ExecutionStreamEvent) => void,
  ): Promise<{action: PlanAction; verification: DetectionResult}> {
    const catalogueEntry = BUILTIN_TOOL_CATALOGUE.find((t) => t.id === action.toolId);
    if (!catalogueEntry) {
      throw new Error(`Tool "${action.toolId}" is not in the built-in catalogue.`);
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

    const execResult =
      action.command.runner === 'npm'
        ? await this.runNpmGlobalInstall(action, onEvent)
        : await this.runWinGetPackageInstall(action, catalogueEntry.wingetPackageId, onEvent);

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

    if (verification.status === 'installed') {
      action.status = 'verified';
      action.logs.push(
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
      action.logs.push(
        `Installer exited cleanly, but ${action.displayName} could not be verified after refreshing PATH.`,
      );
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
  ): Promise<{success: boolean; summary: string}> {
    if (!VALID_WINGET_ID.test(packageId)) {
      const msg = `Invalid WinGet package id: ${packageId}`;
      action.logs.push(msg);
      return {success: false, summary: msg};
    }

    if (this.env.platform !== 'win32') {
      const msg = `WinGet package installation (${packageId}) is supported on Windows hosts only (current platform: ${this.env.platform}).`;
      action.logs.push(msg);
      onEvent({
        type: 'log',
        actionId: action.actionId,
        toolId: action.toolId,
        message: msg,
      });
      return {success: false, summary: msg};
    }

    // Use Microsoft.WinGet.Client PowerShell module or WinGet COM PackageManager (no console table parsing).
    const psScript = [
      "$ErrorActionPreference = 'Stop'",
      `$pkgId = '${packageId}'`,
      "if (Get-Module -ListAvailable -Name 'Microsoft.WinGet.Client') {",
      '  Import-Module Microsoft.WinGet.Client -ErrorAction Stop',
      action.actionKind === 'update'
        ? '  $res = Update-WinGetPackage -Id $pkgId -MatchOption Equals -Mode Interactive'
        : '  $res = Install-WinGetPackage -Id $pkgId -MatchOption Equals -Mode Interactive',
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
    );
  }

  private async runNpmGlobalInstall(
    action: PlanAction,
    onEvent: (event: ExecutionStreamEvent) => void,
  ): Promise<{success: boolean; summary: string}> {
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
      action.logs.push(msg);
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
      );
    }

    return this.streamChildProcess(npmPath, safeArgs, action, onEvent);
  }

  private streamChildProcess(
    executable: string,
    args: readonly string[],
    action: PlanAction,
    onEvent: (event: ExecutionStreamEvent) => void,
  ): Promise<{success: boolean; summary: string}> {
    return new Promise((resolve) => {
      let settled = false;
      const child = spawn(executable, [...args], {
        shell: false,
        windowsHide: false,
        stdio: ['ignore', 'pipe', 'pipe'],
      });

      const timer = setTimeout(() => {
        if (settled) return;
        settled = true;
        child.kill('SIGKILL');
        const msg = `Installer timed out after ${Math.round(INSTALL_TIMEOUT_MS / 1000)}s.`;
        action.logs.push(msg);
        resolve({success: false, summary: msg});
      }, INSTALL_TIMEOUT_MS);

      const handleChunk = (chunk: string) => {
        for (const line of chunk.split(/\r?\n/)) {
          const trimmed = line.trimEnd();
          if (!trimmed) continue;
          action.logs.push(trimmed);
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
        clearTimeout(timer);
        const msg = `Failed to launch installer: ${error.message}`;
        action.logs.push(msg);
        resolve({success: false, summary: msg});
      });

      child.on('close', (code) => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        if (code === 0) {
          resolve({success: true, summary: 'Installer exited with code 0.'});
        } else {
          const msg = `Installer exited with code ${code ?? 'unknown'}.`;
          action.logs.push(msg);
          resolve({success: false, summary: msg});
        }
      });
    });
  }
}
