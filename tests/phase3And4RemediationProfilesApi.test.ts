import http from 'node:http';
import {afterEach, describe, expect, it} from 'vitest';
import {createDevDoctorApp} from '../src/DevDoctor.App/appFactory.ts';
import {
  BUILTIN_DEVELOPMENT_PROFILES,
  DetectionStatus,
  PlanGenerator,
  evaluateProfile,
  parseDevelopmentProfile,
  type DetectionResult,
  type PlanAction,
  type ProjectAnalysisReport,
} from '../src/DevDoctor.Core/index.ts';
import {
  SqliteStore,
  VersionFeedService,
  WinGetActionExecutor,
  type ExecutionStreamEvent,
  type IActionExecutor,
} from '../src/DevDoctor.Infrastructure/index.ts';
import {
  FakeEnvironmentProvider,
  FakeFileSystem,
  FakeProcessRunner,
  FakeRegistryReader,
} from './fakes/FakeEnvironment.ts';

function createApiServer(options: {
  executor?: IActionExecutor;
  planTtlMs?: number;
} = {}) {
  const token = 'test-session-token-12345';
  const fs = new FakeFileSystem('win32');
  fs.addFile('C:\\Repos\\App\\package.json', JSON.stringify({engines: {node: '>=20.0.0'}}));
  const runner = new FakeProcessRunner('win32');
  const env = new FakeEnvironmentProvider({
    platform: 'win32',
    pathEntries: ['C:\\Windows\\System32'],
  });
  const registry = new FakeRegistryReader();
  const store = new SqliteStore(':memory:');
  const feedService = new VersionFeedService(store, async () => {
    throw new Error('Offline');
  });

  const actionExecutor: IActionExecutor = options.executor ?? {
    async executeAndVerify(action, onEvent) {
      action.status = 'verified';
      onEvent({
        type: 'complete',
        actionId: action.actionId,
        toolId: action.toolId,
        message: 'Done',
        status: 'verified',
      });
      return {
        action,
        verification: {
          toolId: action.toolId,
          displayName: action.displayName,
          status: DetectionStatus.Installed,
          versions: [{version: '2.47.1', path: 'C:\\Program Files\\Git\\cmd\\git.exe', isActive: true, kind: 'cli'}],
          activeVersion: '2.47.1',
          activePath: 'C:\\Program Files\\Git\\cmd\\git.exe',
          detectionMethod: 'stub',
          warnings: [],
        },
      };
    },
  };

  const allowedHosts = new Set<string>();
  const allowedOrigins = new Set<string>();

  const app = createDevDoctorApp({
    processRunner: runner,
    fs,
    env,
    registry,
    actionExecutor,
    store,
    feedService,
    planTtlMs: options.planTtlMs,
    securityPolicy: {
      sessionToken: token,
      allowedHosts,
      allowedOrigins,
      allowDynamicLoopbackPort: false,
    },
  });

  const server = http.createServer(app);
  return new Promise<{
    baseUrl: string;
    token: string;
    store: SqliteStore;
    close: () => Promise<void>;
  }>((resolve) => {
    server.listen(0, '127.0.0.1', () => {
      const addr = server.address();
      const port = typeof addr === 'object' && addr ? addr.port : 0;
      allowedHosts.add(`127.0.0.1:${port}`);
      allowedOrigins.add(`http://127.0.0.1:${port}`);
      resolve({
        baseUrl: `http://127.0.0.1:${port}`,
        token,
        store,
        close: () =>
          new Promise<void>((res) => {
            store.close();
            server.closeAllConnections?.();
            server.close(() => res());
          }),
      });
    });
  });
}

