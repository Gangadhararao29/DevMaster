import {describe, expect, it} from 'vitest';
import {
  BUILTIN_TOOL_CATALOGUE,
  DetectionStatus,
  NodeToolDetector,
} from '../src/DevDoctor.Core/index.ts';
import {
  FakeEnvironmentProvider,
  FakeFileSystem,
  FakeProcessRunner,
} from './fakes/FakeEnvironment.ts';

const nodeDef = BUILTIN_TOOL_CATALOGUE.find((t) => t.id === 'nodejs')!;

describe('NodeToolDetector', () => {
  it('lists every installed Node.js version with paths across PATH and version managers', async () => {
    const fs = new FakeFileSystem('win32');
    const activeNode = 'C:\\Program Files\\nodejs\\node.exe';
    const nvm20 = 'C:\\Users\\dev\\AppData\\Roaming\\nvm\\v20.18.1\\node.exe';
    const nvm22 = 'C:\\Users\\dev\\AppData\\Roaming\\nvm\\v22.14.0\\node.exe';

    fs.addFile(activeNode);
    fs.addFile(nvm20);
    fs.addFile(nvm22);

    const runner = new FakeProcessRunner('win32');
    runner.register(activeNode, ['--version'], {
      exitCode: 0,
      stdout: 'v22.14.0\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(nvm20, ['--version'], {
      exitCode: 0,
      stdout: 'v20.18.1\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(nvm22, ['--version'], {
      exitCode: 0,
      stdout: 'v22.14.0\n',
      stderr: '',
      timedOut: false,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: ['C:\\Program Files\\nodejs'],
      knownDirs: {
        ProgramFiles: 'C:\\Program Files',
        AppData: 'C:\\Users\\dev\\AppData\\Roaming',
      },
    });

    const detector = new NodeToolDetector(runner, fs, env);
    const result = await detector.detect(nodeDef);

    expect(result.status).toBe(DetectionStatus.Installed);
    expect(result.activeVersion).toBe('22.14.0');
    expect(result.activePath).toBe(activeNode);
    expect(result.versions).toHaveLength(3);
    expect(result.versions.map((v) => ({version: v.version, path: v.path, isActive: v.isActive}))).toEqual([
      {version: '22.14.0', path: activeNode, isActive: true},
      {version: '20.18.1', path: nvm20, isActive: false},
      {version: '22.14.0', path: nvm22, isActive: false},
    ]);
    expect(result.warnings.some((w) => w.includes('Multiple Node.js versions'))).toBe(true);
  });

  it('ignores 0-byte Windows Store alias stubs and reports missing when nothing real exists', async () => {
    const fs = new FakeFileSystem('win32');
    fs.addFile('C:\\Users\\dev\\AppData\\Local\\Microsoft\\WindowsApps\\node.exe', 0);

    const runner = new FakeProcessRunner('win32');
    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: ['C:\\Users\\dev\\AppData\\Local\\Microsoft\\WindowsApps'],
    });

    const detector = new NodeToolDetector(runner, fs, env);
    const result = await detector.detect(nodeDef);

    expect(result.status).toBe(DetectionStatus.Missing);
    expect(result.warnings.some((w) => w.includes('alias stub'))).toBe(true);
    expect(runner.calls).toHaveLength(0);
  });

  it('returns unknown when node binary exists but probe fails', async () => {
    const fs = new FakeFileSystem('linux');
    const nodeBin = '/usr/local/bin/node';
    fs.addFile(nodeBin);

    const runner = new FakeProcessRunner('linux');
    runner.register(nodeBin, ['--version'], {
      exitCode: 139,
      stdout: '',
      stderr: 'Segmentation fault',
      timedOut: false,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'linux',
      pathEntries: ['/usr/local/bin'],
      knownDirs: {Home: '/home/dev'},
    });

    const detector = new NodeToolDetector(runner, fs, env);
    const result = await detector.detect(nodeDef);

    expect(result.status).toBe(DetectionStatus.Unknown);
    expect(result.warnings.some((w) => w.includes('Failed to probe Node.js'))).toBe(true);
  });
});
