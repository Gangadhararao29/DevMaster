import {describe, expect, it} from 'vitest';
import {
  BUILTIN_TOOL_CATALOGUE,
  DetectionStatus,
  DotNetToolDetector,
} from '../src/DevDoctor.Core/index.ts';
import {
  FakeEnvironmentProvider,
  FakeFileSystem,
  FakeProcessRunner,
} from './fakes/FakeEnvironment.ts';

const dotnetDef = BUILTIN_TOOL_CATALOGUE.find((t) => t.id === 'dotnet')!;

describe('DotNetToolDetector', () => {
  it('lists every installed SDK and runtime with paths and marks the active SDK', async () => {
    const fs = new FakeFileSystem('win32');
    const dotnetExe = 'C:\\Program Files\\dotnet\\dotnet.exe';
    fs.addFile(dotnetExe);

    const runner = new FakeProcessRunner('win32');
    runner.register(dotnetExe, ['--list-sdks'], {
      exitCode: 0,
      stdout: [
        '8.0.404 [C:\\Program Files\\dotnet\\sdk]',
        '10.0.100 [C:\\Program Files\\dotnet\\sdk]',
      ].join('\n'),
      stderr: '',
      timedOut: false,
    });
    runner.register(dotnetExe, ['--list-runtimes'], {
      exitCode: 0,
      stdout: [
        'Microsoft.AspNetCore.App 10.0.0 [C:\\Program Files\\dotnet\\shared\\Microsoft.AspNetCore.App]',
        'Microsoft.NETCore.App 10.0.0 [C:\\Program Files\\dotnet\\shared\\Microsoft.NETCore.App]',
      ].join('\n'),
      stderr: '',
      timedOut: false,
    });
    runner.register(dotnetExe, ['--version'], {
      exitCode: 0,
      stdout: '10.0.100\n',
      stderr: '',
      timedOut: false,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: ['C:\\Program Files\\dotnet'],
      knownDirs: {ProgramFiles: 'C:\\Program Files'},
    });

    const detector = new DotNetToolDetector(runner, fs, env);
    const result = await detector.detect(dotnetDef);

    expect(result.status).toBe(DetectionStatus.Installed);
    expect(result.activeVersion).toBe('10.0.100');
    expect(result.activePath).toBe(dotnetExe);

    const sdks = result.versions.filter((v) => v.kind === 'sdk');
    expect(sdks).toEqual([
      {
        version: '8.0.404',
        path: 'C:\\Program Files\\dotnet\\sdk\\8.0.404',
        isActive: false,
        kind: 'sdk',
      },
      {
        version: '10.0.100',
        path: 'C:\\Program Files\\dotnet\\sdk\\10.0.100',
        isActive: true,
        kind: 'sdk',
      },
    ]);

    const runtimes = result.versions.filter((v) => v.kind === 'runtime');
    expect(runtimes).toHaveLength(2);
    expect(runtimes[0]?.path).toBe(
      'C:\\Program Files\\dotnet\\shared\\Microsoft.AspNetCore.App\\10.0.0',
    );
  });

  it('returns missing when no dotnet binary exists on PATH or known locations', async () => {
    const fs = new FakeFileSystem('win32');
    const runner = new FakeProcessRunner('win32');
    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: ['C:\\Windows\\System32'],
      knownDirs: {ProgramFiles: 'C:\\Program Files'},
    });

    const detector = new DotNetToolDetector(runner, fs, env);
    const result = await detector.detect(dotnetDef);

    expect(result.status).toBe(DetectionStatus.Missing);
    expect(result.versions).toEqual([]);
    expect(runner.calls).toHaveLength(0);
  });

  it('returns unknown (never missing) when dotnet exists but probes time out', async () => {
    const fs = new FakeFileSystem('win32');
    const dotnetExe = 'C:\\Program Files\\dotnet\\dotnet.exe';
    fs.addFile(dotnetExe);

    const runner = new FakeProcessRunner('win32');
    runner.register(dotnetExe, ['--list-sdks'], {
      exitCode: null,
      stdout: '',
      stderr: '',
      timedOut: true,
    });
    runner.register(dotnetExe, ['--list-runtimes'], {
      exitCode: null,
      stdout: '',
      stderr: '',
      timedOut: true,
    });
    runner.register(dotnetExe, ['--version'], {
      exitCode: null,
      stdout: '',
      stderr: '',
      timedOut: true,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: ['C:\\Program Files\\dotnet'],
      knownDirs: {ProgramFiles: 'C:\\Program Files'},
    });

    const detector = new DotNetToolDetector(runner, fs, env);
    const result = await detector.detect(dotnetDef);

    expect(result.status).toBe(DetectionStatus.Unknown);
    expect(result.warnings.some((w) => w.includes('timed out'))).toBe(true);
  });

  it('detects off-PATH dotnet in known install locations with a warning', async () => {
    const fs = new FakeFileSystem('linux');
    const dotnetBin = '/usr/share/dotnet/dotnet';
    fs.addFile(dotnetBin);

    const runner = new FakeProcessRunner('linux');
    runner.register(dotnetBin, ['--list-sdks'], {
      exitCode: 0,
      stdout: '10.0.100 [/usr/share/dotnet/sdk]\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(dotnetBin, ['--list-runtimes'], {
      exitCode: 0,
      stdout: 'Microsoft.NETCore.App 10.0.0 [/usr/share/dotnet/shared/Microsoft.NETCore.App]\n',
      stderr: '',
      timedOut: false,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'linux',
      pathEntries: ['/usr/local/bin'],
      knownDirs: {Home: '/home/dev'},
    });

    const detector = new DotNetToolDetector(runner, fs, env);
    const result = await detector.detect(dotnetDef);

    expect(result.status).toBe(DetectionStatus.Installed);
    expect(result.activePath).toBeNull();
    expect(result.versions[0]?.path).toBe('/usr/share/dotnet/sdk/10.0.100');
    expect(result.warnings.some((w) => w.includes('not on PATH'))).toBe(true);
  });
});
