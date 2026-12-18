import crypto from 'node:crypto';
import path from 'node:path';
import express, {type Express, type Request, type Response} from 'express';
import {
  BUILTIN_DEVELOPMENT_PROFILES,
  BUILTIN_TOOL_CATALOGUE,
  EnvironmentHealthService,
  PlanGenerator,
  ProjectAnalyzer,
  ToolScanner,
  analyzeEnvironmentPathDiagnostics,
  buildDependencyExecutionPlan,
  evaluateProfile,
  parseDevelopmentProfile,
  verifyDependencyExecutionOutcome,
  type DependencyAnalysisReport,
  type DependencyExecutionPlan,
  type DetectionResult,
  type DevelopmentProfile,
  type EnvironmentHealthReport,
  type IEnvironmentProvider,
  type IFileSystem,
  type IProcessRunner,
  type IRegistryReader,
  type PathDiagnosticFinding,
  type ProfileValidationReport,
  type ProjectAnalysisReport,
  type RemediationPlan,
} from '../DevDoctor.Core/index.ts';
import {
  PackageMetadataService,
  ProjectDependencyAnalyzer,
  RefreshedEnvironmentProvider,
  SecurityAuditService,
  exportJsonDiagnosticReport,
  exportMarkdownDiagnosticReport,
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
  readonly packageMetadataService?: PackageMetadataService;
  readonly securityAuditService?: SecurityAuditService;
  readonly securityPolicy: SecurityPolicy;
  readonly defaultProjectPath?: string;
  readonly planTtlMs?: number;
  readonly scanCacheTtlMs?: number;
}

