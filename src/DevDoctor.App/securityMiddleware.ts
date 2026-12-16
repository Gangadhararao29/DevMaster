import crypto from 'node:crypto';
import type {NextFunction, Request, Response} from 'express';

export interface SecurityPolicy {
  readonly sessionToken: string;
  readonly allowedHosts: ReadonlySet<string>;
  readonly allowedOrigins: ReadonlySet<string>;
  readonly allowDynamicLoopbackPort?: boolean;
  readonly allowHostedRunApp?: boolean;
}

export function timingSafeTokenEquals(expected: string, actual: string): boolean {
  const a = Buffer.from(expected, 'utf8');
  const b = Buffer.from(actual, 'utf8');
  if (a.length !== b.length) {
    return false;
  }
  return crypto.timingSafeEqual(a, b);
}

export function isAllowedHost(
  hostHeader: string | undefined,
  policy: SecurityPolicy,
): boolean {
  if (!hostHeader) {
    return false;
  }
  const normalized = hostHeader.trim().toLowerCase();
  if (policy.allowedHosts.has(normalized)) {
    return true;
  }
  if (policy.allowDynamicLoopbackPort && /^(127\.0\.0\.1|localhost)(:\d+)?$/.test(normalized)) {
    return true;
  }
  if (policy.allowHostedRunApp && /^[a-z0-9-]+\.(?:[a-z0-9-]+\.)*run\.app(:\d+)?$/.test(normalized)) {
    return true;
  }
  return false;
}

export function isAllowedOrigin(
  originHeader: string | undefined,
  policy: SecurityPolicy,
): boolean {
  if (!originHeader) {
    return true;
  }
  const normalized = originHeader.trim().toLowerCase();
  if (policy.allowedOrigins.has(normalized)) {
    return true;
  }
  if (policy.allowDynamicLoopbackPort && /^https?:\/\/(127\.0\.0\.1|localhost)(:\d+)?$/.test(normalized)) {
    return true;
  }
  if (policy.allowHostedRunApp && /^https:\/\/[a-z0-9-]+\.(?:[a-z0-9-]+\.)*run\.app(:\d+)?$/.test(normalized)) {
    return true;
  }
  return false;
}

export function createHostAndOriginGuard(policy: SecurityPolicy) {
  return (req: Request, res: Response, next: NextFunction): void => {
    const hostHeader = req.headers.host;
    if (!isAllowedHost(hostHeader, policy)) {
      res.status(403).json({error: 'Forbidden: unexpected Host header.'});
      return;
    }

    const originHeader = req.headers.origin;
    if (originHeader && !isAllowedOrigin(originHeader, policy)) {
      res.status(403).json({error: 'Forbidden: unexpected Origin header.'});
      return;
    }

    next();
  };
}

export function createBearerAuthMiddleware(sessionToken: string) {
  return (req: Request, res: Response, next: NextFunction): void => {
    const authHeader = req.headers.authorization;
    if (!authHeader || !authHeader.startsWith('Bearer ')) {
      res.status(401).json({error: 'Unauthorized: missing session token.'});
      return;
    }

    const provided = authHeader.slice('Bearer '.length).trim();
    if (!timingSafeTokenEquals(sessionToken, provided)) {
      res.status(401).json({error: 'Unauthorized: invalid session token.'});
      return;
    }

    next();
  };
}

export function injectSessionTokenIntoHtml(html: string, sessionToken: string): string {
  const escaped = sessionToken.replace(/[^a-f0-9]/gi, '');
  const metaTag = `<meta name="devdoctor-session" content="${escaped}" />`;
  if (html.includes('</head>')) {
    return html.replace('</head>', `  ${metaTag}\n  </head>`);
  }
  return `${metaTag}\n${html}`;
}
