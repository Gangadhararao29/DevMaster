import crypto from 'node:crypto';
import path from 'node:path';
import {
  ProjectAnalyzer,
  ToolScanner,
  type DependencyAnalysisReport,
  type ProjectAnalysisReport,
} from '../DevDoctor.Core/index.ts';
import {
  NodeEnvironmentProvider,
  NodeFileSystem,
  PackageMetadataService,
  ProcessRunner,
  ProjectDependencyAnalyzer,
  RefreshedEnvironmentProvider,
  SecurityAuditService,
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

export function formatDependencyReport(report: DependencyAnalysisReport): string {
  const lines: string[] = [
    `Dev Doctor — Dependency Intelligence: ${report.projectName}`,
    `Folder: ${report.projectPath}`,
    `Package Managers: ${report.packageManagers.length > 0 ? report.packageManagers.join(', ') : 'none detected'}`,
    `Summary: ${report.summary.total} total (${report.summary.direct} direct, ${report.summary.transitive} transitive) | Outdated: ${report.summary.outdated} | Deprecated: ${report.summary.deprecated}`,
    `Security Audit: ${report.auditStatus.toUpperCase()} — ${report.auditSummary}`,
    '',
  ];

  if (report.dependencies.length > 0) {
    lines.push('Package                  | Declared     | Resolved     | Latest       | Compat       | Status');
    lines.push('-------------------------+--------------+--------------+--------------+--------------+-----------');
    for (const dep of report.dependencies.slice(0, 60)) {
      lines.push(
        `${pad(dep.name, 24)} | ${pad(dep.declaredVersion ?? '-', 12)} | ${pad(dep.resolvedVersion ?? '-', 12)} | ${pad(dep.latestStableVersion ?? '-', 12)} | ${pad(dep.latestCompatibleVersion ?? dep.compatibility, 12)} | ${dep.status}`,
      );
    }
    if (report.dependencies.length > 60) {
      lines.push(`... (${report.dependencies.length - 60} more dependencies; use --json for full inventory)`);
    }
  }

  if (report.recommendations.length > 0) {
    lines.push('', 'Recommendations:');
    for (const rec of report.recommendations) {
      lines.push(`  * [${rec.severity.toUpperCase()}] ${rec.packageName}: ${rec.explanation}`);
      lines.push(`    Command: ${rec.command}`);
    }
  }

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
  options: {dbPath?: string; includeDeps?: boolean; offline?: boolean} = {},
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

  let dependencyReport: DependencyAnalysisReport | null = null;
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

    if (options.includeDeps) {
      const metadataService = new PackageMetadataService(store);
      const auditService = new SecurityAuditService(undefined, {store, processRunner});
      const depAnalyzer = new ProjectDependencyAnalyzer(
        fs,
        env.platform,
        metadataService,
        auditService,
      );
      dependencyReport = await depAnalyzer.analyze(resolvedFolder, {
        offline: options.offline,
      });
    }
  } finally {
    store.close();
  }

  if (jsonOutput) {
    process.stdout.write(
      `${JSON.stringify(dependencyReport ? {...report, dependencyReport} : report, null, 2)}\n`,
    );
  } else {
    process.stdout.write(`${formatCheckReport(report)}\n`);
    if (dependencyReport) {
      process.stdout.write(`\n${formatDependencyReport(dependencyReport)}\n`);
    }
  }

  return report.ready ? 0 : 2;
}

export async function runDependencyCheck(
  folderArg: string,
  jsonOutput: boolean,
  options: {dbPath?: string; offline?: boolean; refresh?: boolean} = {},
): Promise<number> {
  const resolvedFolder = path.resolve(folderArg);
  const fs = new NodeFileSystem();
  if (!(await fs.isDirectory(resolvedFolder))) {
    process.stderr.write(`Project folder not found: ${resolvedFolder}\n`);
    return 1;
  }

  const processRunner = new ProcessRunner();
  const baseEnv = new NodeEnvironmentProvider();
  const store = new SqliteStore(options.dbPath ?? getDefaultDbPath());
  let depReport: DependencyAnalysisReport;
  try {
    const metadataService = new PackageMetadataService(store);
    const auditService = new SecurityAuditService(undefined, {store, processRunner});
    const depAnalyzer = new ProjectDependencyAnalyzer(
      fs,
      baseEnv.platform,
      metadataService,
      auditService,
    );
    depReport = await depAnalyzer.analyze(resolvedFolder, {
      offline: options.offline,
      forceRefresh: options.refresh,
    });
  } finally {
    store.close();
  }

  if (jsonOutput) {
    process.stdout.write(`${JSON.stringify(depReport, null, 2)}\n`);
  } else {
    process.stdout.write(`${formatDependencyReport(depReport)}\n`);
  }

  return depReport.auditStatus === 'vulnerabilities-found' ? 2 : 0;
}
