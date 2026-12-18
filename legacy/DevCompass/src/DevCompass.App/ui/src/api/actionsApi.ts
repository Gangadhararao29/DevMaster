import { apiFetch, ApiError } from './client';
import { getSessionToken } from './sessionToken';
import type {
  CommandApprovalDetails,
  LaunchActionRequest,
  LaunchActionResult,
  MasterFolderResponse,
  ProjectDiscoveryResult,
  ProjectRootDiscoveryResponse,
  RepositoryReadmeResponse,
  RepositoryScanResult,
  RunOutputLine,
  RunSummary,
  StartRunRequest,
  ToolInfo
} from '../types/actions';
import type { ProblemDetails } from '../types/system';

interface ActionProblemDetails extends ProblemDetails {
  requiresProductionConfirmation?: boolean;
}

interface RunProblemDetails extends ProblemDetails {
  requiresApproval?: boolean;
  approvalHash?: string;
  executable?: string;
  arguments?: string[];
  workingDirectory?: string;
  commandDisplay?: string;
}

export async function getTools(): Promise<ToolInfo[]> {
  return apiFetch<ToolInfo[]>('/api/tools');
}

export async function executeAction(
  action: string,
  payload: LaunchActionRequest
): Promise<{ result?: LaunchActionResult; requiresProductionConfirmation?: boolean; message?: string }> {
  const headers = new Headers({ 'Content-Type': 'application/json' });
  const token = getSessionToken();
  if (token) headers.set('X-DevCompass-Token', token);

  const response = await fetch(`/api/actions/${encodeURIComponent(action)}`, {
    method: 'POST',
    headers,
    body: JSON.stringify(payload),
    cache: 'no-store'
  });

  if (response.ok) {
    return { result: (await response.json()) as LaunchActionResult };
  }

  let problem: ActionProblemDetails = {};
  try {
    problem = (await response.json()) as ActionProblemDetails;
  } catch {
    // Ignore parse error.
  }

  if (response.status === 409 && problem.requiresProductionConfirmation) {
    return {
      requiresProductionConfirmation: true,
      message: problem.detail ?? 'Confirm production action.'
    };
  }

  throw new ApiError(
    response.status,
    problem.title ?? 'Action failed',
    problem.detail ?? `HTTP ${response.status}`
  );
}

export async function scanRepository(repositoryId: string): Promise<RepositoryScanResult> {
  return apiFetch<RepositoryScanResult>(`/api/repositories/${encodeURIComponent(repositoryId)}/scan`, {
    method: 'POST'
  });
}

export async function getRepositoryReadme(
  repositoryId: string,
  relativePath?: string
): Promise<RepositoryReadmeResponse> {
  const query = relativePath ? `?path=${encodeURIComponent(relativePath)}` : '';
  return apiFetch<RepositoryReadmeResponse>(`/api/repositories/${encodeURIComponent(repositoryId)}/readme${query}`);
}

export async function getRepositoryReadmeAssetDataUrl(
  repositoryId: string,
  relativePath: string
): Promise<string> {
  const headers = new Headers();
  const token = getSessionToken();
  if (token) headers.set('X-DevCompass-Token', token);

  const response = await fetch(
    `/api/repositories/${encodeURIComponent(repositoryId)}/readme-asset?path=${encodeURIComponent(relativePath)}`,
    { headers, cache: 'no-store' }
  );

  if (!response.ok) {
    throw new ApiError(response.status, 'Asset load failed', `HTTP ${response.status}`);
  }

  const blob = await response.blob();
  return await new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => {
      if (typeof reader.result === 'string') {
        resolve(reader.result);
      } else {
        reject(new Error('Failed to encode asset preview.'));
      }
    };
    reader.onerror = () => reject(new Error('Failed to read image asset.'));
    reader.readAsDataURL(blob);
  });
}

export async function discoverProjectRoot(
  rootPath: string,
  appName?: string,
  createApplication = false,
  includeFolders = true,
  expectedRevision?: number
): Promise<ProjectRootDiscoveryResponse> {
  return apiFetch<ProjectRootDiscoveryResponse>('/api/discovery/project-root', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      rootPath,
      appName: appName ?? null,
      createApplication,
      includeFolders,
      expectedRevision: expectedRevision ?? null
    })
  });
}

