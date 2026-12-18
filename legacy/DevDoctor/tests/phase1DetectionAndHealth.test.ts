import fsNode from 'node:fs';
import path from 'node:path';
import {describe, expect, it} from 'vitest';
import {
  DetectionStatus,
  EnvironmentHealthService,
  ToolScanner,
  analyzeEnvironmentPathDiagnostics,
} from '../src/DevDoctor.Core/index.ts';
import {
  FakeEnvironmentProvider,
  FakeFileSystem,
  FakeProcessRunner,
} from './fakes/FakeEnvironment.ts';

function collectTsFiles(dir: string): string[] {
  const out: string[] = [];
  for (const entry of fsNode.readdirSync(dir, {withFileTypes: true})) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      out.push(...collectTsFiles(full));
    } else if (entry.isFile() && entry.name.endsWith('.ts')) {
      out.push(full);
    }
  }
  return out;
}

describe('Phase 1 — Detection accuracy, conflicts, health, cache, and Core purity', () => {
  it('keeps DevDoctor.Core completely free of Node OS imports', () => {
    const coreDir = path.resolve(import.meta.dirname, '../src/DevDoctor.Core');
    const files = collectTsFiles(coreDir);
    expect(files.length).toBeGreaterThan(5);

    for (const file of files) {
      const content = fsNode.readFileSync(file, 'utf8');
      expect(content).not.toMatch(/from\s+['"]node:/);
    }
  });

  it('reports Conflict when two distinct tool versions shadow each other on PATH', async () => {
    const fs = new FakeFileSystem('win32');
    const firstGit = 'C:\\Tools\\GitOld\\cmd\\git.exe';
    const secondGit = 'C:\\Program Files\\Git\\cmd\\git.exe';
    fs.addFile(firstGit);
    fs.addFile(secondGit);

    const runner = new FakeProcessRunner('win32');
    runner.register(firstGit, ['--version'], {
      exitCode: 0,
      stdout: 'git version 2.39.0.windows.1\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(secondGit, ['--version'], {
      exitCode: 0,
      stdout: 'git version 2.47.1.windows.1\n',
      stderr: '',
      timedOut: false,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: ['C:\\Tools\\GitOld\\cmd', 'C:\\Program Files\\Git\\cmd'],
    });

    const scanner = new ToolScanner(runner, fs, env);
    const git = await scanner.scanTool('git');
    expect(git.status).toBe(DetectionStatus.Conflict);
    expect(git.activeVersion).toBe('2.39.0.windows.1');
    expect(git.pathResolution?.shadowedPaths).toContain(secondGit);
    expect(git.warnings.some((w) => w.toLowerCase().includes('conflict'))).toBe(true);
  });

  it('reports Unhealthy when an active binary probe fails cleanly, and Unknown on timeout', async () => {
    const fs = new FakeFileSystem('win32');
    const brokenPython = 'C:\\Python312\\python.exe';
    const timedOutDocker = 'C:\\Program Files\\Docker\\Docker\\resources\\bin\\docker.exe';
    fs.addFile(brokenPython);
    fs.addFile(timedOutDocker);

    const runner = new FakeProcessRunner('win32');
    runner.register(brokenPython, ['--version'], {
      exitCode: 1,
      stdout: '',
      stderr: 'Fatal Python error: init_fs_encoding failed',
      timedOut: false,
    });
    runner.register(timedOutDocker, ['--version'], {
      exitCode: null,
      stdout: '',
      stderr: '',
      timedOut: true,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: ['C:\\Python312', 'C:\\Program Files\\Docker\\Docker\\resources\\bin'],
    });

    const scanner = new ToolScanner(runner, fs, env);
    const python = await scanner.scanTool('python');
    const docker = await scanner.scanTool('docker');

    expect(python.status).toBe(DetectionStatus.Unhealthy);
    expect(python.runtimeHealth).toBe('unhealthy');
    expect(docker.status).toBe(DetectionStatus.Unknown);
  });

  it('skips 0-byte WindowsApps stubs, detects broken PATH entries, and caches scans until invalidated', async () => {
    const fs = new FakeFileSystem('win32');
    const stubPython = 'C:\\Users\\Dev\\AppData\\Local\\Microsoft\\WindowsApps\\python.exe';
    const gitExe = 'C:\\Program Files\\Git\\cmd\\git.exe';
    fs.addFile(stubPython, 0);
    fs.addFile(gitExe);

    const runner = new FakeProcessRunner('win32');
    runner.register(gitExe, ['--version'], {
      exitCode: 0,
      stdout: 'git version 2.47.1\n',
      stderr: '',
      timedOut: false,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: [
        'C:\\Users\\Dev\\AppData\\Local\\Microsoft\\WindowsApps',
        'C:\\Program Files\\Git\\cmd',
        'C:\\NonExistent\\ToolBin',
      ],
    });

    const scanner = new ToolScanner(runner, fs, env, {cacheTtlMs: 60_000});
    const firstGit = await scanner.scanTool('git');
    expect(firstGit.status).toBe(DetectionStatus.Installed);
    const callsAfterFirst = runner.calls.length;

    const cachedGit = await scanner.scanTool('git');
    expect(cachedGit.activeVersion).toBe('2.47.1');
    expect(runner.calls.length).toBe(callsAfterFirst);

    scanner.invalidate('git');
    await scanner.scanTool('git');
    expect(runner.calls.length).toBeGreaterThan(callsAfterFirst);

    const python = await scanner.scanTool('python');
    expect(python.status).toBe(DetectionStatus.Missing);

    const findings = await analyzeEnvironmentPathDiagnostics([firstGit, python], env, fs);
    expect(findings.some((f) => f.code === 'store-alias-stub')).toBe(true);
    expect(findings.some((f) => f.code === 'broken-path-entry' && f.message.includes('C:\\NonExistent\\ToolBin'))).toBe(true);
  });

  it('evaluates EnvironmentHealthService including Docker daemon reachability', async () => {
    const fs = new FakeFileSystem('linux');
    const dockerBin = '/usr/bin/docker';
    fs.addFile(dockerBin);
    fs.addDirectory('/usr/bin');

    const runner = new FakeProcessRunner('linux');
    runner.register(dockerBin, ['--version'], {
      exitCode: 0,
      stdout: 'Docker version 27.4.0, build bde2b89\n',
      stderr: '',
      timedOut: false,
    });
    runner.register(dockerBin, ['info', '--format', '{{.ServerVersion}}'], {
      exitCode: 1,
      stdout: '',
      stderr: 'Cannot connect to the Docker daemon',
      timedOut: false,
    });

    const env = new FakeEnvironmentProvider({
      platform: 'linux',
      pathEntries: ['/usr/bin'],
    });

    const scanner = new ToolScanner(runner, fs, env);
    const docker = await scanner.scanTool('docker');
    const findings = await analyzeEnvironmentPathDiagnostics([docker], env, fs);
    const healthService = new EnvironmentHealthService(runner, fs, env);
    const report = await healthService.evaluate([docker], findings);

    expect(report.overallStatus).toBe('degraded');
    const dockerCheck = report.checks.find((c) => c.id === 'health-docker-service');
    expect(dockerCheck?.status).toBe('degraded');
    expect(dockerCheck?.summary).toContain('daemon is not running');
  });
});
