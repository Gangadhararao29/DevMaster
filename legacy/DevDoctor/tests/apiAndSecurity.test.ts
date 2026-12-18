import http from 'node:http';
import {afterEach, describe, expect, it} from 'vitest';
import {createDevDoctorApp} from '../src/DevDoctor.App/appFactory.ts';
import {
  DetectionStatus,
  ToolScanner,
  type DetectionResult,
  type PlanAction,
} from '../src/DevDoctor.Core/index.ts';
import {
  RefreshedEnvironmentProvider,
  SqliteStore,
  VersionFeedService,
  type ExecutionStreamEvent,
  type IActionExecutor,
} from '../src/DevDoctor.Infrastructure/index.ts';
import {
  FakeEnvironmentProvider,
  FakeFileSystem,
  FakeProcessRunner,
  FakeRegistryReader,
} from './fakes/FakeEnvironment.ts';

function startTestServer(options: {
  executor?: IActionExecutor;
  fs?: FakeFileSystem;
  runner?: FakeProcessRunner;
  env?: FakeEnvironmentProvider;
  registry?: FakeRegistryReader;
} = {}) {
  const token = 'a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2';
  const fs = options.fs ?? new FakeFileSystem('win32');
  const runner = options.runner ?? new FakeProcessRunner('win32');
  const env =
    options.env ??
    new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: ['C:\\Windows\\System32'],
      knownDirs: {ProgramFiles: 'C:\\Program Files'},
    });
  const registry = options.registry ?? new FakeRegistryReader();
  const store = new SqliteStore(':memory:');
  const feedService = new VersionFeedService(store, async () => {
    throw new Error('Offline test');
  });

  const actionExecutor: IActionExecutor = options.executor ?? {
    async executeAndVerify(action, onEvent) {
      action.status = 'failed';
      onEvent({
        type: 'complete',
        actionId: action.actionId,
        toolId: action.toolId,
        message: 'Stub executor',
        status: 'failed',
      });
      return {
        action,
        verification: {
          toolId: action.toolId,
          displayName: action.displayName,
          status: DetectionStatus.Missing,
          versions: [],
          activeVersion: null,
          activePath: null,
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
    securityPolicy: {
      sessionToken: token,
      allowedHosts,
      allowedOrigins,
      allowDynamicLoopbackPort: false,
    },
    defaultProjectPath: 'C:\\Repos\\Sample',
  });

  const server = http.createServer(app);
  return new Promise<{
    baseUrl: string;
    port: number;
    token: string;
    store: SqliteStore;
    close: () => Promise<void>;
  }>((resolve) => {
    server.listen(0, '127.0.0.1', () => {
      const addr = server.address();
      const port = typeof addr === 'object' && addr ? addr.port : 0;
      allowedHosts.add(`127.0.0.1:${port}`);
      allowedHosts.add(`localhost:${port}`);
      allowedOrigins.add(`http://127.0.0.1:${port}`);
      allowedOrigins.add(`http://localhost:${port}`);
      resolve({
        baseUrl: `http://127.0.0.1:${port}`,
        port,
        token,
        store,
        close: () =>
          new Promise<void>((res) => {
            store.close();
            server.close(() => res());
          }),
      });
    });
  });
}

function sendRawHttpRequest(
  port: number,
  path: string,
  headers: Record<string, string>,
  method = 'GET',
): Promise<{status: number; body: string}> {
  return new Promise((resolve, reject) => {
    const req = http.request(
      {
        host: '127.0.0.1',
        port,
        path,
        method,
        headers,
      },
      (res) => {
        let body = '';
        res.on('data', (chunk) => {
          body += chunk;
        });
        res.on('end', () => resolve({status: res.statusCode ?? 0, body}));
      },
    );
    req.on('error', reject);
    req.end();
  });
}

describe('Local API security, SSE plan execution, and verification (M4 & M5)', () => {
  let activeServer: Awaited<ReturnType<typeof startTestServer>> | null = null;

  afterEach(async () => {
    if (activeServer) {
      await activeServer.close();
      activeServer = null;
    }
  });

  it('refuses requests without the session token or with foreign Host/Origin headers', async () => {
    activeServer = await startTestServer();

    const noTokenRes = await fetch(`${activeServer.baseUrl}/api/health`);
    expect(noTokenRes.status).toBe(401);

    const badTokenRes = await fetch(`${activeServer.baseUrl}/api/health`, {
      headers: {Authorization: 'Bearer wrong-token'},
    });
    expect(badTokenRes.status).toBe(401);

    const foreignOriginRes = await fetch(`${activeServer.baseUrl}/api/health`, {
      headers: {
        Authorization: `Bearer ${activeServer.token}`,
        Origin: 'https://evil.example.com',
      },
    });
    expect(foreignOriginRes.status).toBe(403);

    const foreignHostRes = await sendRawHttpRequest(activeServer.port, '/api/health', {
      Host: 'evil.example.com',
      Authorization: `Bearer ${activeServer.token}`,
    });
    expect(foreignHostRes.status).toBe(403);

    const validRes = await fetch(`${activeServer.baseUrl}/api/health`, {
      headers: {Authorization: `Bearer ${activeServer.token}`},
    });
    expect(validRes.status).toBe(200);
  });

  it('rejects arbitrary plan IDs and verifies simulated Git install + PATH refresh via SSE', async () => {
    const fs = new FakeFileSystem('win32');
    const runner = new FakeProcessRunner('win32');
    const env = new FakeEnvironmentProvider({
      platform: 'win32',
      pathEntries: ['C:\\Windows\\System32'],
      knownDirs: {ProgramFiles: 'C:\\Program Files'},
    });

    const repo = 'C:\\Repos\\App';
    fs.addFile(`${repo}\\package.json`, JSON.stringify({engines: {node: '>=20.0.0'}}));

    let registryPathAfterInstall = '';
    const registry = new FakeRegistryReader({
      machinePath: '',
      userPath: '',
    });

    const executor: IActionExecutor = {
      async executeAndVerify(action: PlanAction, onEvent: (e: ExecutionStreamEvent) => void) {
        onEvent({
          type: 'progress',
          actionId: action.actionId,
          toolId: action.toolId,
          message: 'Installing Git.Git via WinGet...',
          status: 'running',
        });

        const gitExe = 'C:\\Program Files\\Git\\cmd\\git.exe';
        fs.addFile(gitExe);
        runner.register(gitExe, ['--version'], {
          exitCode: 0,
          stdout: 'git version 2.47.1.windows.1\n',
          stderr: '',
          timedOut: false,
        });
        registryPathAfterInstall = 'C:\\Program Files\\Git\\cmd';

        const refreshedEnv = new RefreshedEnvironmentProvider(env, {
          machinePath: registryPathAfterInstall,
          userPath: null,
        });
        const scanner = new ToolScanner(runner, fs, refreshedEnv);
        const verification: DetectionResult = await scanner.scanTool('git');
        action.status = verification.status === DetectionStatus.Installed ? 'verified' : 'failed';

        onEvent({
          type: 'complete',
          actionId: action.actionId,
          toolId: action.toolId,
          message: 'Verified Git 2.47.1.windows.1',
          status: action.status,
          verification,
        });
        return {action, verification};
      },
    };

    activeServer = await startTestServer({fs, runner, env, registry, executor});

    // 1. Reject arbitrary plan id
    const rogueRes = await fetch(
      `${activeServer.baseUrl}/api/plans/forged-plan/actions/act-1/execute`,
      {
        method: 'POST',
        headers: {Authorization: `Bearer ${activeServer.token}`},
      },
    );
    expect(rogueRes.status).toBe(404);

    // 2. Create server-side plan for Git
    const planRes = await fetch(`${activeServer.baseUrl}/api/plans/tool`, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${activeServer.token}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify({toolId: 'git'}),
    });
    expect(planRes.status).toBe(200);
    const {plan} = (await planRes.json()) as {plan: {planId: string; actions: PlanAction[]}};
    expect(plan.actions[0]?.wingetPackageId).toBe('Git.Git');

    // 3. Execute server plan and verify SSE stream
    const execRes = await fetch(
      `${activeServer.baseUrl}/api/plans/${plan.planId}/actions/${plan.actions[0].actionId}/execute`,
      {
        method: 'POST',
        headers: {Authorization: `Bearer ${activeServer.token}`},
      },
    );
    expect(execRes.status).toBe(200);
    const sseBody = await execRes.text();
    expect(sseBody).toContain('Installing Git.Git via WinGet...');
    expect(sseBody).toContain('"status":"verified"');
    expect(sseBody).toContain('2.47.1.windows.1');

    // 4. Verify history & exports
    await fetch(`${activeServer.baseUrl}/api/check`, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${activeServer.token}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify({folderPath: repo}),
    });

    const historyRes = await fetch(`${activeServer.baseUrl}/api/history`, {
      headers: {Authorization: `Bearer ${activeServer.token}`},
    });
    const historyJson = (await historyRes.json()) as {entries: Array<{kind: string}>};
    expect(historyJson.entries.some((e) => e.kind === 'project-check')).toBe(true);

    const wingetExport = await fetch(`${activeServer.baseUrl}/api/export/winget`, {
      headers: {Authorization: `Bearer ${activeServer.token}`},
    });
    const wingetJson = (await wingetExport.json()) as {content: string};
    expect(wingetJson.content).toContain('Microsoft.WinGet.DSC/WinGetPackage');
  });
});
