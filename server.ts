import crypto from 'node:crypto';
import fs from 'node:fs/promises';
import http from 'node:http';
import path from 'node:path';
import express, {type Request, type Response} from 'express';
import {createServer as createViteServer} from 'vite';
import {createDevDoctorApp} from './src/DevDoctor.App/appFactory.ts';
import {
  getDefaultDbPath,
} from './src/DevDoctor.App/localServer.ts';
import {injectSessionTokenIntoHtml} from './src/DevDoctor.App/securityMiddleware.ts';
import {
  NodeEnvironmentProvider,
  NodeFileSystem,
  ProcessRunner,
  SqliteStore,
  VersionFeedService,
  WinGetActionExecutor,
  WindowsRegistryReader,
} from './src/DevDoctor.Infrastructure/index.ts';

async function startServer() {
  const port = Number(process.env.PORT || 3000);
  const isProd = process.env.NODE_ENV === 'production';
  const sessionToken = crypto.randomBytes(32).toString('hex');

  const allowedHosts = new Set<string>([
    `localhost:${port}`,
    `127.0.0.1:${port}`,
    'localhost',
    '127.0.0.1',
  ]);
  const allowedOrigins = new Set<string>([
    `http://localhost:${port}`,
    `http://127.0.0.1:${port}`,
  ]);

  if (process.env.APP_URL) {
    try {
      const parsed = new URL(process.env.APP_URL);
      allowedHosts.add(parsed.host.toLowerCase());
      allowedOrigins.add(parsed.origin.toLowerCase());
      if (parsed.hostname.startsWith('ais-dev-')) {
        const preHost = parsed.host.toLowerCase().replace(/^ais-dev-/, 'ais-pre-');
        allowedHosts.add(preHost);
        allowedOrigins.add(`${parsed.protocol}//${preHost}`);
      }
    } catch {
      // Ignore malformed APP_URL
    }
  }

  const processRunner = new ProcessRunner();
  const nodeFs = new NodeFileSystem();
  const env = new NodeEnvironmentProvider();
  const registry = new WindowsRegistryReader(processRunner);
  const store = new SqliteStore(getDefaultDbPath());
  const feedService = new VersionFeedService(store);
  const actionExecutor = new WinGetActionExecutor(processRunner, nodeFs, env, registry);

  const app = createDevDoctorApp({
    processRunner,
    fs: nodeFs,
    env,
    registry,
    actionExecutor,
    store,
    feedService,
    securityPolicy: {
      sessionToken,
      allowedHosts,
      allowedOrigins,
      allowDynamicLoopbackPort: true,
      allowHostedRunApp: Boolean(process.env.K_SERVICE || process.env.APP_URL),
    },
    defaultProjectPath: process.cwd(),
    scanCacheTtlMs: 30_000,
  });

  if (!isProd) {
    const vite = await createViteServer({
      server: {middlewareMode: true},
      appType: 'spa',
    });

    app.use(async (req: Request, res: Response, next) => {
      if (req.path.startsWith('/api/')) {
        next();
        return;
      }

      const accept = req.headers.accept ?? '';
      if (req.method === 'GET' && (req.path === '/' || accept.includes('text/html'))) {
        try {
          const templatePath = path.resolve(import.meta.dirname, 'index.html');
          const rawHtml = await fs.readFile(templatePath, 'utf8');
          const transformed = await vite.transformIndexHtml(req.originalUrl, rawHtml);
          res
            .status(200)
            .setHeader('Content-Type', 'text/html; charset=utf-8')
            .end(injectSessionTokenIntoHtml(transformed, sessionToken));
          return;
        } catch (err) {
          vite.ssrFixStacktrace(err as Error);
          next(err);
          return;
        }
      }

      vite.middlewares(req, res, next);
    });
  } else {
    const distDir = path.resolve(import.meta.dirname, 'dist');
    app.use(express.static(distDir, {index: false}));
    app.get('*', async (_req: Request, res: Response) => {
      const indexHtml = await fs.readFile(path.join(distDir, 'index.html'), 'utf8');
      res
        .status(200)
        .setHeader('Content-Type', 'text/html; charset=utf-8')
        .send(injectSessionTokenIntoHtml(indexHtml, sessionToken));
    });
  }

  const server = http.createServer(app);
  server.listen(port, '0.0.0.0', () => {
    process.stdout.write(`Dev Doctor server listening on http://127.0.0.1:${port}\n`);
  });
}

startServer().catch((error: unknown) => {
  const message = error instanceof Error ? error.message : String(error);
  process.stderr.write(`Failed to start Dev Doctor server: ${message}\n`);
  process.exit(1);
});
