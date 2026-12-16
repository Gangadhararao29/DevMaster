import {describe, expect, it, vi} from 'vitest';
import {
  DetectionStatus,
  ToolScanner,
  type DetectionResult,
  type ProjectAnalysisReport,
} from '../src/DevDoctor.Core/index.ts';
import {
  exportJsonDiagnosticReport,
  exportMarkdownDiagnosticReport,
} from '../src/DevDoctor.Infrastructure/index.ts';
import {formatCheckReport} from '../src/DevDoctor.Cli/checkCommand.ts';
import {formatCliHelp, runCli} from '../src/DevDoctor.Cli/cliRunner.ts';
import {formatProfileList} from '../src/DevDoctor.Cli/profileCommand.ts';
import {formatScanReport} from '../src/DevDoctor.Cli/scanCommand.ts';
import {BUILTIN_DEVELOPMENT_PROFILES} from '../src/DevDoctor.Core/index.ts';

describe('Phase 6 & 7 — CLI formatting, exit codes, and report exports', () => {
  it('formats CLI help, profile list, and rich check reports', () => {
    const help = formatCliHelp();
    expect(help).toContain('devdoctor scan [--json] [--offline]');
    expect(help).toContain('devdoctor profile check');
    expect(help).toContain('devdoctor report export');

    const profileText = formatProfileList(BUILTIN_DEVELOPMENT_PROFILES);
    expect(profileText).toContain('dotnet-developer');
    expect(profileText).toContain('Full Stack Developer');

    const sampleProjectReport: ProjectAnalysisReport = {
      projectPath: 'C:\\Repos\\Demo',
      projectName: 'Demo',
      analyzedAt: '2026-01-01T00:00:00.000Z',
      detectedFiles: ['package.json', 'Dockerfile'],
      technologies: ['Node.js', 'Docker'],
      requirements: [],
      checks: [
        {
          requirement: {
            id: 'node',
            toolId: 'nodejs',
            displayName: 'Node.js',
            sourceFile: 'package.json',
            requiredExpression: '>=20.0.0',
            requiredKind: 'semver-range',
          },
          toolStatus: DetectionStatus.Missing,
          installedVersion: null,
          matchingPath: null,
          status: 'missing',
          summary: 'Node.js is missing',
          explanation: 'package.json requires >=20.0.0',
          suggestedResolution: 'Install OpenJS.NodeJS.LTS',
        },
      ],
      ready: false,
      warnings: ['Check PATH after installation'],
    };

    const checkText = formatCheckReport(sampleProjectReport);
    expect(checkText).toContain('Technologies: Node.js, Docker');
    expect(checkText).toContain('Resolution: Install OpenJS.NodeJS.LTS');
    expect(checkText).toContain('Project Ready: NO');
  });

  it('returns meaningful exit codes for --help, missing folders, and invalid commands', async () => {
    const outChunks: string[] = [];
    const errChunks: string[] = [];
    const outSpy = vi.spyOn(process.stdout, 'write').mockImplementation((chunk) => {
      outChunks.push(String(chunk));
      return true;
    });
    const errSpy = vi.spyOn(process.stderr, 'write').mockImplementation((chunk) => {
      errChunks.push(String(chunk));
      return true;
    });

    try {
      const helpCode = await runCli(['node', 'devdoctor', '--help']);
      expect(helpCode).toBe(0);
      expect(outChunks.join('')).toContain('Dev Doctor CLI');

      const missingFolderCode = await runCli(['node', 'devdoctor', 'check', '/nonexistent-devdoctor-dir-xyz']);
      expect(missingFolderCode).toBe(1);
      expect(errChunks.join('')).toContain('Project folder not found');

      const unknownProfileCode = await runCli(['node', 'devdoctor', 'profile', 'check', 'no-such-profile']);
      expect(unknownProfileCode).toBe(1);

      const badFormatCode = await runCli(['node', 'devdoctor', 'report', 'export', '--format', 'xml']);
      expect(badFormatCode).toBe(1);
    } finally {
      outSpy.mockRestore();
      errSpy.mockRestore();
    }
  });

  it('exports structured JSON and Markdown diagnostic reports', () => {
    const detections: DetectionResult[] = [
      {
        toolId: 'git',
        displayName: 'Git',
        status: DetectionStatus.Installed,
        versions: [{version: '2.47.1', path: '/usr/bin/git', isActive: true, kind: 'cli'}],
        activeVersion: '2.47.1',
        activePath: '/usr/bin/git',
        installSource: 'system-package',
        architecture: 'x64',
        detectionMethod: 'cli',
        warnings: [],
      },
    ];

    const jsonReport = exportJsonDiagnosticReport({
      detections,
      pathFindings: [],
      health: {
        checkedAt: '2026-01-01T00:00:00.000Z',
        overallStatus: 'healthy',
        summary: 'All clear',
        checks: [],
      },
    });
    expect(jsonReport.schemaVersion).toBe('1.0');
    expect(jsonReport.detections[0]?.toolId).toBe('git');

    const mdReport = exportMarkdownDiagnosticReport({
      detections,
      pathFindings: [],
      health: jsonReport.health,
    });
    expect(mdReport).toContain('# Dev Doctor Environment Report');
    expect(mdReport).toContain('| Git | installed | 2.47.1 | unknown | system-package | /usr/bin/git |');

    const scanFormatted = formatScanReport(detections, [], undefined, jsonReport.health ?? undefined);
    expect(scanFormatted).toContain('Metadata: Source: system-package | Arch: x64');
    expect(scanFormatted).toContain('Operational Health [HEALTHY]:');
    expect(ToolScanner).toBeDefined();
  });
});