export function createDevDoctorApp(deps: DevDoctorAppDependencies): Express {
  const app = express();
  app.disable('x-powered-by');
  app.use(express.json({limit: '256kb'}));
  app.use(createHostAndOriginGuard(deps.securityPolicy));

  const api = express.Router();
  api.use(createBearerAuthMiddleware(deps.securityPolicy.sessionToken));

  const planStore = new Map<string, RemediationPlan>();
  const dependencyPlanStore = new Map<string, DependencyExecutionPlan>();
  const runningActions = new Map<string, AbortController>();
  const runningDepActions = new Set<string>();
  const consumedActions = new Set<string>();
  const consumedDepActions = new Set<string>();
  const planGenerator = new PlanGenerator();

  // Persistent scanner instance for safe TTL caching on Windows/Linux
  let cachedScanner = new ToolScanner(deps.processRunner, deps.fs, deps.env, {
    cacheTtlMs: deps.scanCacheTtlMs ?? 0,
  });

  let lastDetections: DetectionResult[] = [];
  let lastPathFindings: PathDiagnosticFinding[] = [];
  let lastHealthReport: EnvironmentHealthReport | null = null;
  let lastProjectReport: ProjectAnalysisReport | null = null;
  let lastDependencyReport: DependencyAnalysisReport | null = null;
  let lastProfileReport: ProfileValidationReport | null = null;

  const getAllProfiles = (): DevelopmentProfile[] => {
    const customRows = deps.store.listProfiles();
    const customProfiles: DevelopmentProfile[] = [];
    for (const row of customRows) {
      try {
        customProfiles.push(parseDevelopmentProfile(JSON.parse(row.payloadJson)));
      } catch {
        // Ignore corrupt stored profile row
      }
    }
    const builtInIds = new Set(BUILTIN_DEVELOPMENT_PROFILES.map((p) => p.id));
    return [
      ...BUILTIN_DEVELOPMENT_PROFILES.map((b) => {
        const override = customProfiles.find((c) => c.id === b.id);
        return override ? {...override, isBuiltIn: true} : b;
      }),
      ...customProfiles.filter((c) => !builtInIds.has(c.id)),
    ];
  };

  const runEffectiveScan = async (forceRefresh = false) => {
    const registrySnapshot = await deps.registry.readPathValues();
    const effectiveEnv =
      deps.env.platform === 'win32'
        ? new RefreshedEnvironmentProvider(deps.env, registrySnapshot)
        : deps.env;

    if (forceRefresh || deps.env.platform === 'win32') {
      cachedScanner = new ToolScanner(deps.processRunner, deps.fs, effectiveEnv, {
        cacheTtlMs: deps.scanCacheTtlMs ?? 0,
      });
    }

    const detections = await cachedScanner.scanAll({forceRefresh});
    const pathFindings = await analyzeEnvironmentPathDiagnostics(
      detections,
      effectiveEnv,
      deps.fs,
      registrySnapshot,
    );
    const healthService = new EnvironmentHealthService(
      deps.processRunner,
      deps.fs,
      effectiveEnv,
    );
    const health = await healthService.evaluate(detections, pathFindings, registrySnapshot);

    lastDetections = detections;
    lastPathFindings = pathFindings;
    lastHealthReport = health;
    return {detections, pathFindings, health};
  };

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
    const forceRefreshScan = req.query.refresh === '1' || forceRefreshFeed;
    const {detections, pathFindings, health} = await runEffectiveScan(forceRefreshScan);
    const feeds = await deps.feedService.getFeeds({forceRefresh: forceRefreshFeed});

    const installedCount = detections.filter((d) => d.status === 'installed').length;
    const summary = `${installedCount}/${detections.length} tools installed · ${health.overallStatus}`;
    const scannedAt = new Date().toISOString();

    deps.store.insertHistory({
      id: crypto.randomUUID(),
      scannedAt,
      kind: 'machine-scan',
      projectPath: null,
      projectName: null,
      ready: health.overallStatus === 'healthy',
      summary,
      payloadJson: JSON.stringify({detections, pathFindings, health}),
    });

    res.json({
      scannedAt,
      platform: deps.env.platform,
      detections,
      pathFindings,
      health,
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

    const {detections} = await runEffectiveScan(false);
    const analyzer = new ProjectAnalyzer(deps.fs, deps.env.platform);
    const report = await analyzer.analyze(resolvedFolder, detections);
    lastProjectReport = report;

    const planId = `plan-${crypto.randomUUID()}`;
    const plan = planGenerator.createPlan(report, planId, {
      ttlMs: deps.planTtlMs,
    });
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

  const runDependencyAnalysis = async (
    resolvedFolder: string,
    options: {offline?: boolean; refreshMetadata?: boolean},
  ) => {
    const metadataService =
      deps.packageMetadataService ?? new PackageMetadataService(deps.store);
    const auditService =
      deps.securityAuditService ??
      new SecurityAuditService(undefined, {
        store: deps.store,
        processRunner: deps.processRunner,
      });
    const depAnalyzer = new ProjectDependencyAnalyzer(
      deps.fs,
      deps.env.platform,
      metadataService,
      auditService,
    );

    const dependencyReport = await depAnalyzer.analyze(resolvedFolder, {
      offline: options.offline,
      forceRefresh: options.refreshMetadata,
    });
    lastDependencyReport = dependencyReport;

    const executionPlan = buildDependencyExecutionPlan({
      planId: `dep-plan-${crypto.randomUUID()}`,
      projectPath: dependencyReport.projectPath,
      recommendations: dependencyReport.recommendations,
      dependencies: dependencyReport.dependencies,
      platform: deps.env.platform,
      ttlMs: deps.planTtlMs,
    });
    dependencyPlanStore.set(executionPlan.planId, executionPlan);
    return {report: dependencyReport, executionPlan};
  };

  api.post('/dependencies/analyze', async (req: Request, res: Response) => {
    const body = req.body as {
      folderPath?: unknown;
      offline?: unknown;
      refreshMetadata?: unknown;
    };
    const rawFolder = body?.folderPath;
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

    const result = await runDependencyAnalysis(resolvedFolder, {
      offline: body?.offline === true,
      refreshMetadata: body?.refreshMetadata === true,
    });

    res.json(result);
  });

  api.post(
    '/dependencies/plans/:planId/actions/:actionId/execute',
    async (req: Request, res: Response) => {
      const {planId, actionId} = req.params;
      const body = req.body as {userApproved?: unknown} | undefined;
      if (body?.userApproved !== true) {
        res.status(400).json({
          error: 'Explicit userApproved: true confirmation is required before modifying project dependencies.',
        });
        return;
      }

      const plan = dependencyPlanStore.get(planId);
      if (!plan) {
        res.status(404).json({
          error: 'Unknown dependency planId. Only server-generated dependency plans can execute.',
        });
        return;
      }

      if (Date.now() > Date.parse(plan.expiresAt)) {
        res.status(410).json({
          error: 'Dependency execution plan has expired. Re-run Project Doctor first.',
        });
        return;
      }

      const action = plan.actions.find(
        (a) => a.actionId === actionId || a.recommendationId === actionId,
      );
      if (!action) {
        res.status(404).json({error: 'Unknown dependency actionId in plan.'});
        return;
      }

      if (!action.canAutoExecute || !action.executable) {
        res.status(400).json({
          error: action.reasonUnavailable ?? 'Action requires manual resolution.',
        });
        return;
      }

      const execKey = `${planId}:${action.actionId}`;
      if (runningDepActions.has(execKey)) {
        res.status(409).json({error: 'Dependency update is already running.'});
        return;
      }
      if (consumedDepActions.has(execKey)) {
        res.status(409).json({
          error: 'Dependency update has already been executed. Re-run Project Doctor to verify or start a fresh plan.',
        });
        return;
      }

      runningDepActions.add(execKey);
      consumedDepActions.add(execKey);
      action.status = 'running';

      res.setHeader('Content-Type', 'text/event-stream; charset=utf-8');
      res.setHeader('Cache-Control', 'no-cache, no-transform');
      res.setHeader('Connection', 'keep-alive');
      res.flushHeaders?.();

      const writeEvent = (payload: unknown) => {
        if (!res.writableEnded) {
          res.write(`data: ${JSON.stringify(payload)}\n\n`);
        }
      };

      try {
        writeEvent({
          type: 'progress',
          actionId: action.actionId,
          recommendationId: action.recommendationId,
          packageName: action.packageName,
          status: 'running',
          message: `Executing ${action.displayCommand} in ${action.workingDirectory}...`,
        });

        const procRes = await deps.processRunner.run({
          executable: action.executable,
          args: action.args,
          cwd: action.workingDirectory,
          timeoutMs: 120_000,
        });

        const outputLines = [procRes.stdout, procRes.stderr]
          .filter(Boolean)
          .join('\n')
          .split(/\r?\n/)
          .map((l) => l.trim())
          .filter(Boolean)
          .slice(-40);

        for (const line of outputLines) {
          action.logs.push(line);
          writeEvent({
            type: 'log',
            actionId: action.actionId,
            recommendationId: action.recommendationId,
            packageName: action.packageName,
            message: line,
          });
        }

        if (procRes.timedOut || procRes.exitCode !== 0) {
          const errMsg =
            procRes.errorMessage ||
            procRes.stderr.trim() ||
            `Package manager exited with code ${procRes.exitCode ?? 'unknown'}.`;
          action.status = 'failed';
          action.logs.push(errMsg);

          deps.store.insertInstallation({
            id: crypto.randomUUID(),
            executedAt: new Date().toISOString(),
            planId: plan.planId,
            actionId: action.actionId,
            toolId: action.packageManager,
            packageId: action.packageName,
            targetVersion: action.targetVersion ?? 'lockfile',
            status: 'failed',
            summary: errMsg,
            logsJson: JSON.stringify(action.logs),
          });

          writeEvent({
            type: 'complete',
            actionId: action.actionId,
            recommendationId: action.recommendationId,
            packageName: action.packageName,
            status: 'failed',
            message: errMsg,
          });
          res.end();
          return;
        }

        action.status = 'verifying';
        writeEvent({
          type: 'verifying',
          actionId: action.actionId,
          recommendationId: action.recommendationId,
          packageName: action.packageName,
          status: 'verifying',
          message: 'Re-analyzing project manifests, lockfiles, and security advisories...',
        });

        const refreshed = await runDependencyAnalysis(plan.projectPath, {
          offline: false,
          refreshMetadata: false,
        });

        const verification = verifyDependencyExecutionOutcome({
          action,
          refreshedReport: refreshed.report,
        });

        action.status = verification.status;
        action.logs.push(verification.message);

        deps.store.insertInstallation({
          id: crypto.randomUUID(),
          executedAt: new Date().toISOString(),
          planId: plan.planId,
          actionId: action.actionId,
          toolId: action.packageManager,
          packageId: action.packageName,
          targetVersion: action.targetVersion ?? 'lockfile',
          status: verification.status,
          summary: verification.message,
          logsJson: JSON.stringify(action.logs),
        });

        writeEvent({
          type: 'complete',
          actionId: action.actionId,
          recommendationId: action.recommendationId,
          packageName: action.packageName,
          status: verification.status,
          message: verification.message,
          updatedReport: refreshed.report,
          updatedPlan: refreshed.executionPlan,
        });
        res.end();
      } catch (err) {
        const message = err instanceof Error ? err.message : 'Dependency update failed.';
        action.status = 'failed';
        action.logs.push(message);
        writeEvent({
          type: 'complete',
          actionId: action.actionId,
          recommendationId: action.recommendationId,
          packageName: action.packageName,
          status: 'failed',
          message,
        });
        res.end();
      } finally {
        runningDepActions.delete(execKey);
      }
    },
  );

  api.get('/profiles', (_req: Request, res: Response) => {
    res.json({profiles: getAllProfiles()});
  });

  api.post('/profiles', (req: Request, res: Response) => {
    try {
      const profile = parseDevelopmentProfile(req.body);
      deps.store.saveProfile(
        profile.id,
        profile.name,
        profile.description,
        JSON.stringify(profile),
        new Date().toISOString(),
      );
      res.status(201).json({profile});
    } catch (err) {
      res.status(400).json({
        error: err instanceof Error ? err.message : 'Invalid profile definition.',
      });
    }
  });

  api.post('/profiles/:profileId/check', async (req: Request, res: Response) => {
    const profile = getAllProfiles().find((p) => p.id === req.params.profileId);
    if (!profile) {
      res.status(404).json({error: `Unknown profile "${req.params.profileId}".`});
      return;
    }

    const {detections} = await runEffectiveScan(false);
    const report = evaluateProfile(profile, detections);
    lastProfileReport = report;

    const syntheticProjectReport: ProjectAnalysisReport = {
      projectPath: `profile:${profile.id}`,
      projectName: profile.name,
      analyzedAt: report.checkedAt,
      detectedFiles: [],
      technologies: [profile.name],
      requirements: report.checks
        .filter((c) => c.rule.required)
        .map((c) => ({
          id: `profile:${profile.id}:${c.rule.toolId}`,
          toolId: c.rule.toolId,
          displayName: c.displayName,
          sourceFile: `profile:${profile.name}`,
          requiredExpression: c.rule.compatibleRange,
          requiredKind: 'semver-range',
          explanation: c.summary,
          suggestedResolution: `Install or update ${c.displayName} to ${c.rule.recommendedVersion}.`,
        })),
      checks: report.checks
        .filter((c) => c.rule.required)
        .map((c) => ({
          requirement: {
            id: `profile:${profile.id}:${c.rule.toolId}`,
            toolId: c.rule.toolId,
            displayName: c.displayName,
            sourceFile: `profile:${profile.name}`,
            requiredExpression: c.rule.compatibleRange,
            requiredKind: 'semver-range',
          },
          toolStatus: c.toolStatus,
          installedVersion: c.installedVersion,
          matchingPath: null,
          status: c.status === 'unhealthy' ? 'mismatch' : c.status,
          summary: c.summary,
          explanation: c.rule.validationRule ?? c.summary,
          suggestedResolution:
            c.status === 'satisfied'
              ? null
              : `Install or update ${c.displayName} to ${c.rule.recommendedVersion}.`,
        })),
      ready: report.ready,
      warnings: [],
    };

    const planId = `plan-${crypto.randomUUID()}`;
    const plan = planGenerator.createPlan(syntheticProjectReport, planId, {
      ttlMs: deps.planTtlMs,
    });
    planStore.set(plan.planId, plan);

    deps.store.insertHistory({
      id: crypto.randomUUID(),
      scannedAt: report.checkedAt,
      kind: 'profile-check',
      projectPath: `profile:${profile.id}`,
      projectName: profile.name,
      ready: report.ready,
      summary: `${profile.name}: ${report.requiredSatisfied}/${report.requiredTotal} required tools satisfied`,
      payloadJson: JSON.stringify(report),
    });

    res.json({report, plan, detections});
  });

  api.get('/packages/:toolId/availability', async (req: Request, res: Response) => {
    const toolId = req.params.toolId.trim();
    const targetVersion =
      typeof req.query.version === 'string' ? req.query.version.trim() : undefined;
    if (!deps.actionExecutor.checkPackageAvailability) {
      res.json({
        packageId: toolId,
        available: false,
        source: 'unsupported-platform',
        message: 'Package availability check is not implemented by current executor.',
      });
      return;
    }
    const result = await deps.actionExecutor.checkPackageAvailability(toolId, targetVersion);
    res.json(result);
  });

  api.post('/plans/tool', (req: Request, res: Response) => {
    const body = req.body as {
      toolId?: unknown;
      targetVersion?: unknown;
      actionKind?: unknown;
    };
    const toolId = body?.toolId;
    if (typeof toolId !== 'string' || toolId.trim().length === 0) {
      res.status(400).json({error: 'toolId must be a non-empty string.'});
      return;
    }

    const def = BUILTIN_TOOL_CATALOGUE.find((t) => t.id === toolId.trim());
    if (!def) {
      res.status(404).json({error: `Tool "${toolId}" is not in the built-in catalogue.`});
      return;
    }

    const targetVersion =
      typeof body.targetVersion === 'string' ? body.targetVersion.trim() : undefined;
    const actionKind = body.actionKind === 'update' ? 'update' : 'install';

    const planId = `plan-${crypto.randomUUID()}`;
    const plan = planGenerator.createToolInstallPlan(
      def.id,
      planId,
      `${actionKind === 'update' ? 'Update' : 'Install'} ${def.displayName} from workstation inventory`,
      {
        targetVersion,
        actionKind,
        ttlMs: deps.planTtlMs,
      },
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

      if (Date.now() > Date.parse(plan.expiresAt)) {
        res.status(410).json({error: 'Remediation plan has expired. Generate a fresh plan.'});
        return;
      }

      const action = plan.actions.find((a) => a.actionId === actionId);
      if (!action) {
        res.status(404).json({error: 'Unknown actionId in plan.'});
        return;
      }

      if (action.command.runner === 'diagnostic') {
        res.status(400).json({
          error: 'This action requires manual investigation and cannot auto-install.',
        });
        return;
      }

      const executionKey = `${planId}:${actionId}`;
      if (runningActions.has(executionKey)) {
        res.status(409).json({error: 'Action is already running.'});
        return;
      }
      if (consumedActions.has(executionKey)) {
        res.status(409).json({
          error: 'Action has already been executed and cannot be replayed. Use retry for a new attempt.',
        });
        return;
      }

      const controller = new AbortController();
      runningActions.set(executionKey, controller);
      consumedActions.add(executionKey);

      res.setHeader('Content-Type', 'text/event-stream; charset=utf-8');
      res.setHeader('Cache-Control', 'no-cache, no-transform');
      res.setHeader('Connection', 'keep-alive');
      res.flushHeaders?.();

      const writeEvent = (payload: unknown) => {
        if (!res.writableEnded) {
          res.write(`data: ${JSON.stringify(payload)}\n\n`);
        }
      };

      try {
        const result = await deps.actionExecutor.executeAndVerify(
          action,
          (event) => {
            writeEvent(event);
          },
          {signal: controller.signal},
        );

        cachedScanner.invalidate(action.toolId);
        const idx = lastDetections.findIndex((d) => d.toolId === result.verification.toolId);
        if (idx >= 0) {
          lastDetections[idx] = result.verification;
        }

        const recordedStatus =
          action.status === 'verified'
            ? 'verified'
            : action.status === 'cancelled'
              ? 'cancelled'
              : 'failed';

        deps.store.insertInstallation({
          id: crypto.randomUUID(),
          executedAt: new Date().toISOString(),
          planId: plan.planId,
          actionId: action.actionId,
          toolId: action.toolId,
          packageId: action.wingetPackageId,
          targetVersion: action.targetVersion,
          status: recordedStatus,
          summary: action.logs[action.logs.length - 1] ?? recordedStatus,
          logsJson: JSON.stringify(action.logs),
        });

        res.end();
      } catch (error) {
        const message = error instanceof Error ? error.message : 'Execution failed.';
        action.status = 'failed';
        action.logs.push(message);

        deps.store.insertInstallation({
          id: crypto.randomUUID(),
          executedAt: new Date().toISOString(),
          planId: plan.planId,
          actionId: action.actionId,
          toolId: action.toolId,
          packageId: action.wingetPackageId,
          targetVersion: action.targetVersion,
          status: 'failed',
          summary: message,
          logsJson: JSON.stringify(action.logs),
        });

        writeEvent({
          type: 'complete',
          actionId: action.actionId,
          toolId: action.toolId,
          message,
          status: 'failed',
        });
        res.end();
      } finally {
        runningActions.delete(executionKey);
      }
    },
  );

  api.post('/plans/:planId/actions/:actionId/cancel', (req: Request, res: Response) => {
    const {planId, actionId} = req.params;
    const executionKey = `${planId}:${actionId}`;
    const controller = runningActions.get(executionKey);
    if (!controller) {
      res.status(404).json({error: 'No running execution found for this action.'});
      return;
    }
    controller.abort();
    res.json({cancelled: true, planId, actionId});
  });

  api.post('/plans/:planId/actions/:actionId/retry', (req: Request, res: Response) => {
    const {planId, actionId} = req.params;
    const plan = planStore.get(planId);
    if (!plan) {
      res.status(404).json({error: 'Unknown planId.'});
      return;
    }
    if (Date.now() > Date.parse(plan.expiresAt)) {
      res.status(410).json({error: 'Remediation plan has expired. Generate a fresh plan.'});
      return;
    }

    const action = plan.actions.find((a) => a.actionId === actionId);
    if (!action) {
      res.status(404).json({error: 'Unknown actionId in plan.'});
      return;
    }

    if (action.status !== 'failed' && action.status !== 'cancelled') {
      res.status(409).json({
        error: `Only failed or cancelled actions can be retried (current status: ${action.status}).`,
      });
      return;
    }

    const retryAction = planGenerator.createRetryAction(
      action,
      `${action.actionId}-retry-${crypto.randomUUID().slice(0, 8)}`,
    );
    plan.actions.push(retryAction);
    res.json({planId: plan.planId, action: retryAction, plan});
  });

  api.get('/history', (req: Request, res: Response) => {
    const limitRaw = Number(req.query.limit ?? 25);
    const limit = Number.isFinite(limitRaw) ? limitRaw : 25;
    res.json({entries: deps.store.listHistory(limit)});
  });

  api.get('/installations', (req: Request, res: Response) => {
    const limitRaw = Number(req.query.limit ?? 25);
    const limit = Number.isFinite(limitRaw) ? limitRaw : 25;
    res.json({entries: deps.store.listInstallations(limit)});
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

  api.get('/export/report', (req: Request, res: Response) => {
    const format = req.query.format === 'markdown' ? 'markdown' : 'json';
    if (format === 'markdown') {
      const content = exportMarkdownDiagnosticReport({
        detections: lastDetections,
        pathFindings: lastPathFindings,
        health: lastHealthReport,
        projectReport: lastProjectReport,
        dependencyReport: lastDependencyReport,
        profileReport: lastProfileReport,
      });
      res.json({
        filename: 'devdoctor.report.md',
        content,
      });
      return;
    }

    const report = exportJsonDiagnosticReport({
      detections: lastDetections,
      pathFindings: lastPathFindings,
      health: lastHealthReport,
      projectReport: lastProjectReport,
      dependencyReport: lastDependencyReport,
      profileReport: lastProfileReport,
    });
    res.json({
      filename: 'devdoctor.report.json',
      content: JSON.stringify(report, null, 2),
      report,
    });
  });

  app.use('/api', api);
  return app;
}
