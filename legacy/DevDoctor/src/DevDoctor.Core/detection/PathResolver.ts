import type {
  IEnvironmentProvider,
  IFileSystem,
  KnownDirectoryKey,
  RegistryPathSnapshot,
} from '../abstractions/EnvironmentAbstractions.ts';
import {DetectionStatus, type DetectionResult} from '../models/DetectionResult.ts';

export interface DiscoveredExecutable {
  readonly path: string;
  readonly source: 'path' | 'known-location' | 'version-manager';
  readonly isFirstOnPath: boolean;
}

export interface PathDiagnosticFinding {
  readonly severity: 'info' | 'warning' | 'error';
  readonly code:
    | 'off-path'
    | 'multiple-versions'
    | 'registry-drift'
    | 'store-alias-stub'
    | 'missing-tool'
    | 'broken-path-entry'
    | 'path-conflict'
    | 'unhealthy-tool';
  readonly toolId: string;
  readonly message: string;
}

const TOKEN_MAP: ReadonlyArray<readonly [string, KnownDirectoryKey]> = [
  ['{Home}', 'Home'],
  ['{UserProfile}', 'UserProfile'],
  ['{LocalAppData}', 'LocalAppData'],
  ['{AppData}', 'AppData'],
  ['{ProgramFiles}', 'ProgramFiles'],
  ['{ProgramFilesX86}', 'ProgramFilesX86'],
  ['{NvmHome}', 'NvmHome'],
  ['{NvmSymlink}', 'NvmSymlink'],
];

export function normalizePathSeparators(rawPath: string, platform: string): string {
  if (platform === 'win32') {
    return rawPath.replaceAll('/', '\\').replace(/\\+$/, (match) =>
      rawPath.endsWith(':\\') || rawPath.endsWith(':/') ? match.slice(0, 1) : '',
    );
  }
  const collapsed = rawPath.replaceAll('\\', '/').replace(/\/+/g, '/');
  return collapsed.length > 1 && collapsed.endsWith('/') ? collapsed.slice(0, -1) : collapsed;
}

export function normalizePathKey(rawPath: string, platform: string): string {
  const normalized = normalizePathSeparators(rawPath, platform);
  return platform === 'win32' ? normalized.toLowerCase() : normalized;
}

export function joinPath(base: string, segment: string, platform: string): string {
  const sep = platform === 'win32' ? '\\' : '/';
  const cleanBase = normalizePathSeparators(base, platform);
  const cleanSegment = normalizePathSeparators(segment, platform).replace(/^[\\/]+/, '');
  if (!cleanBase) {
    return cleanSegment;
  }
  if (cleanBase.endsWith('\\') || cleanBase.endsWith('/')) {
    return `${cleanBase}${cleanSegment}`;
  }
  return `${cleanBase}${sep}${cleanSegment}`;
}

export function dirnamePath(rawPath: string, platform: string): string {
  const normalized = normalizePathSeparators(rawPath, platform);
  const sep = platform === 'win32' ? '\\' : '/';
  const idx = normalized.lastIndexOf(sep);
  if (idx <= 0) {
    return platform === 'win32' ? normalized : '/';
  }
  return normalized.slice(0, idx);
}

export function expandLocationTemplate(
  template: string,
  env: IEnvironmentProvider,
): string | null {
  let expanded = template;
  for (const [token, key] of TOKEN_MAP) {
    if (expanded.includes(token)) {
      const value = env.getKnownDirectory(key);
      if (!value) {
        return null;
      }
      expanded = expanded.replaceAll(token, value);
    }
  }
  return normalizePathSeparators(expanded, env.platform);
}

export function isWindowsStoreAliasStub(
  filePath: string,
  fileSize: number | null,
  platform: string,
): boolean {
  if (platform !== 'win32') {
    return false;
  }
  const lower = filePath.toLowerCase();
  return lower.includes('\\windowsapps\\') && fileSize === 0;
}

export function inferVersionManager(filePath: string): string | null {
  const normalized = filePath.replaceAll('\\', '/').toLowerCase();
  if (normalized.includes('/.nvm/')) return 'nvm';
  if (normalized.includes('/nvm/')) return 'nvm-windows';
  if (normalized.includes('/fnm/')) return 'fnm';
  if (normalized.includes('/volta/')) return 'volta';
  if (normalized.includes('/usr/local/n/')) return 'n';
  if (normalized.includes('/.pyenv/')) return 'pyenv';
  if (normalized.includes('/mise/')) return 'mise';
  if (normalized.includes('/asdf/')) return 'asdf';
  return null;
}