export async function rediscoverProject(applicationId: string): Promise<ProjectDiscoveryResult> {
  return apiFetch<ProjectDiscoveryResult>(`/api/applications/${encodeURIComponent(applicationId)}/rediscover`, {
    method: 'POST'
  });
}

export async function scanMasterFolder(
  masterFolderPath: string,
  appName?: string,
  createApplication = false,
  expectedRevision?: number
): Promise<MasterFolderResponse> {
  return apiFetch<MasterFolderResponse>('/api/discovery/master-folder', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      masterFolderPath,
      appName: appName ?? null,
      createApplication,
      expectedRevision: expectedRevision ?? null
    })
  });
}

export async function listRuns(): Promise<RunSummary[]> {
  return apiFetch<RunSummary[]>('/api/runs');
}

export async function startRun(
  request: StartRunRequest
): Promise<{ run?: RunSummary; approvalRequired?: CommandApprovalDetails }> {
  const headers = new Headers({ 'Content-Type': 'application/json' });
  const token = getSessionToken();
  if (token) headers.set('X-DevCompass-Token', token);

  const response = await fetch('/api/runs', {
    method: 'POST',
    headers,
    body: JSON.stringify(request),
    cache: 'no-store'
  });

  if (response.ok) {
    return { run: (await response.json()) as RunSummary };
  }

  let problem: RunProblemDetails = {};
  try {
    problem = (await response.json()) as RunProblemDetails;
  } catch {
    // Ignore parse error.
  }

  if (response.status === 409 && problem.requiresApproval) {
    return {
      approvalRequired: {
        approvalHash: problem.approvalHash ?? '',
        executable: problem.executable ?? '',
        arguments: problem.arguments ?? [],
        workingDirectory: problem.workingDirectory ?? '',
        commandDisplay: problem.commandDisplay ?? '',
        request
      }
    };
  }

  throw new ApiError(
    response.status,
    problem.title ?? 'Cannot start run',
    problem.detail ?? `HTTP ${response.status}`
  );
}

export async function stopRun(runId: string): Promise<RunSummary> {
  return apiFetch<RunSummary>(`/api/runs/${encodeURIComponent(runId)}`, {
    method: 'DELETE'
  });
}

// Section 9: GET /api/runs/{id}/output is read with fetch so X-DevCompass-Token is sent.
export async function streamRunOutput(
  runId: string,
  onLine: (line: RunOutputLine) => void,
  onStatus: (summary: RunSummary) => void,
  signal: AbortSignal
): Promise<void> {
  const headers = new Headers();
  const token = getSessionToken();
  if (token) headers.set('X-DevCompass-Token', token);

  const response = await fetch(`/api/runs/${encodeURIComponent(runId)}/output`, {
    headers,
    cache: 'no-store',
    signal
  });

  if (!response.ok || !response.body) {
    throw new ApiError(response.status, 'Stream failed', `HTTP ${response.status}`);
  }

  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = '';
  let currentEvent = 'message';
  let dataLines: string[] = [];

  function dispatchEvent(): void {
    if (dataLines.length === 0) return;
    const payloadText = dataLines.join('\n');
    dataLines = [];
    try {
      const parsed = JSON.parse(payloadText) as unknown;
      if (currentEvent === 'line') {
        onLine(parsed as RunOutputLine);
      } else if (currentEvent === 'status') {
        onStatus(parsed as RunSummary);
      }
    } catch {
      // Ignore malformed SSE frames.
    }
    currentEvent = 'message';
  }

  while (true) {
    const { done, value } = await reader.read();
    if (done) break;

    buffer += decoder.decode(value, { stream: true });
    let newlineIdx = buffer.indexOf('\n');
    while (newlineIdx >= 0) {
      const rawLine = buffer.slice(0, newlineIdx).replace(/\r$/, '');
      buffer = buffer.slice(newlineIdx + 1);

      if (rawLine === '') {
        dispatchEvent();
      } else if (rawLine.startsWith('event:')) {
        currentEvent = rawLine.slice(6).trim();
      } else if (rawLine.startsWith('data:')) {
        dataLines.push(rawLine.slice(5).trim());
      }

      newlineIdx = buffer.indexOf('\n');
    }
  }

  dispatchEvent();
}
