import crypto from 'node:crypto';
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
  RefreshedEnvironmentProvider,
  SqliteStore,
  WindowsRegistryReader,
} from '../DevDoctor.Infrastructure/index.ts';
import {getDefaultDbPath} from '../DevDoctor.App/localServer.ts';

export function formatCheckReport(report: ProjectAnalysisReport): string {
  const lines: string[] = [
    `Dev Doctor — Project Check: ${report.projectName}`,
    `Folder: ${report.projectPath}`,
    `Technologies: ${report.technologies.length > 0 ? report.technologies.join(', ') : 'none detected'}`,
    `Manifests: ${report.detectedFiles.length > 0 ? report.detectedFiles.join(', ') : 'none found'}`,
    '',
  ];

  if (report.checks.length === 0) {
    lines.push('No version or tool requirements found across supported manifests.');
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
      if (row.suggestedResolution && row.status !== 'satisfied') {
        lines.push(`  Resolution: ${row.suggestedResolution}`);
      }
    }
  }

  if (rowWarnings(report).length > 0) {
    lines.push('');
    lines.push('Warnings:');
    for (const w of rowWarnings(report)) {
      lines.push(`  ! ${w}`);
    }
  }

  lines.push('');
  lines.push(`Project Ready: ${report.ready ? 'YES' : 'NO'}`);
  return lines.join('\n');
}

function rowWarnings(report: ProjectAnalysisReport): readonly string[] {
  return report.warnings;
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
  options: {dbPath?: string} = {},
): Promise<number> {
  const resolvedFolder = path.resolve(folderArg);
  const fs = new NodeFileSystem();
  if (!(await fs.isDirectory(resolvedFolder))) {
    process.stderr.write(`Project folder not found: ${resolvedFolder}\n`);
    return 1;
  }

  const processRunner = new ProcessRunner();
  const baseEnv = new NodeEnvironmentProvider();
  const registry = new WindowsRegistryReader(processRunner);
  const registrySnapshot = await registry.readPathValues();
  const env =
    baseEnv.platform === 'win32'
      ? new RefreshedEnvironmentProvider(baseEnv, registrySnapshot)
      : baseEnv;

  const scanner = new ToolScanner(processRunner, fs, env);
  const detections = await scanner.scanAll();
  const analyzer = new ProjectAnalyzer(fs, env.platform);
  const report = await analyzer.analyze(resolvedFolder, detections);

  const store = new SqliteStore(options.dbPath ?? getDefaultDbPath());
  try {
    const satisfiedCount = report.checks.filter((c) => c.status === 'satisfied').length;
    store.insertHistory({
      id: crypto.randomUUID(),
      scannedAt: report.analyzedAt,
      kind: 'project-check',
      projectPath: report.projectPath,
      projectName: report.projectName,
      ready: report.ready,
      summary: `${report.projectName}: ${satisfiedCount}/${report.checks.length} requirements satisfied`,
      payloadJson: JSON.stringify(report),
    });
  } finally {
    store.close();
  }

  if (jsonOutput) {
    process.stdout.write(`${JSON.stringify(report, null, 2)}\n`);
  } else {
    process.stdout.write(`${formatCheckReport(report)}\n`);
  }

  return report.ready ? 0 : 2;
}
