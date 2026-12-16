import crypto from 'node:crypto';
import path from 'node:path';
import express, {type Express, type Request, type Response} from 'express';
import {
  BUILTIN_TOOL_CATALOGUE,
  PlanGenerator,
  ProjectAnalyzer,
  ToolScanner,
  analyzePathDiagnostics,
  type DetectionResult,
  type IEnvironmentProvider,
  type IFileSystem,
  type IProcessRunner,
  type IRegistryReader,
  type ProjectAnalysisReport,
  type RemediationPlan,
} from '../DevDoctor.Core/index.ts';
import {
  RefreshedEnvironmentProvider,
  exportTeamManifest,
  exportWinGetConfigurationYaml,
  type IActionExecutor,
  type SqliteStore,
  type VersionFeedService,
} from '../DevDoctor.Infrastructure/index.ts';
import {
  createBearerAuthMiddleware,
  createHostAndOriginGuard,
  type SecurityPolicy,
} from './securityMiddleware.ts';

export interface DevDoctorAppDependencies {
  readonly processRunner: IProcessRunner;
  readonly fs: IFileSystem;
  readonly env: IEnvironmentProvider;
  readonly registry: IRegistryReader;
  readonly actionExecutor: IActionExecutor;
  readonly store: SqliteStore;
  readonly feedService: VersionFeedService;
  readonly securityPolicy: SecurityPolicy;
  readonly defaultProjectPath?: string;
}

