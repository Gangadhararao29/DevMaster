import path from 'node:path';
import {
  ProjectAnalyzer,
  ToolScanner,
  type ProjectAnalysisReport,
} from '../DevDoctor.Core/index.ts';
import {
  NodeEnvironmentProvider,
  NodeFileSystem,
  ProcessRunner,
} from '../DevDoctor.Infrastructure/index.ts';

export function formatCheckReport(report: ProjectAnalysisReport): string {
  const lines: string[] = [
    `Dev Doctor — Project Check: ${report.projectName}`,
    `Folder: ${report.projectPath}`,
    `Manifests: ${report.detectedFiles.length > 0 ? report.detectedFiles.join(', ') : 'none found'}`,
    '',
  ];

  if (report.checks.length === 0) {
    lines.push('No version requirements found in global.json, .csproj, package.json, or .nvmrc.');
  } else {
    lines.push('Tool         | Source             | Required           | Installed    | Status    | Details');
    lines.push('-------------+--------------------+--------------------+--------------+-----------+--------------------------------');
    for (const row of report.checks) {
      const tool = pad(row.requirement.displayName, 12);
      const source = pad(row.requirement.sourceFile, 18);
      const req = pad(row.requirement.requiredExpression, 18);
      const inst = pad(row.installedVersion ?? '-', 12);
      const status = pad(row.status.toUpperCase(), 9);
      lines.push(`${tool} | ${source} | ${req} | ${inst} | ${status} | ${row.summary}`);
    }
  }

  if (report.warnings.length > 0) {
    lines.push('');
    lines.push('Warnings:');
    for (const w of report.warnings) {
      lines.push(`  ! ${w}`);
    }
  }

  lines.push('');
  lines.push(`Project Ready: ${report.ready ? 'YES' : 'NO'}`);
  return lines.join('\n');
}

function pad(value: string, width: number): string {
  if (value.length >= width) {
    return `${value.slice(0, width - 1)}…`;
  }
  return value.padEnd(width, ' ');
}

export async function runCheck(
  folderArg: string,
  jsonOutput: boolean,
): Promise<number> {
  const resolvedFolder = path.resolve(folderArg);
  const fs = new NodeFileSystem();
  const scanner = new ToolScanner(
    new ProcessRunner(),
    fs,
    new NodeEnvironmentProvider(),
  );

  const detections = await scanner.scanAll();
  const analyzer = new ProjectAnalyzer(fs, process.platform);
  const report = await analyzer.analyze(resolvedFolder, detections);

  if (jsonOutput) {
    process.stdout.write(`${JSON.stringify(report, null, 2)}\n`);
  } else {
    process.stdout.write(`${formatCheckReport(report)}\n`);
  }

  return report.ready ? 0 : 2;
}
