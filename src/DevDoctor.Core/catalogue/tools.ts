import type {DetectorKind, InstallStrategy, ToolDefinition} from '../models/ToolDefinition.ts';

export const BUILTIN_TOOL_CATALOGUE: readonly ToolDefinition[] = [
  {
    id: 'dotnet',
    displayName: '.NET SDK',
    executables: ['dotnet.exe', 'dotnet'],
    versionArgs: ['--version'],
    parsePattern: '^(\\d+\\.\\d+\\.\\d+(?:[-+][A-Za-z0-9.]+)?)$',
    knownInstallLocations: [
      '{ProgramFiles}/dotnet/dotnet.exe',
      '{ProgramFilesX86}/dotnet/dotnet.exe',
      '{LocalAppData}/Microsoft/dotnet/dotnet.exe',
      '{Home}/.dotnet/dotnet',
      '/usr/share/dotnet/dotnet',
      '/usr/local/share/dotnet/dotnet',
      '/usr/bin/dotnet',
    ],
    wingetPackageId: 'Microsoft.DotNet.SDK.10',
    detectorKind: 'dotnet',
    installStrategy: 'winget',
  },
  {
    id: 'nodejs',
    displayName: 'Node.js',
    executables: ['node.exe', 'node'],
    versionArgs: ['--version'],
    parsePattern: '^v?(\\d+\\.\\d+\\.\\d+)$',
    knownInstallLocations: [
      '{ProgramFiles}/nodejs/node.exe',
      '{ProgramFilesX86}/nodejs/node.exe',
      '{LocalAppData}/Programs/nodejs/node.exe',
      '{NvmSymlink}/node.exe',
      '/usr/local/bin/node',
      '/usr/bin/node',
      '{Home}/.local/bin/node',
    ],
    wingetPackageId: 'OpenJS.NodeJS.LTS',
    detectorKind: 'nodejs',
    installStrategy: 'winget',
  },
  {
    id: 'npm',
    displayName: 'npm',
    executables: ['npm.cmd', 'npm'],
    versionArgs: ['--version'],
    parsePattern: '^v?(\\d+\\.\\d+\\.\\d+)$',
    knownInstallLocations: [
      '{ProgramFiles}/nodejs/npm.cmd',
      '{ProgramFilesX86}/nodejs/npm.cmd',
      '{AppData}/npm/npm.cmd',
      '{NvmSymlink}/npm.cmd',
      '/usr/local/bin/npm',
      '/usr/bin/npm',
    ],
    wingetPackageId: 'OpenJS.NodeJS.LTS',
    detectorKind: 'generic',
    installStrategy: 'winget',
  },
  {
    id: 'git',
    displayName: 'Git',
    executables: ['git.exe', 'git'],
    versionArgs: ['--version'],
    parsePattern: 'git version (\\d+\\.\\d+\\.\\d+(?:\\.windows\\.\\d+)?)',
    knownInstallLocations: [
      '{ProgramFiles}/Git/cmd/git.exe',
      '{ProgramFiles}/Git/bin/git.exe',
      '{ProgramFilesX86}/Git/cmd/git.exe',
      '{LocalAppData}/Programs/Git/cmd/git.exe',
      '/usr/bin/git',
      '/usr/local/bin/git',
    ],
    wingetPackageId: 'Git.Git',
    detectorKind: 'generic',
    installStrategy: 'winget',
  },
  {
    id: 'vscode',
    displayName: 'VS Code',
    executables: ['code.cmd', 'Code.exe', 'code'],
    versionArgs: ['--version'],
    parsePattern: '^(\\d+\\.\\d+\\.\\d+)$',
    knownInstallLocations: [
      '{LocalAppData}/Programs/Microsoft VS Code/bin/code.cmd',
      '{ProgramFiles}/Microsoft VS Code/bin/code.cmd',
      '/usr/bin/code',
      '/usr/local/bin/code',
    ],
    wingetPackageId: 'Microsoft.VisualStudioCode',
    detectorKind: 'generic',
    installStrategy: 'winget',
  },
  {
    id: 'python',
    displayName: 'Python',
    executables: ['python.exe', 'python3', 'python'],
    versionArgs: ['--version'],
    parsePattern: 'Python\\s+(\\d+\\.\\d+\\.\\d+)',
    knownInstallLocations: [
      '{LocalAppData}/Programs/Python/Python313/python.exe',
      '{LocalAppData}/Programs/Python/Python312/python.exe',
      '{LocalAppData}/Programs/Python/Python311/python.exe',
      '{ProgramFiles}/Python312/python.exe',
      '{ProgramFiles}/Python311/python.exe',
      '/usr/bin/python3',
      '/usr/local/bin/python3',
      '/usr/bin/python',
    ],
    wingetPackageId: 'Python.Python.3.12',
    detectorKind: 'generic',
    installStrategy: 'winget',
    storeAliasErrorPattern: 'run without arguments to install from the Microsoft Store',
  },
  {
    id: 'docker',
    displayName: 'Docker',
    executables: ['docker.exe', 'docker'],
    versionArgs: ['--version'],
    parsePattern: 'Docker version (\\d+\\.\\d+\\.\\d+)',
    knownInstallLocations: [
      '{ProgramFiles}/Docker/Docker/resources/bin/docker.exe',
      '/usr/bin/docker',
      '/usr/local/bin/docker',
    ],
    wingetPackageId: 'Docker.DockerDesktop',
    detectorKind: 'generic',
    installStrategy: 'winget',
  },
  {
    id: 'angular-cli',
    displayName: 'Angular CLI',
    executables: ['ng.cmd', 'ng'],
    versionArgs: ['version'],
    parsePattern: 'Angular CLI:\\s*(\\d+\\.\\d+\\.\\d+)',
    knownInstallLocations: [
      '{AppData}/npm/ng.cmd',
      '{NvmSymlink}/ng.cmd',
      '/usr/local/bin/ng',
      '/usr/bin/ng',
    ],
    wingetPackageId: 'OpenJS.NodeJS.LTS',
    detectorKind: 'generic',
    installStrategy: 'npm-global',
    installArgs: ['install', '-g', '@angular/cli'],
  },
];

