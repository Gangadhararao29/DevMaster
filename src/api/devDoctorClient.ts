import type {
  DetectionResult,
  PathDiagnosticFinding,
  ProjectAnalysisReport,
  RemediationPlan,
  ToolDefinition,
} from '../DevDoctor.Core/index.ts';
import type {
  ExecutionStreamEvent,
  ScanHistoryEntry,
  VersionFeedSnapshot,
} from '../DevDoctor.Infrastructure/index.ts';

export interface ScanResponse {
  readonly scannedAt: string;
  readonly platform: string;
  readonly detections: DetectionResult[];
  readonly pathFindings: PathDiagnosticFinding[];
  readonly feeds: VersionFeedSnapshot;
}

export interface ProjectCheckResponse {
  readonly report: ProjectAnalysisReport;
  readonly plan: RemediationPlan;
  readonly detections: DetectionResult[];
}

export interface ExportFileResponse {
  readonly filename: string;
  readonly content: string;
}

function readSessionTokenFromDom(): string {
  const meta = document.querySelector('meta[name="devdoctor-session"]');
  return meta?.getAttribute('content')?.trim() ?? '';
}

export class DevDoctorApiClient {
  private readonly token: string;

  constructor(token: string = readSessionTokenFromDom()) {
    this.token = token;
  }

  private async requestJson<T>(url: string, init?: RequestInit): Promise<T> {
    const headers = new Headers(init?.headers);
    if (this.token) {
      headers.set('Authorization', `Bearer ${this.token}`);
    }
    if (init?.body && !headers.has('Content-Type')) {
      headers.set('Content-Type', 'application/json');
    }

    const response = await fetch(url, {
      ...init,
      headers,
    });

    const data = (await response.json().catch(() => ({}))) as {error?: string};
    if (!response.ok) {
      throw new Error(data.error ?? `Request failed (${response.status})`);
    }
    return data as T;
  }

  getHealth(): Promise<{ok: boolean; platform: string; defaultProjectPath: string | null}> {
    return this.requestJson('/api/health');
  }

  getCatalogue(): Promise<{tools: ToolDefinition[]}> {
    return this.requestJson('/api/catalogue');
  }

  runScan(refreshFeeds = false): Promise<ScanResponse> {
    const query = refreshFeeds ? '?refreshFeeds=1' : '';
    return this.requestJson(`/api/scan${query}`);
  }

  checkProject(folderPath: string): Promise<ProjectCheckResponse> {
    return this.requestJson('/api/check', {
      method: 'POST',
      body: JSON.stringify({folderPath}),
    });
  }

  createToolInstallPlan(toolId: string): Promise<{plan: RemediationPlan}> {
    return this.requestJson('/api/plans/tool', {
      method: 'POST',
      body: JSON.stringify({toolId}),
    });
  }

  async executePlanAction(
    planId: string,
    actionId: string,
    onEvent: (event: ExecutionStreamEvent) => void,
  ): Promise<void> {
    const headers = new Headers();
    if (this.token) {
      headers.set('Authorization', `Bearer ${this.token}`);
    }

    const response = await fetch(
      `/api/plans/${encodeURIComponent(planId)}/actions/${encodeURIComponent(actionId)}/execute`,
      {
        method: 'POST',
        headers,
      },
    );

    if (!response.ok || !response.body) {
      const errData = (await response.json().catch(() => ({}))) as {error?: string};
      throw new Error(errData.error ?? `Execution failed (${response.status})`);
    }

    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    let buffer = '';

    while (true) {
      const {done, value} = await reader.read();
      if (done) {
        break;
      }
      buffer += decoder.decode(value, {stream: true});

      const chunks = buffer.split('\n\n');
      buffer = chunks.pop() ?? '';

      for (const chunk of chunks) {
        const line = chunk
          .split('\n')
          .find((l) => l.startsWith('data: '));
        if (!line) continue;
        const jsonStr = line.slice('data: '.length).trim();
        if (!jsonStr) continue;
        onEvent(JSON.parse(jsonStr) as ExecutionStreamEvent);
      }
    }
  }

  getHistory(limit = 25): Promise<{entries: ScanHistoryEntry[]}> {
    return this.requestJson(`/api/history?limit=${limit}`);
  }

  exportWinGet(): Promise<ExportFileResponse> {
    return this.requestJson('/api/export/winget');
  }

  exportManifest(): Promise<ExportFileResponse> {
    return this.requestJson('/api/export/manifest');
  }
}
