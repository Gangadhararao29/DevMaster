import { getSessionToken } from './sessionToken';
import type { ProblemDetails, SystemHealth } from '../types/system';

export class ApiError extends Error {
  public readonly status: number;
  public readonly title: string;

  constructor(status: number, title: string, detail: string) {
    super(detail);
    this.status = status;
    this.title = title;
  }
}

export async function apiFetch<T>(path: string, init?: RequestInit): Promise<T> {
  const headers = new Headers(init?.headers);
  const token = getSessionToken();
  if (token) {
    headers.set('X-DevCompass-Token', token);
  }

  const response = await fetch(path, {
    ...init,
    headers,
    cache: 'no-store'
  });

  if (!response.ok) {
    let title = response.statusText || 'Request failed';
    let detail = `HTTP ${response.status}`;

    try {
      const problem = (await response.json()) as ProblemDetails;
      if (problem.title) title = problem.title;
      if (problem.detail) detail = problem.detail;
    } catch {
      // Ignore non-JSON error payloads.
    }

    throw new ApiError(response.status, title, detail);
  }

  return (await response.json()) as T;
}

export async function fetchSystemHealth(): Promise<SystemHealth> {
  return apiFetch<SystemHealth>('/api/health');
}

export async function probeUnauthenticatedHealth(): Promise<{ status: number; detail: string }> {
  const response = await fetch('/api/health', { cache: 'no-store' });
  let detail = `HTTP ${response.status}`;
  try {
    const problem = (await response.json()) as ProblemDetails;
    if (problem.detail) {
      detail = `${problem.title ?? 'Rejected'}: ${problem.detail}`;
    }
  } catch {
    // Ignore parse error.
  }

  return { status: response.status, detail };
}
