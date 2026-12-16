import {describe, expect, it} from 'vitest';
import {
  DetectionStatus,
  ProjectAnalyzer,
  satisfiesRange,
  type DetectionResult,
} from '../src/DevDoctor.Core/index.ts';
import {FakeFileSystem} from './fakes/FakeEnvironment.ts';

function buildDetections(overrides: Partial<Record<string, DetectionResult>> = {}): DetectionResult[] {
  const defaults: Record<string, DetectionResult> = {
    dotnet: {
      toolId: 'dotnet',
      displayName: '.NET SDK',
      status: DetectionStatus.Installed,
      versions: [
        {version: '8.0.404', path: 'C:\\Program Files\\dotnet\\sdk\\8.0.404', isActive: true, kind: 'sdk'},
      ],
      activeVersion: '8.0.404',
      activePath: 'C:\\Program Files\\dotnet\\dotnet.exe',
      detectionMethod: 'dotnet-cli',
      warnings: [],
    },
    nodejs: {
      toolId: 'nodejs',
      displayName: 'Node.js',
      status: DetectionStatus.Installed,
      versions: [{version: '22.14.0', path: 'C:\\Program Files\\nodejs\\node.exe', isActive: true, kind: 'cli'}],
      activeVersion: '22.14.0',
      activePath: 'C:\\Program Files\\nodejs\\node.exe',
      detectionMethod: 'node-cli',
      warnings: [],
    },
    python: {
      toolId: 'python',
      displayName: 'Python',
      status: DetectionStatus.Installed,
      versions: [{version: '3.12.7', path: 'C:\\Python312\\python.exe', isActive: true, kind: 'cli'}],
      activeVersion: '3.12.7',
      activePath: 'C:\\Python312\\python.exe',
      detectionMethod: 'cli-probe',
      warnings: [],
    },
    docker: {
      toolId: 'docker',
      displayName: 'Docker',
      status: DetectionStatus.Missing,
      versions: [],
      activeVersion: null,
      activePath: null,
      detectionMethod: 'cli-probe',
      warnings: [],
    },
    'angular-cli': {
      toolId: 'angular-cli',
      displayName: 'Angular CLI',
      status: DetectionStatus.Installed,
      versions: [{version: '19.1.4', path: 'C:\\npm\\ng.cmd', isActive: true, kind: 'cli'}],
      activeVersion: '19.1.4',
      activePath: 'C:\\npm\\ng.cmd',
      detectionMethod: 'cli-probe',
      warnings: [],
    },
  };

  return Object.values({...defaults, ...overrides}).filter(
    (d): d is DetectionResult => Boolean(d),
  );
}

describe('Phase 2 — Multi-ecosystem ProjectAnalyzer & SemverMatcher', () => {
  it('supports Python comma-separated and ~= compatible release ranges', () => {
    expect(satisfiesRange('3.12.7', '>=3.11,<3.14')).toBe(true);
    expect(satisfiesRange('3.14.0', '>=3.11,<3.14')).toBe(false);
    expect(satisfiesRange('3.12.7', '~=3.11')).toBe(true);
    expect(satisfiesRange('4.0.0', '~=3.11')).toBe(false);
    expect(satisfiesRange('3.11.4', '~=3.11.2')).toBe(true);
    expect(satisfiesRange('3.12.0', '~=3.11.2')).toBe(false);
  });

  it('analyzes .NET Directory.Build.props, legacy TFMs, JS lockfiles, Angular, React, Python, DevOps, and Java', async () => {
    const fs = new FakeFileSystem('win32');
    const root = 'C:\\Repos\\PolyglotApp';

    fs.addFile(`${root}\\App.sln`, 'Microsoft Visual Studio Solution File');
    fs.addFile(
      `${root}\\Directory.Build.props`,
      '<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>',
    );
    fs.addFile(
      `${root}\\Legacy.csproj`,
      '<Project><PropertyGroup><TargetFramework>net48</TargetFramework></PropertyGroup></Project>',
    );
    fs.addFile(
      `${root}\\web\\package.json`,
      JSON.stringify({
        engines: {node: '>=20.0.0'},
        dependencies: {react: '^19.0.0', '@angular/core': '^19.1.0'},
      }),
    );
    fs.addFile(`${root}\\web\\pnpm-lock.yaml`, 'lockfileVersion: 9.0');
    fs.addFile(`${root}\\web\\angular.json`, '{"version":1}');
    fs.addFile(`${root}\\web\\.node-version`, '22.14.0');
    fs.addFile(
      `${root}\\api\\pyproject.toml`,
      '[project]\nname = "api"\nrequires-python = ">=3.11,<3.14"\n',
    );
    fs.addFile(`${root}\\infra\\Dockerfile`, 'FROM node:22-alpine\n');
    fs.addFile(`${root}\\infra\\compose.yaml`, 'services:\n  web:\n    build: .\n');
    fs.addFile(`${root}\\infra\\deployment.yaml`, 'apiVersion: apps/v1\nkind: Deployment\n');
    fs.addFile(`${root}\\infra\\Chart.yaml`, 'apiVersion: v2\nname: polyglot\n');
    fs.addFile(
      `${root}\\jvm\\pom.xml`,
      '<project><properties><java.version>21</java.version></properties></project>',
    );

    const analyzer = new ProjectAnalyzer(fs, 'win32');
    const report = await analyzer.analyze(root, buildDetections());

    expect(report.technologies).toEqual(
      expect.arrayContaining(['.NET', 'Node.js', 'React', 'Angular', 'pnpm', 'Python', 'Docker', 'Kubernetes', 'Helm', 'Java']),
    );
    expect(report.warnings.some((w) => w.includes('Legacy TargetFramework'))).toBe(true);

    const pyCheck = report.checks.find((c) => c.requirement.toolId === 'python');
    expect(pyCheck?.status).toBe('satisfied');

    const dockerCheck = report.checks.find((c) => c.requirement.toolId === 'docker');
    expect(dockerCheck?.status).toBe('missing');
    expect(dockerCheck?.suggestedResolution).toBeTruthy();

    const javaCheck = report.checks.find((c) => c.requirement.toolId === 'java');
    expect(javaCheck?.status).toBe('unknown');
    expect(javaCheck?.requirement.requiredExpression).toBe('>=21');
    expect(report.ready).toBe(false);
  });

  it('skips symlink directories, skips oversized manifests, and handles malformed JSON cleanly', async () => {
    const fs = new FakeFileSystem('linux');
    const root = '/workspace/safe-repo';
    fs.addDirectory(root);
    fs.addFile(`${root}/package.json`, '{ invalid-json');
    fs.addFile(`${root}/global.json`, 600 * 1024); // > 512 KB limit
    fs.addSymlink(`${root}/linked-dir`, true);
    fs.addFile(`${root}/linked-dir/Dockerfile`, 'FROM alpine:3.20\n');

    const analyzer = new ProjectAnalyzer(fs, 'linux');
    const report = await analyzer.analyze(root, buildDetections());

    expect(report.detectedFiles).not.toContain('linked-dir/Dockerfile');
    expect(report.warnings.some((w) => w.includes('Invalid JSON'))).toBe(true);
    expect(report.warnings.some((w) => w.includes('exceeds 512 KB limit'))).toBe(true);
    expect(report.warnings.some((w) => w.includes('Skipped symbolic link'))).toBe(true);
  });
});