export function inferInstallSource(
  filePath: string,
  toolId: string,
  platform: string,
): string {
  const vm = inferVersionManager(filePath);
  if (vm) {
    return vm;
  }
  const normalized = filePath.replaceAll('\\', '/').toLowerCase();
  if (toolId === 'angular-cli' || normalized.includes('/appdata/roaming/npm/')) {
    return 'npm-global';
  }
  if (normalized.includes('/winget/packages/') || normalized.includes('/microsoft/winget/')) {
    return 'winget';
  }
  if (normalized.includes('/scoop/')) return 'scoop';
  if (normalized.includes('/chocolatey/')) return 'chocolatey';
  if (normalized.includes('/homebrew/') || normalized.startsWith('/opt/homebrew/')) {
    return 'homebrew';
  }
  if (platform === 'win32' && (normalized.includes('/program files') || normalized.includes('/appdata/local/programs'))) {
    return 'system-installer';
  }
  if (platform !== 'win32' && (normalized.startsWith('/usr/bin/') || normalized.startsWith('/usr/local/bin/'))) {
    return 'system-package';
  }
  return 'unknown';
}

export function inferArchitecture(
  filePath: string,
  probeOutput = '',
): string | null {
  const archMatch = /\b(x86_64|amd64|arm64|aarch64|x64|x86|win-x64|win-arm64|win-x86|linux-x64|linux-arm64)\b/i.exec(
    probeOutput,
  );
  if (archMatch) {
    const token = archMatch[1].toLowerCase();
    if (token === 'x86_64' || token === 'amd64' || token === 'win-x64' || token === 'linux-x64') {
      return 'x64';
    }
    if (token === 'aarch64' || token === 'win-arm64' || token === 'linux-arm64') {
      return 'arm64';
    }
    if (token === 'win-x86') {
      return 'x86';
    }
    return token;
  }

  const normalized = filePath.replaceAll('\\', '/').toLowerCase();
  if (normalized.includes('program files (x86)')) {
    return 'x86';
  }
  if (normalized.includes('/arm64/')) {
    return 'arm64';
  }
  if (normalized.includes('/program files/')) {
    return 'x64';
  }
  return null;
}

export async function discoverExecutables(
  executables: readonly string[],
  knownTemplates: readonly string[],
  fs: IFileSystem,
  env: IEnvironmentProvider,
  extraCandidates: readonly {path: string; source: 'known-location' | 'version-manager'}[] = [],
): Promise<{candidates: DiscoveredExecutable[]; skippedStubs: string[]}> {
  const orderedExecutables =
    env.platform === 'win32'
      ? [
          ...executables.filter((e) => e.toLowerCase().endsWith('.exe')),
          ...executables.filter((e) => e.toLowerCase().endsWith('.cmd')),
          ...executables.filter((e) => e.toLowerCase().endsWith('.bat')),
          ...executables.filter(
            (e) =>
              !e.toLowerCase().endsWith('.exe') &&
              !e.toLowerCase().endsWith('.cmd') &&
              !e.toLowerCase().endsWith('.bat'),
          ),
        ]
      : executables.filter((e) => !/\.(exe|cmd|bat)$/i.test(e));

  const seen = new Set<string>();
  const candidates: DiscoveredExecutable[] = [];
  const skippedStubs: string[] = [];
  let foundFirstOnPath = false;

  const tryAddCandidate = async (
    candidatePath: string,
    source: DiscoveredExecutable['source'],
  ): Promise<void> => {
    const normalized = normalizePathSeparators(candidatePath, env.platform);
    const key = normalizePathKey(normalized, env.platform);
    if (seen.has(key)) {
      return;
    }

    if (!(await fs.isFile(normalized))) {
      return;
    }

    const size = await fs.getFileSize(normalized);
    if (isWindowsStoreAliasStub(normalized, size, env.platform)) {
      seen.add(key);
      skippedStubs.push(normalized);
      return;
    }

    seen.add(key);
    const isFirstOnPath = source === 'path' && !foundFirstOnPath;
    if (isFirstOnPath) {
      foundFirstOnPath = true;
    }
    candidates.push({
      path: normalized,
      source,
      isFirstOnPath,
    });
  };

  for (const dir of env.getPathEntries()) {
    if (!dir.trim()) {
      continue;
    }
    for (const exe of orderedExecutables) {
      await tryAddCandidate(joinPath(dir, exe, env.platform), 'path');
    }
  }

  for (const template of knownTemplates) {
    const expanded = expandLocationTemplate(template, env);
    if (expanded) {
      await tryAddCandidate(expanded, 'known-location');
    }
  }

  for (const extra of extraCandidates) {
    await tryAddCandidate(extra.path, extra.source);
  }

  return {candidates, skippedStubs};
}