export function createDevDoctorApp(deps: DevDoctorAppDependencies): Express {
  const app = express();
  app.disable('x-powered-by');
  app.use(express.json({limit: '256kb'}));
  app.use(createHostAndOriginGuard(deps.securityPolicy));

  const api = express.Router();
  api.use(createBearerAuthMiddleware(deps.securityPolicy.sessionToken));

  const planStore = new Map<string, RemediationPlan>();
  const planGenerator = new PlanGenerator();
  let lastDetections: DetectionResult[] = [];
  let lastProjectReport: ProjectAnalysisReport | null = null;

  api.get('/health', (_req: Request, res: Response) => {
    res.json({
      ok: true,
      platform: deps.env.platform,
      defaultProjectPath: deps.defaultProjectPath ?? null,
    });
  });

  api.get('/catalogue', (_req: Request, res: Response) => {
    res.json({tools: BUILTIN_TOOL_CATALOGUE});
  });

  api.get('/scan', async (req: Request, res: Response) => {
    const forceRefreshFeed = req.query.refreshFeeds === '1';
    const registrySnapshot = await deps.registry.readPathValues();
    const effectiveEnv =
      deps.env.platform === 'win32'
        ? new RefreshedEnvironmentProvider(deps.env, registrySnapshot)
        : deps.env;

    const scanner = new ToolScanner(deps.processRunner, deps.fs, effectiveEnv);
    const detections = await scanner.scanAll();
    lastDetections = detections;

    const pathFindings = analyzePathDiagnostics(detections, effectiveEnv, registrySnapshot);
    const feeds = await deps.feedService.getFeeds({forceRefresh: forceRefreshFeed});

    const installedCount = detections.filter((d) => d.status === 'installed').length;
    const summary = `${installedCount}/${detections.length} tools installed`;
    const scannedAt = new Date().toISOString();

    deps.store.insertHistory({
      id: crypto.randomUUID(),
      scannedAt,
      kind: 'machine-scan',
      projectPath: null,
      projectName: null,
      ready: null,
      summary,
      payloadJson: JSON.stringify({detections, pathFindings}),
    });

    res.json({
      scannedAt,
      platform: deps.env.platform,
      detections,
      pathFindings,
      feeds,
    });
  });

  api.get('/feeds', async (req: Request, res: Response) => {
    const forceRefresh = req.query.refresh === '1';
    const feeds = await deps.feedService.getFeeds({forceRefresh});
    res.json(feeds);
  });

  api.post('/check', async (req: Request, res: Response) => {
    const rawFolder = (req.body as {folderPath?: unknown})?.folderPath;
    if (typeof rawFolder !== 'string' || rawFolder.trim().length === 0) {
      res.status(400).json({error: 'folderPath must be a non-empty string.'});
      return;
    }

    const resolvedFolder =
      deps.env.platform === 'win32'
        ? rawFolder.trim()
        : path.resolve(rawFolder.trim());

    if (!(await deps.fs.isDirectory(resolvedFolder))) {
      res.status(404).json({error: `Folder not found: ${resolvedFolder}`});
      return;
    }

    const registrySnapshot = await deps.registry.readPathValues();
    const effectiveEnv =
      deps.env.platform === 'win32'
        ? new RefreshedEnvironmentProvider(deps.env, registrySnapshot)
        : deps.env;

    const scanner = new ToolScanner(deps.processRunner, deps.fs, effectiveEnv);
    const detections = await scanner.scanAll();
    lastDetections = detections;

    const analyzer = new ProjectAnalyzer(deps.fs, deps.env.platform);
    const report = await analyzer.analyze(resolvedFolder, detections);
    lastProjectReport = report;

    const planId = `plan-${crypto.randomUUID()}`;
    const plan = planGenerator.createPlan(report, planId);
    planStore.set(plan.planId, plan);

    const satisfiedCount = report.checks.filter((c) => c.status === 'satisfied').length;
    const summary = `${report.projectName}: ${satisfiedCount}/${report.checks.length} requirements satisfied`;

    deps.store.insertHistory({
      id: crypto.randomUUID(),
      scannedAt: report.analyzedAt,
      kind: 'project-check',
      projectPath: report.projectPath,
      projectName: report.projectName,
      ready: report.ready,
      summary,
      payloadJson: JSON.stringify(report),
    });

    res.json({
      report,
      plan,
      detections,
    });
  });

  api.post('/plans/tool', (req: Request, res: Response) => {
    const toolId = (req.body as {toolId?: unknown})?.toolId;
    if (typeof toolId !== 'string' || toolId.trim().length === 0) {
      res.status(400).json({error: 'toolId must be a non-empty string.'});
      return;
    }

    const def = BUILTIN_TOOL_CATALOGUE.find((t) => t.id === toolId.trim());
    if (!def) {
      res.status(404).json({error: `Tool "${toolId}" is not in the built-in catalogue.`});
      return;
    }

    const planId = `plan-${crypto.randomUUID()}`;
    const plan = planGenerator.createToolInstallPlan(
      def.id,
      planId,
      `Install ${def.displayName} from workstation inventory`,
    );
    planStore.set(plan.planId, plan);
    res.json({plan});
  });

  api.post(
    '/plans/:planId/actions/:actionId/execute',
    async (req: Request, res: Response) => {
      const {planId, actionId} = req.params;
      const plan = planStore.get(planId);
      if (!plan) {
        res.status(404).json({error: 'Unknown planId. Only server-generated plans can execute.'});
        return;
      }

      const action = plan.actions.find((a) => a.actionId === actionId);
      if (!action) {
        res.status(404).json({error: 'Unknown actionId in plan.'});
        return;
      }

      res.setHeader('Content-Type', 'text/event-stream; charset=utf-8');
      res.setHeader('Cache-Control', 'no-cache, no-transform');
      res.setHeader('Connection', 'keep-alive');
      res.flushHeaders?.();

      const writeEvent = (payload: unknown) => {
        res.write(`data: ${JSON.stringify(payload)}\n\n`);
      };

      try {
        const result = await deps.actionExecutor.executeAndVerify(action, (event) => {
          writeEvent(event);
        });

        const idx = lastDetections.findIndex((d) => d.toolId === result.verification.toolId);
        if (idx >= 0) {
          lastDetections[idx] = result.verification;
        }
        res.end();
      } catch (error) {
        const message = error instanceof Error ? error.message : 'Execution failed.';
        action.status = 'failed';
        action.logs.push(message);
        writeEvent({
          type: 'complete',
          actionId: action.actionId,
          toolId: action.toolId,
          message,
          status: 'failed',
        });
        res.end();
      }
    },
  );

  api.get('/history', (req: Request, res: Response) => {
    const limitRaw = Number(req.query.limit ?? 25);
    const limit = Number.isFinite(limitRaw) ? limitRaw : 25;
    res.json({entries: deps.store.listHistory(limit)});
  });

  api.get('/export/winget', (_req: Request, res: Response) => {
    const yaml = exportWinGetConfigurationYaml(lastDetections, lastProjectReport);
    res.json({
      filename: 'devdoctor.winget.dsc.yaml',
      content: yaml,
    });
  });

  api.get('/export/manifest', (_req: Request, res: Response) => {
    const manifest = exportTeamManifest(lastDetections, lastProjectReport);
    res.json({
      filename: 'devdoctor.manifest.json',
      content: JSON.stringify(manifest, null, 2),
      manifest,
    });
  });

  app.use('/api', api);
  return app;
}