describe('Phase 3 & 4 — Remediation lifecycle, profiles, WinGet verification, and exports', () => {
  let activeServer: Awaited<ReturnType<typeof createApiServer>> | null = null;

  afterEach(async () => {
    if (activeServer) {
      await activeServer.close();
      activeServer = null;
    }
  });

  it('generates investigate actions for Unknown tools and repair actions for Unhealthy tools', () => {
    const gen = new PlanGenerator();
    const report: ProjectAnalysisReport = {
      projectPath: 'C:\\Repo',
      projectName: 'Repo',
      analyzedAt: new Date().toISOString(),
      detectedFiles: ['package.json', 'pyproject.toml'],
      technologies: ['Node.js', 'Python'],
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
          toolStatus: DetectionStatus.Unknown,
          installedVersion: null,
          matchingPath: null,
          status: 'unknown',
          summary: 'Probe timed out',
          explanation: 'Node probe timed out',
          suggestedResolution: 'Inspect PATH',
        },
        {
          requirement: {
            id: 'py',
            toolId: 'python',
            displayName: 'Python',
            sourceFile: 'pyproject.toml',
            requiredExpression: '>=3.11',
            requiredKind: 'semver-range',
          },
          toolStatus: DetectionStatus.Unhealthy,
          installedVersion: null,
          matchingPath: 'C:\\Python\\python.exe',
          status: 'mismatch',
          summary: 'Python runtime failed probe',
          explanation: 'Python runtime crashed',
          suggestedResolution: 'Repair Python',
        },
      ],
      ready: false,
      warnings: [],
    };

    const plan = gen.createPlan(report, 'plan-diag');
    const nodeAct = plan.actions.find((a) => a.toolId === 'nodejs');
    const pyAct = plan.actions.find((a) => a.toolId === 'python');
    expect(nodeAct?.actionKind).toBe('investigate');
    expect(nodeAct?.command.runner).toBe('diagnostic');
    expect(nodeAct?.status).toBe('investigation-required');
    expect(pyAct?.actionKind).toBe('repair');
    expect(pyAct?.status).toBe('pending-approval');

    const versioned = gen.createToolInstallPlan('git', 'plan-git', 'Install specific Git', {
      targetVersion: '2.47.1',
    });
    expect(versioned.actions[0]?.command.args).toContain('--version');
    expect(versioned.actions[0]?.command.args).toContain('2.47.1');
  });

  it('validates DevelopmentProfiles and rejects unknown tools in custom profiles', () => {
    expect(BUILTIN_DEVELOPMENT_PROFILES).toHaveLength(5);
    expect(() =>
      parseDevelopmentProfile({
        id: 'bad',
        name: 'Bad',
        rules: [{toolId: 'not-a-tool', required: true, compatibleRange: '>=1.0.0', recommendedVersion: '1.0.0'}],
      }),
    ).toThrow(/Unknown toolId/);

    const custom = parseDevelopmentProfile({
      id: 'Node Team',
      name: 'Node Team',
      description: 'Custom profile',
      rules: [{toolId: 'nodejs', required: true, compatibleRange: '>=20.0.0', recommendedVersion: '22.14.0'}],
    });
    expect(custom.id).toBe('node-team');

    const detections: DetectionResult[] = [
      {
        toolId: 'nodejs',
        displayName: 'Node.js',
        status: DetectionStatus.Installed,
        versions: [{version: '22.14.0', path: '/usr/bin/node', isActive: true, kind: 'cli'}],
        activeVersion: '22.14.0',
        activePath: '/usr/bin/node',
        detectionMethod: 'cli',
        warnings: [],
      },
    ];
    const evalReport = evaluateProfile(custom, detections);
    expect(evalReport.ready).toBe(true);
    expect(evalReport.checks[0]?.meetsRecommended).toBe(true);
  });

  it('enforces plan expiration, replay protection, concurrent locks, cancel/retry, and profile + report endpoints', async () => {
    const control: {release: (() => void) | null} = {release: null};
    const slowExecutor: IActionExecutor = {
      executeAndVerify(action: PlanAction, onEvent: (e: ExecutionStreamEvent) => void, opts) {
        return new Promise((resolve) => {
          onEvent({
            type: 'progress',
            actionId: action.actionId,
            toolId: action.toolId,
            message: 'Running...',
            status: 'running',
          });
          const finish = (status: PlanAction['status']) => {
            action.status = status;
            onEvent({
              type: 'complete',
              actionId: action.actionId,
              toolId: action.toolId,
              message: status === 'cancelled' ? 'Cancelled' : 'Verified',
              status,
            });
            resolve({
              action,
              verification: {
                toolId: action.toolId,
                displayName: action.displayName,
                status: DetectionStatus.Installed,
                versions: [{version: '2.47.1', path: 'C:\\Git\\git.exe', isActive: true, kind: 'cli'}],
                activeVersion: '2.47.1',
                activePath: 'C:\\Git\\git.exe',
                detectionMethod: 'stub',
                warnings: [],
              },
            });
          };
          if (opts?.signal) {
            opts.signal.addEventListener('abort', () => finish('cancelled'), {once: true});
          }
          control.release = () => finish('verified');
        });
      },
    };

    // 1. Expired plan returns 410
    activeServer = await createApiServer({planTtlMs: -1000});
    const expPlanRes = await fetch(`${activeServer.baseUrl}/api/plans/tool`, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${activeServer.token}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify({toolId: 'git'}),
    });
    const {plan: expiredPlan} = (await expPlanRes.json()) as {plan: {planId: string; actions: PlanAction[]}};
    const expExec = await fetch(
      `${activeServer.baseUrl}/api/plans/${expiredPlan.planId}/actions/${expiredPlan.actions[0].actionId}/execute`,
      {method: 'POST', headers: {Authorization: `Bearer ${activeServer.token}`}},
    );
    expect(expExec.status).toBe(410);
    await activeServer.close();
    activeServer = null;

    // 2. Active execution lock (409), cancel, retry, replay block, and profiles/exports
    activeServer = await createApiServer({executor: slowExecutor, planTtlMs: 60_000});
    const planRes = await fetch(`${activeServer.baseUrl}/api/plans/tool`, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${activeServer.token}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify({toolId: 'git'}),
    });
    const {plan} = (await planRes.json()) as {plan: {planId: string; actions: PlanAction[]}};
    const actionId = plan.actions[0].actionId;

    const firstExecPromise = fetch(
      `${activeServer.baseUrl}/api/plans/${plan.planId}/actions/${actionId}/execute`,
      {method: 'POST', headers: {Authorization: `Bearer ${activeServer.token}`}},
    );

    // Wait briefly until server registers running execution
    await new Promise((r) => setTimeout(r, 30));

    const duplicateExec = await fetch(
      `${activeServer.baseUrl}/api/plans/${plan.planId}/actions/${actionId}/execute`,
      {method: 'POST', headers: {Authorization: `Bearer ${activeServer.token}`}},
    );
    expect(duplicateExec.status).toBe(409);

    const cancelRes = await fetch(
      `${activeServer.baseUrl}/api/plans/${plan.planId}/actions/${actionId}/cancel`,
      {method: 'POST', headers: {Authorization: `Bearer ${activeServer.token}`}},
    );
    expect(cancelRes.status).toBe(200);

    const firstExecRes = await firstExecPromise;
    expect(await firstExecRes.text()).toContain('"status":"cancelled"');

    // Replaying same actionId returns 409
    const replayRes = await fetch(
      `${activeServer.baseUrl}/api/plans/${plan.planId}/actions/${actionId}/execute`,
      {method: 'POST', headers: {Authorization: `Bearer ${activeServer.token}`}},
    );
    expect(replayRes.status).toBe(409);

    // Retry creates fresh action
    const retryRes = await fetch(
      `${activeServer.baseUrl}/api/plans/${plan.planId}/actions/${actionId}/retry`,
      {method: 'POST', headers: {Authorization: `Bearer ${activeServer.token}`}},
    );
    expect(retryRes.status).toBe(200);
    const retryJson = (await retryRes.json()) as {action: PlanAction};
    expect(retryJson.action.actionId).not.toBe(actionId);

    // Execute retry & release normally
    const retryExecPromise = fetch(
      `${activeServer.baseUrl}/api/plans/${plan.planId}/actions/${retryJson.action.actionId}/execute`,
      {method: 'POST', headers: {Authorization: `Bearer ${activeServer.token}`}},
    );
    await new Promise((r) => setTimeout(r, 30));
    control.release?.();
    expect(await (await retryExecPromise).text()).toContain('"status":"verified"');

    // Installation history persisted in SQLite
    const installsRes = await fetch(`${activeServer.baseUrl}/api/installations`, {
      headers: {Authorization: `Bearer ${activeServer.token}`},
    });
    const installsJson = (await installsRes.json()) as {entries: Array<{status: string}>};
    expect(installsJson.entries.some((e) => e.status === 'cancelled')).toBe(true);
    expect(installsJson.entries.some((e) => e.status === 'verified')).toBe(true);

    // Profile endpoints + report exports
    const profileCheckRes = await fetch(
      `${activeServer.baseUrl}/api/profiles/dotnet-developer/check`,
      {method: 'POST', headers: {Authorization: `Bearer ${activeServer.token}`}},
    );
    expect(profileCheckRes.status).toBe(200);

    const mdRes = await fetch(`${activeServer.baseUrl}/api/export/report?format=markdown`, {
      headers: {Authorization: `Bearer ${activeServer.token}`},
    });
    const mdJson = (await mdRes.json()) as {content: string};
    expect(mdJson.content).toContain('# Dev Doctor Environment Report');
  });

  it('WinGetActionExecutor fails cleanly on non-Windows hosts without invoking powershell', async () => {
    const fs = new FakeFileSystem('linux');
    const runner = new FakeProcessRunner('linux');
    const env = new FakeEnvironmentProvider({platform: 'linux'});
    const registry = new FakeRegistryReader();
    const executor = new WinGetActionExecutor(runner, fs, env, registry);

    const gen = new PlanGenerator();
    const plan = gen.createToolInstallPlan('git', 'plan-linux', 'Install git');
    const result = await executor.executeAndVerify(plan.actions[0]!, () => {});
    expect(result.action.status).toBe('failed');
    expect(result.action.logs.some((l) => l.includes('Windows hosts only'))).toBe(true);
  });
});