export async function findBrokenPathEntries(
  env: IEnvironmentProvider,
  fs: IFileSystem,
): Promise<string[]> {
  const broken: string[] = [];
  const seen = new Set<string>();
  for (const rawEntry of env.getPathEntries()) {
    const trimmed = rawEntry.trim();
    if (!trimmed) continue;
    const normalized = normalizePathSeparators(trimmed, env.platform);
    const key = normalizePathKey(normalized, env.platform);
    if (seen.has(key)) continue;
    seen.add(key);
    if (!(await fs.isDirectory(normalized))) {
      broken.push(normalized);
    }
  }
  return broken;
}

export function analyzePathDiagnostics(
  results: readonly DetectionResult[],
  env: IEnvironmentProvider,
  registrySnapshot?: RegistryPathSnapshot,
): PathDiagnosticFinding[] {
  const findings: PathDiagnosticFinding[] = [];
  const processPathKeys = new Set(
    env.getPathEntries().map((entry) => normalizePathKey(entry, env.platform)),
  );

  const registryEntries = [
    ...(registrySnapshot?.machinePath?.split(env.pathSeparator) ?? []),
    ...(registrySnapshot?.userPath?.split(env.pathSeparator) ?? []),
  ]
    .map((entry) => entry.trim())
    .filter((entry) => entry.length > 0);

  const registryPathKeys = new Set(
    registryEntries.map((entry) => normalizePathKey(entry, env.platform)),
  );

  for (const result of results) {
    for (const warning of result.warnings) {
      if (warning.toLowerCase().includes('alias stub')) {
        findings.push({
          severity: 'warning',
          code: 'store-alias-stub',
          toolId: result.toolId,
          message: warning,
        });
      }
    }

    if (result.status === DetectionStatus.Missing) {
      findings.push({
        severity: 'error',
        code: 'missing-tool',
        toolId: result.toolId,
        message: `${result.displayName} is not installed or could not be found.`,
      });
      continue;
    }

    if (result.status === DetectionStatus.Unhealthy) {
      findings.push({
        severity: 'error',
        code: 'unhealthy-tool',
        toolId: result.toolId,
        message:
          result.warnings[0] ??
          `${result.displayName} installation is unhealthy and requires repair.`,
      });
    }

    if (result.status === DetectionStatus.Conflict) {
      findings.push({
        severity: 'warning',
        code: 'path-conflict',
        toolId: result.toolId,
        message:
          result.warnings.find((w) => w.toLowerCase().includes('conflict') || w.toLowerCase().includes('shadow')) ??
          `Conflicting ${result.displayName} binaries detected on PATH.`,
      });
    }

    if (
      (result.status === DetectionStatus.Installed ||
        result.status === DetectionStatus.Unhealthy ||
        result.status === DetectionStatus.Conflict) &&
      !result.activePath &&
      result.versions.length > 0
    ) {
      const firstFoundDir = result.versions[0]
        ? dirnamePath(result.versions[0].path, env.platform)
        : null;
      const inRegistryNotProcess =
        firstFoundDir !== null &&
        registryPathKeys.has(normalizePathKey(firstFoundDir, env.platform)) &&
        !processPathKeys.has(normalizePathKey(firstFoundDir, env.platform));

      findings.push({
        severity: 'warning',
        code: inRegistryNotProcess ? 'registry-drift' : 'off-path',
        toolId: result.toolId,
        message: inRegistryNotProcess
          ? `${result.displayName} is in Windows Registry PATH, but missing from the current process PATH.`
          : `${result.displayName} is installed off-PATH (${result.versions[0]?.path ?? 'unknown location'}).`,
      });
    }

    const distinctPaths = new Set(
      result.versions.map((v) => normalizePathKey(v.path, env.platform)),
    );
    if (result.versions.length > 1 && distinctPaths.size > 1) {
      findings.push({
        severity: 'info',
        code: 'multiple-versions',
        toolId: result.toolId,
        message: `Multiple ${result.displayName} installations found (${distinctPaths.size} paths).`,
      });
    }
  }

  return findings;
}

export async function analyzeEnvironmentPathDiagnostics(
  results: readonly DetectionResult[],
  env: IEnvironmentProvider,
  fs: IFileSystem,
  registrySnapshot?: RegistryPathSnapshot,
): Promise<PathDiagnosticFinding[]> {
  const findings = analyzePathDiagnostics(results, env, registrySnapshot);
  const brokenEntries = await findBrokenPathEntries(env, fs);
  for (const broken of brokenEntries) {
    findings.push({
      severity: 'warning',
      code: 'broken-path-entry',
      toolId: 'environment',
      message: `Broken PATH entry does not exist on disk: ${broken}`,
    });
  }
  return findings;
}
