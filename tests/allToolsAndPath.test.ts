import {describe, expect, it} from 'vitest';
import {
  analyzePathDiagnostics,
  DetectionStatus,
  ToolScanner,
} from '../src/DevDoctor.Core/index.ts';
import {
  FakeEnvironmentProvider,
  FakeFileSystem,
  FakeProcessRunner,
} from './fakes/FakeEnvironment.ts';

describe('All 8 tools and PATH diagnostics (M2)', () => {
  it('detects npm.cmd, git.exe, code.cmd, docker.exe, ng.cmd, and filters Python Store alias stubs', async () => {
    const fs = new FakeFileSystem('win32');
    const npmCmd = 'C:\\Program Files\\nodejs\\npm.cmd';
    const gitExe = 'C:\\Program Files\\Git\\cmd\\git.exe';
    const codeCmd = 'C:\\Users\\dev\\AppData\\Local\\Programs\\Microsoft VS Code\\bin\\code.cmd';
    const storePythonStub = 'C:\\Users\\dev\\AppData\\Local\\Microsoft\\WindowsApps\\python.exe';
    const realPython = 'C:\\Users\\dev\\AppData\\Local\\Programs\\Python\\Python312\\python.exe';
    const dockerExe = 'C:\\Program Files\\Docker\\Docker\\resources\\bin\\docker.exe';
    const ngCmd = 'C:\\Users\\dev\\AppData\\Roaming\\npm\\ng.cmd';

    fs.addFile(npmCmd);
    fs.addFile(gitExe);
    fs.addFile(codeCmd);
    fs.addFile(storePythonStub, 0);
    fs.addFile(realPython);
    fs.addFile(dockerExe);
    fs.addFile(ngCmd);

    const runner = new FakeProcessRunner('win32');
    runner.register(npmCmd, ['--version'], {
      exitCode: 0,
      stdout: '10.9.9\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(gitExe, ['--version'], {
      exitCode: 0,
      stdout: 'git version 2.47.1.windows.1\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(codeCmd, ['--version'], {
      exitCode: 0,
      stdout: '1.96.2\nfabdb6a30b49f79a7aba0f2ad9df9b399473380f\nx64\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(realPython, ['--version'], {
      exitCode: 0,
      stdout: 'Python 3.12.7\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(dockerExe, ['--version'], {
      exitCode: 0,
      stdout: 'Docker version 27.4.0, build bde2b89\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(ngCmd, ['version'], {
      exitCode: 0,
      stdout: 'Angular CLI: 19.1.4\nNode: 22.14.0\n',
      stderr: '',
      timedOut: false,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: [
        'C:\\Program Files\\nodejs',
        'C:\\Program Files\\Git\\cmd',
        'C:\\Users\\dev\\AppData\\Local\\Programs\\Microsoft VS Code\\bin',
        'C:\\Users\\dev\\AppData\\Local\\Microsoft\\WindowsApps',
        'C:\\Users\\dev\\AppData\\Roaming\\npm',
      ],
      knownDirs: {
        ProgramFiles: 'C:\\Program Files',
        LocalAppData: 'C:\\Users\\dev\\AppData\\Local',
        AppData: 'C:\\Users\\dev\\AppData\\Roaming',
      },
    });

    const scanner = new ToolScanner(runner, fs, env);
    const results = await scanner.scanAll();
    const byId = Object.fromEntries(results.map((r) => [r.toolId, r]));

    expect(byId.npm.status).toBe(DetectionStatus.Installed);
    expect(byId.npm.activeVersion).toBe('10.9.9');
    expect(byId.git.activeVersion).toBe('2.47.1.windows.1');
    expect(byId.vscode.activeVersion).toBe('1.96.2');
    expect(byId.python.status).toBe(DetectionStatus.Installed);
    expect(byId.python.activePath).toBeNull();
    expect(byId.python.versions[0]?.version).toBe('3.12.7');
    expect(byId.docker.activePath).toBeNull();
    expect(byId['angular-cli'].activeVersion).toBe('19.1.4');

    const findings = analyzePathDiagnostics(results, env, {
      machinePath: 'C:\\Program Files\\Docker\\Docker\\resources\\bin',
      userPath: 'C:\\Users\\dev\\AppData\\Local\\Programs\\Python\\Python312',
    });

    expect(findings.some((f) => f.code === 'missing-tool' && f.toolId === 'dotnet')).toBe(true);
    expect(findings.some((f) => f.code === 'store-alias-stub' && f.toolId === 'python')).toBe(true);
    expect(findings.some((f) => f.code === 'registry-drift' && f.toolId === 'docker')).toBe(true);
    expect(findings.some((f) => f.code === 'registry-drift' && f.toolId === 'python')).toBe(true);
  });

  it('treats non-zero Store alias error output on python.exe as missing rather than installed or unknown', async () => {
    const fs = new FakeFileSystem('win32');
    const storeAlias = 'C:\\Users\\dev\\AppData\\Local\\Microsoft\\WindowsApps\\python.exe';
    fs.addFile(storeAlias, 256);

    const runner = new FakeProcessRunner('win32');
    runner.register(storeAlias, ['--version'], {
      exitCode: 9009,
      stdout: '',
      stderr: 'Python was not found; run without arguments to install from the Microsoft Store',
      timedOut: false,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: ['C:\\Users\\dev\\AppData\\Local\\Microsoft\\WindowsApps'],
    });

    const scanner = new ToolScanner(runner, fs, env);
    const pythonResult = await scanner.scanTool('python');

    expect(pythonResult.status).toBe(DetectionStatus.Missing);
    expect(pythonResult.warnings.some((w) => w.includes('alias stub'))).toBe(true);
  });
});