const VALID_DETECTOR_KINDS: ReadonlySet<string> = new Set<DetectorKind>([
  'generic',
  'dotnet',
  'nodejs',
]);

const VALID_INSTALL_STRATEGIES: ReadonlySet<string> = new Set<InstallStrategy>([
  'winget',
  'npm-global',
]);

export function parseToolCatalogue(input: unknown): ToolDefinition[] {
  if (!Array.isArray(input)) {
    throw new Error('Tool catalogue must be an array.');
  }

  const seenIds = new Set<string>();
  const parsed: ToolDefinition[] = [];

  for (let i = 0; i < input.length; i += 1) {
    const item = input[i];
    if (typeof item !== 'object' || item === null) {
      throw new Error(`Tool catalogue entry at index ${i} must be an object.`);
    }

    const record = item as Record<string, unknown>;
    const id = requireNonEmptyString(record.id, `entry[${i}].id`);
    if (seenIds.has(id)) {
      throw new Error(`Duplicate tool id "${id}" in catalogue.`);
    }
    seenIds.add(id);

    const displayName = requireNonEmptyString(record.displayName, `${id}.displayName`);
    const executables = requireStringArray(record.executables, `${id}.executables`, false);
    const versionArgs = requireStringArray(record.versionArgs, `${id}.versionArgs`, true);
    const parsePattern = requireNonEmptyString(record.parsePattern, `${id}.parsePattern`);
    try {
      void new RegExp(parsePattern, 'm');
    } catch {
      throw new Error(`Invalid parsePattern regex for "${id}".`);
    }

    const knownInstallLocations = requireStringArray(
      record.knownInstallLocations,
      `${id}.knownInstallLocations`,
      true,
    );
    const wingetPackageId = requireNonEmptyString(
      record.wingetPackageId,
      `${id}.wingetPackageId`,
    );

    const detectorKind = record.detectorKind;
    if (typeof detectorKind !== 'string' || !VALID_DETECTOR_KINDS.has(detectorKind)) {
      throw new Error(`Invalid detectorKind for "${id}".`);
    }

    let installStrategy: InstallStrategy | undefined;
    if (record.installStrategy !== undefined) {
      if (
        typeof record.installStrategy !== 'string' ||
        !VALID_INSTALL_STRATEGIES.has(record.installStrategy)
      ) {
        throw new Error(`Invalid installStrategy for "${id}".`);
      }
      installStrategy = record.installStrategy as InstallStrategy;
    }

    let installArgs: readonly string[] | undefined;
    if (record.installArgs !== undefined) {
      installArgs = requireStringArray(record.installArgs, `${id}.installArgs`, false);
    }

    let storeAliasErrorPattern: string | undefined;
    if (record.storeAliasErrorPattern !== undefined) {
      storeAliasErrorPattern = requireNonEmptyString(
        record.storeAliasErrorPattern,
        `${id}.storeAliasErrorPattern`,
      );
    }

    parsed.push({
      id,
      displayName,
      executables,
      versionArgs,
      parsePattern,
      knownInstallLocations,
      wingetPackageId,
      detectorKind: detectorKind as DetectorKind,
      installStrategy,
      installArgs,
      storeAliasErrorPattern,
    });
  }

  return parsed;
}

function requireNonEmptyString(value: unknown, field: string): string {
  if (typeof value !== 'string' || value.trim().length === 0) {
    throw new Error(`Catalogue field "${field}" must be a non-empty string.`);
  }
  return value.trim();
}

function requireStringArray(
  value: unknown,
  field: string,
  allowEmpty: boolean,
): readonly string[] {
  if (!Array.isArray(value)) {
    throw new Error(`Catalogue field "${field}" must be an array of strings.`);
  }
  if (!allowEmpty && value.length === 0) {
    throw new Error(`Catalogue field "${field}" must not be empty.`);
  }
  const result: string[] = [];
  for (const item of value) {
    if (typeof item !== 'string' || item.trim().length === 0) {
      throw new Error(`Catalogue field "${field}" contains an invalid string entry.`);
    }
    result.push(item);
  }
  return result;
}
