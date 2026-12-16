import {describe, expect, it} from 'vitest';
import {
  BUILTIN_TOOL_CATALOGUE,
  DetectionStatus,
  GenericToolDetector,
  parseToolCatalogue,
  type ToolDefinition,
} from '../src/DevDoctor.Core/index.ts';
import {
  FakeEnvironmentProvider,
  FakeFileSystem,
  FakeProcessRunner,
} from './fakes/FakeEnvironment.ts';

describe('Tool catalogue', () => {
  it('includes all 8 Release 1 built-in definitions', () => {
    const validated = parseToolCatalogue(BUILTIN_TOOL_CATALOGUE);
    expect(validated.map((t) => t.id)).toEqual([
      'dotnet',
      'nodejs',
      'npm',
      'git',
      'vscode',
      'python',
      'docker',
      'angular-cli',
    ]);
    expect(validated[0].wingetPackageId).toBe('Microsoft.DotNet.SDK.10');
    expect(validated[1].wingetPackageId).toBe('OpenJS.NodeJS.LTS');
  });

  it('rejects duplicate ids and invalid regex patterns', () => {
    expect(() =>
      parseToolCatalogue([
        {
          id: 'git',
          displayName: 'Git',
          executables: ['git'],
          versionArgs: ['--version'],
          parsePattern: '([unclosed',
          knownInstallLocations: [],
          wingetPackageId: 'Git.Git',
          detectorKind: 'generic',
        },
      ]),
    ).toThrow(/Invalid parsePattern/);

    expect(() =>
      parseToolCatalogue([
        {
          id: 'git',
          displayName: 'Git',
          executables: ['git'],
          versionArgs: ['--version'],
          parsePattern: '(\\d+)',
          knownInstallLocations: [],
          wingetPackageId: 'Git.Git',
          detectorKind: 'generic',
        },
        {
          id: 'git',
          displayName: 'Git 2',
          executables: ['git'],
          versionArgs: ['--version'],
          parsePattern: '(\\d+)',
          knownInstallLocations: [],
          wingetPackageId: 'Git.Git',
          detectorKind: 'generic',
        },
      ]),
    ).toThrow(/Duplicate tool id/);
  });

  it('drives GenericToolDetector from catalogue definition using argument lists', async () => {
    const gitDef: ToolDefinition = {
      id: 'git',
      displayName: 'Git',
      executables: ['git.exe'],
      versionArgs: ['--version'],
      parsePattern: 'git version (\\d+\\.\\d+\\.\\d+)',
      knownInstallLocations: ['{ProgramFiles}/Git/cmd/git.exe'],
      wingetPackageId: 'Git.Git',
      detectorKind: 'generic',
    };

    const fs = new FakeFileSystem('win32');
    fs.addFile('C:\\Program Files\\Git\\cmd\\git.exe');

    const runner = new FakeProcessRunner('win32');
    runner.register('C:\\Program Files\\Git\\cmd\\git.exe', ['--version'], {
      exitCode: 0,
      stdout: 'git version 2.47.1.windows.1\n',
      stderr: '',
      timedOut: false,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: ['C:\\Program Files\\Git\\cmd'],
      knownDirs: {ProgramFiles: 'C:\\Program Files'},
    });

    const detector = new GenericToolDetector(runner, fs, env);
    const result = await detector.detect(gitDef);

    expect(result.status).toBe(DetectionStatus.Installed);
    expect(result.activeVersion).toBe('2.47.1');
    expect(result.activePath).toBe('C:\\Program Files\\Git\\cmd\\git.exe');
    expect(runner.calls[0]?.args).toEqual(['--version']);
  });
});
