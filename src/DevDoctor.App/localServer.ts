import crypto from 'node:crypto';
import fs from 'node:fs/promises';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import express, {type Request, type Response} from 'express';
import {
  NodeEnvironmentProvider,
  NodeFileSystem,
  ProcessRunner,
  SqliteStore,
  VersionFeedService,
  WinGetActionExecutor,
  WindowsRegistryReader,
} from '../DevDoctor.Infrastructure/index.ts';
import {createDevDoctorApp} from './appFactory.ts';
import {injectSessionTokenIntoHtml} from './securityMiddleware.ts';

export interface EmbeddedAssetMap {
  [urlPath: string]: {
    readonly mimeType: string;
    readonly base64: string;
  };
}

let embeddedAssets: EmbeddedAssetMap | null = null;

export function registerEmbeddedAssets(assets: EmbeddedAssetMap): void {
  embeddedAssets = assets;
}

export function getDefaultDbPath(): string {
  if (process.platform === 'win32' && process.env.LOCALAPPDATA) {
    return path.join(process.env.LOCALAPPDATA, 'DevDoctor', 'devdoctor.db');
  }
  return path.join(os.homedir(), '.devdoctor', 'devdoctor.db');
}

export async function startLocalDesktopServer(options: {
  port?: number;
  host?: string;
  distDir?: string;
  dbPath?: string;
} = {}): Promise<{url: string; port: number; sessionToken: string; close: () => Promise<void>}> {
  const host = options.host ?? '127.0.0.1';
  const requestedPort = options.port ?? 0;
  const sessionToken = crypto.randomBytes(32).toString('hex');

  const processRunner = new ProcessRunner();
  const nodeFs = new NodeFileSystem();
  const env = new NodeEnvironmentProvider();
  const registry = new WindowsRegistryReader(processRunner);
  const store = new SqliteStore(options.dbPath ?? getDefaultDbPath());
  const feedService = new VersionFeedService(store);
  const actionExecutor = new WinGetActionExecutor(processRunner, nodeFs, env, registry);

  const allowedHosts = new Set<string>();
  const allowedOrigins = new Set<string>();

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
      allowDynamicLoopbackPort: false,
    },
    defaultProjectPath: process.cwd(),
    scanCacheTtlMs: 30_000,
  });

  const fallbackBase =
    typeof import.meta?.dirname === 'string'
      ? path.resolve(import.meta.dirname, '../../dist')
      : path.resolve(process.cwd(), 'dist');
  const distDir = options.distDir ?? fallbackBase;

  app.get('*', async (req: Request, res: Response, next) => {
    if (req.path.startsWith('/api/')) {
      next();
      return;
    }

    const reqPath = req.path === '/' ? '/index.html' : req.path;

    if (embeddedAssets) {
      const asset = embeddedAssets[reqPath] ?? embeddedAssets['/index.html'];
      if (asset) {
        const buffer = Buffer.from(asset.base64, 'base64');
        res.setHeader('Content-Type', asset.mimeType);
        if (reqPath === '/index.html' || !embeddedAssets[reqPath]) {
          res.send(injectSessionTokenIntoHtml(buffer.toString('utf8'), sessionToken));
          return;
        }
        res.send(buffer);
        return;
      }
    }

    const candidate = path.resolve(distDir, `.${reqPath}`);
    if (candidate.startsWith(distDir + path.sep)) {
      try {
        const content = await fs.readFile(candidate);
        if (reqPath === '/index.html') {
          res.type('html').send(injectSessionTokenIntoHtml(content.toString('utf8'), sessionToken));
          return;
        }
        res.sendFile(candidate);
        return;
      } catch {
        // Fallback to index.html for SPA routes.
      }
    }

    try {
      const indexHtml = await fs.readFile(path.join(distDir, 'index.html'), 'utf8');
      res.type('html').send(injectSessionTokenIntoHtml(indexHtml, sessionToken));
    } catch {
      res.status(404).send('Frontend build not found.');
    }
  });

  const server = http.createServer(app);
  await new Promise<void>((resolve) => {
    server.listen(requestedPort, host, () => resolve());
  });

  const addr = server.address();
  const actualPort = typeof addr === 'object' && addr ? addr.port : requestedPort;
  allowedHosts.add(`127.0.0.1:${actualPort}`);
  allowedHosts.add(`localhost:${actualPort}`);
  allowedOrigins.add(`http://127.0.0.1:${actualPort}`);
  allowedOrigins.add(`http://localhost:${actualPort}`);

  const url = `http://${host}:${actualPort}`;
  return {
    url,
    port: actualPort,
    sessionToken,
    close: () =>
      new Promise<void>((resolve, reject) => {
        store.close();
        server.closeAllConnections?.();
        server.close((err) => (err ? reject(err) : resolve()));
      }),
  };
}
