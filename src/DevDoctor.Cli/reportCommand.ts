import fsPromises from 'node:fs/promises';
import path from 'node:path';
import {
  EnvironmentHealthService,
  ProjectAnalyzer,
  ToolScanner,
  analyzeEnvironmentPathDiagnostics,
  evaluateProfile,
  type DependencyAnalysisReport,
  type ProfileValidationReport,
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
  exportJsonDiagnosticReport,
  exportMarkdownDiagnosticReport,
  exportTeamManifest,
  exportWinGetConfigurationYaml,
} from '../DevDoctor.Infrastructure/index.ts';
import {getDefaultDbPath} from '../DevDoctor.App/localServer.ts';
import {loadAllProfiles} from './profileCommand.ts';

export type ReportExportFormat = 'json' | 'markdown' | 'winget' | 'manifest';

export async function runReportExport(options: {
  format?: ReportExportFormat;
  outFile?: string;
  projectFolder?: string;
  profileSelector?: string;
  includeDeps?: boolean;
  offline?: boolean;
  dbPath?: string;
}): Promise<number> {
  const format = options.format ?? 'json';
  const processRunner = new ProcessRunner();
  const fs = new NodeFileSystem();
  const baseEnv = new NodeEnvironmentProvider();
  const registry = new WindowsRegistryReader(processRunner);
  const registrySnapshot = await registry.readPathValues();
  const env =
    baseEnv.platform === 'win32'
      ? new RefreshedEnvironmentProvider(baseEnv, registrySnapshot)
      : baseEnv;

  const scanner = new ToolScanner(processRunner, fs, env);
  const detections = await scanner.scanAll();
  const pathFindings = await analyzeEnvironmentPathDiagnostics(
    detections,
    env,
    fs,
    registrySnapshot,
  );
  const healthService = new EnvironmentHealthService(processRunner, fs, env);
  const health = await healthService.evaluate(detections, pathFindings, registrySnapshot);

  let projectReport: ProjectAnalysisReport | null = null;
  let dependencyReport: DependencyAnalysisReport | null = null;
  if (options.projectFolder) {
    const resolvedProject = path.resolve(options.projectFolder);
    if (!(await fs.isDirectory(resolvedProject))) {
      process.stderr.write(`Project folder not found: ${resolvedProject}\n`);
      return 1;
    }
    const analyzer = new ProjectAnalyzer(fs, env.platform);
    projectReport = await analyzer.analyze(resolvedProject, detections);

    if (options.includeDeps) {
      const store = new SqliteStore(options.dbPath ?? getDefaultDbPath());
      try {
        const depAnalyzer = new ProjectDependencyAnalyzer(
          fs,
          env.platform,
          new PackageMetadataService(store),
          new SecurityAuditService(undefined, {store, processRunner}),
        );
        dependencyReport = await depAnalyzer.analyze(resolvedProject, {
          offline: options.offline,
        });
      } finally {
        store.close();
      }
    }
  }

  let profileReport: ProfileValidationReport | null = null;
  if (options.profileSelector) {
    const store = new SqliteStore(options.dbPath ?? getDefaultDbPath());
    try {
      const profiles = loadAllProfiles(store);
      const needle = options.profileSelector.trim().toLowerCase();
      const profile = profiles.find(
        (p) => p.id.toLowerCase() === needle || p.name.toLowerCase() === needle,
      );
      if (!profile) {
        process.stderr.write(`Unknown profile "${options.profileSelector}".\n`);
        return 1;
      }
      profileReport = evaluateProfile(profile, detections);
    } finally {
      store.close();
    }
  }

  let content: string;
  if (format === 'markdown') {
    content = exportMarkdownDiagnosticReport({
      detections,
      pathFindings,
      health,
      projectReport,
      dependencyReport,
      profileReport,
    });
  } else if (format === 'winget') {
    content = exportWinGetConfigurationYaml(detections, projectReport);
  } else if (format === 'manifest') {
    content = JSON.stringify(exportTeamManifest(detections, projectReport), null, 2);
  } else {
    content = JSON.stringify(
      exportJsonDiagnosticReport({
        detections,
        pathFindings,
        health,
        projectReport,
        dependencyReport,
        profileReport,
      }),
      null,
      2,
    );
  }

  if (options.outFile) {
    const outPath = path.resolve(options.outFile);
    await fsPromises.mkdir(path.dirname(outPath), {recursive: true});
    await fsPromises.writeFile(outPath, `${content.trimEnd()}\n`, 'utf8');
    process.stdout.write(`Exported ${format} report to ${outPath}\n`);
  } else {
    process.stdout.write(`${content.trimEnd()}\n`);
  }

  return 0;
}
