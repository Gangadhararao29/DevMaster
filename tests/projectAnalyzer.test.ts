import {describe, expect, it} from 'vitest';
import {
  PlanGenerator,
  ProjectAnalyzer,
  ToolScanner,
} from '../src/DevDoctor.Core/index.ts';
import {formatCheckReport} from '../src/DevDoctor.Cli/checkCommand.ts';
import {
  FakeEnvironmentProvider,
  FakeFileSystem,
  FakeProcessRunner,
} from './fakes/FakeEnvironment.ts';

describe('ProjectAnalyzer and PlanGenerator (M3)', () => {
  it('produces an accurate requirement table for a sample .NET + Angular repo', async () => {
    const fs = new FakeFileSystem('win32');

    // Installed machine state: .NET 8.0.404 (not 10), Node 22.14.0, npm 10.9.9, Angular CLI missing.
    const dotnetExe = 'C:\\Program Files\\dotnet\\dotnet.exe';
    const nodeExe = 'C:\\Program Files\\nodejs\\node.exe';
    const npmCmd = 'C:\\Program Files\\nodejs\\npm.cmd';
    fs.addFile(dotnetExe);
    fs.addFile(nodeExe);
    fs.addFile(npmCmd);

    // Sample .NET + Angular repository
    const repo = 'C:\\Repos\\SamplePortal';
    fs.addFile(
      `${repo}\\global.json`,
      JSON.stringify({sdk: {version: '10.0.100', rollForward: 'latestPatch'}}),
    );
    fs.addFile(
      `${repo}\\src\\Api\\Api.csproj`,
      `<Project Sdk="Microsoft.NET.Sdk.Web">
        <PropertyGroup>
          <TargetFramework>net10.0</TargetFramework>
        </PropertyGroup>
      </Project>`,
    );
    fs.addFile(
      `${repo}\\frontend\\package.json`,
      JSON.stringify({
        name: 'sample-portal-ui',
        engines: {node: '>=20.0.0', npm: '>=10.0.0'},
        devDependencies: {'@angular/cli': '^19.1.0'},
      }),
    );
    fs.addFile(`${repo}\\frontend\\.nvmrc`, '22\n');

    const runner = new FakeProcessRunner('win32');
    runner.register(dotnetExe, ['--list-sdks'], {
      exitCode: 0,
      stdout: '8.0.404 [C:\\Program Files\\dotnet\\sdk]\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(dotnetExe, ['--list-runtimes'], {
      exitCode: 0,
      stdout: 'Microsoft.NETCore.App 8.0.11 [C:\\Program Files\\dotnet\\shared\\Microsoft.NETCore.App]\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(dotnetExe, ['--version'], {
      exitCode: 0,
      stdout: '8.0.404\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(nodeExe, ['--version'], {
      exitCode: 0,
      stdout: 'v22.14.0\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(npmCmd, ['--version'], {
      exitCode: 0,
      stdout: '10.9.9\n',
      stderr: '',
      timedOut: false,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: ['C:\\Program Files\\dotnet', 'C:\\Program Files\\nodejs'],
      knownDirs: {ProgramFiles: 'C:\\Program Files'},
    });

    const scanner = new ToolScanner(runner, fs, env);
    const detections = await scanner.scanAll();

    const analyzer = new ProjectAnalyzer(fs, 'win32');
    const report = await analyzer.analyze(repo, detections);

    expect(report.ready).toBe(false);
    expect(report.detectedFiles).toEqual([
      'frontend/.nvmrc',
      'frontend/package.json',
      'global.json',
      'src/Api/Api.csproj',
    ]);

    const bySource = Object.fromEntries(
      report.checks.map((c) => [`${c.requirement.toolId}@${c.requirement.sourceFile}`, c]),
    );

    expect(bySource['dotnet@global.json']?.status).toBe('mismatch');
    expect(bySource['dotnet@src/Api/Api.csproj']?.status).toBe('mismatch');
    expect(bySource['nodejs@frontend/package.json']?.status).toBe('satisfied');
    expect(bySource['nodejs@frontend/.nvmrc']?.status).toBe('satisfied');
    expect(bySource['npm@frontend/package.json']?.status).toBe('satisfied');
    expect(bySource['angular-cli@frontend/package.json']?.status).toBe('missing');

    const formatted = formatCheckReport(report);
    expect(formatted).toContain('Project Ready: NO');
    expect(formatted).toContain('MISMATCH');
    expect(formatted).toContain('MISSING');

    const plan = new PlanGenerator().createPlan(report, 'plan-test-1');
    expect(plan.actions.map((a) => a.toolId)).toEqual(['dotnet', 'angular-cli']);
    expect(plan.actions[0]?.wingetPackageId).toBe('Microsoft.DotNet.SDK.10');
    expect(plan.actions[0]?.command.args).toEqual([
      'upgrade',
      '--id',
      'Microsoft.DotNet.SDK.10',
      '--exact',
      '--accept-source-agreements',
      '--accept-package-agreements',
    ]);
    expect(plan.actions[1]?.command.args).toEqual(['install', '-g', '@angular/cli']);
  });
});
