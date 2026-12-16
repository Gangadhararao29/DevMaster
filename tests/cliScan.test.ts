import {describe, expect, it} from 'vitest';
import {DetectionStatus, ToolScanner} from '../src/DevDoctor.Core/index.ts';
import {formatScanReport} from '../src/DevDoctor.Cli/scanCommand.ts';
import {
  FakeEnvironmentProvider,
  FakeFileSystem,
  FakeProcessRunner,
} from './fakes/FakeEnvironment.ts';

describe('ToolScanner and CLI scan formatting', () => {
  it('scans all built-in tools and formats SDKs and Node versions with paths', async () => {
    const fs = new FakeFileSystem('linux');
    fs.addFile('/usr/share/dotnet/dotnet');
    fs.addFile('/usr/local/bin/node');
    fs.addFile('/home/dev/.nvm/versions/node/v20.18.0/bin/node');

    const runner = new FakeProcessRunner('linux');
    runner.register('/usr/share/dotnet/dotnet', ['--list-sdks'], {
      exitCode: 0,
      stdout: '10.0.100 [/usr/share/dotnet/sdk]\n',
      stderr: '',
      timedOut: false,
    });
    runner.register('/usr/share/dotnet/dotnet', ['--list-runtimes'], {
      exitCode: 0,
      stdout: 'Microsoft.NETCore.App 10.0.0 [/usr/share/dotnet/shared/Microsoft.NETCore.App]\n',
      stderr: '',
      timedOut: false,
    });
    runner.register('/usr/share/dotnet/dotnet', ['--version'], {
      exitCode: 0,
      stdout: '10.0.100\n',
      stderr: '',
      timedOut: false,
    });
    runner.register('/usr/local/bin/node', ['--version'], {
      exitCode: 0,
      stdout: 'v22.24.0\n',
      stderr: '',
      timedOut: false,
    });
    runner.register('/home/dev/.nvm/versions/node/v20.18.0/bin/node', ['--version'], {
      exitCode: 0,
      stdout: 'v20.18.0\n',
      stderr: '',
      timedOut: false,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'linux',
      pathEntries: ['/usr/local/bin', '/usr/share/dotnet'],
      knownDirs: {Home: '/home/dev'},
    });

    const scanner = new ToolScanner(runner, fs, env);
    const results = await scanner.scanAll();
    expect(results).toHaveLength(8);
    expect(results.find((r) => r.toolId === 'dotnet')?.status).toBe(DetectionStatus.Installed);
    expect(results.find((r) => r.toolId === 'nodejs')?.status).toBe(DetectionStatus.Installed);

    const report = formatScanReport(results);
    expect(report).toContain('10.0.100 (active) | /usr/share/dotnet/sdk/10.0.100');
    expect(report).toContain('22.24.0 (active) | /usr/local/bin/node');
    expect(report).toContain('20.18.0 | /home/dev/.nvm/versions/node/v20.18.0/bin/node');
  });
});
