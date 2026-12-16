import type {
  DependencyAnalysisReport,
  DependencyExecutionPlan,
  DependencyExecutionStreamEvent,
  DetectionResult,
  DevelopmentProfile,
  EnvironmentHealthReport,
  PathDiagnosticFinding,
  PlanAction,
  ProfileValidationReport,
  ProjectAnalysisReport,
  RemediationPlan,
  ToolDefinition,
} from '../DevDoctor.Core/index.ts';
import type {
  ExecutionStreamEvent,
  InstallationHistoryEntry,
  PackageAvailabilityResult,
  ScanHistoryEntry,
  VersionFeedSnapshot,
} from '../DevDoctor.Infrastructure/index.ts';

export interface ScanResponse {
  readonly scannedAt: string;
  readonly platform: string;
  readonly detections: DetectionResult[];
  readonly pathFindings: PathDiagnosticFinding[];
  readonly health?: EnvironmentHealthReport;
  readonly feeds: VersionFeedSnapshot;
}

export interface ProjectCheckResponse {
  readonly report: ProjectAnalysisReport;
  readonly plan: RemediationPlan;
  readonly detections: DetectionResult[];
}

export interface ProfileCheckResponse {
  readonly report: ProfileValidationReport;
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

  runScan(refreshFeeds = false, refreshScan = false): Promise<ScanResponse> {
    const params = new URLSearchParams();
    if (refreshFeeds) params.set('refreshFeeds', '1');
    if (refreshScan) params.set('refresh', '1');
    const qs = params.toString();
    return this.requestJson(`/api/scan${qs ? `?${qs}` : ''}`);
  }

  checkProject(folderPath: string): Promise<ProjectCheckResponse> {
    return this.requestJson('/api/check', {
      method: 'POST',
      body: JSON.stringify({folderPath}),
    });
  }

  analyzeDependencies(
    folderPath: string,
    options?: {offline?: boolean; refreshMetadata?: boolean},
  ): Promise<{report: DependencyAnalysisReport; executionPlan: DependencyExecutionPlan}> {
    return this.requestJson('/api/dependencies/analyze', {
      method: 'POST',
      body: JSON.stringify({
        folderPath,
        offline: options?.offline ?? false,
        refreshMetadata: options?.refreshMetadata ?? false,
      }),
    });
  }

  getProfiles(): Promise<{profiles: DevelopmentProfile[]}> {
    return this.requestJson('/api/profiles');
  }

  saveProfile(profile: DevelopmentProfile): Promise<{profile: DevelopmentProfile}> {
    return this.requestJson('/api/profiles', {
      method: 'POST',
      body: JSON.stringify(profile),
    });
  }

  checkProfile(profileId: string): Promise<ProfileCheckResponse> {
    return this.requestJson(`/api/profiles/${encodeURIComponent(profileId)}/check`, {
      method: 'POST',
    });
  }

  checkPackageAvailability(
    toolId: string,
    version?: string,
  ): Promise<PackageAvailabilityResult> {
    const qs = version ? `?version=${encodeURIComponent(version)}` : '';
    return this.requestJson(`/api/packages/${encodeURIComponent(toolId)}/availability${qs}`);
  }

  createToolInstallPlan(
    toolId: string,
    options?: {targetVersion?: string; actionKind?: 'install' | 'update'},
  ): Promise<{plan: RemediationPlan}> {
    return this.requestJson('/api/plans/tool', {
      method: 'POST',
      body: JSON.stringify({toolId, ...options}),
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

  async executeDependencyAction(
    planId: string,
    actionId: string,
    onEvent: (event: DependencyExecutionStreamEvent) => void,
  ): Promise<void> {
    const headers = new Headers();
    if (this.token) {
      headers.set('Authorization', `Bearer ${this.token}`);
    }
    headers.set('Content-Type', 'application/json');

    const response = await fetch(
      `/api/dependencies/plans/${encodeURIComponent(planId)}/actions/${encodeURIComponent(actionId)}/execute`,
      {
        method: 'POST',
        headers,
        body: JSON.stringify({userApproved: true}),
      },
    );

    if (!response.ok || !response.body) {
      const errData = (await response.json().catch(() => ({}))) as {error?: string};
      throw new Error(errData.error ?? `Dependency update failed (${response.status})`);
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
        onEvent(JSON.parse(jsonStr) as DependencyExecutionStreamEvent);
      }
    }
  }

  cancelPlanAction(planId: string, actionId: string): Promise<{cancelled: boolean}> {
    return this.requestJson(
      `/api/plans/${encodeURIComponent(planId)}/actions/${encodeURIComponent(actionId)}/cancel`,
      {method: 'POST'},
    );
  }

  retryPlanAction(
    planId: string,
    actionId: string,
  ): Promise<{planId: string; action: PlanAction; plan: RemediationPlan}> {
    return this.requestJson(
      `/api/plans/${encodeURIComponent(planId)}/actions/${encodeURIComponent(actionId)}/retry`,
      {method: 'POST'},
    );
  }

  getHistory(limit = 25): Promise<{entries: ScanHistoryEntry[]}> {
    return this.requestJson(`/api/history?limit=${limit}`);
  }

  getInstallations(limit = 25): Promise<{entries: InstallationHistoryEntry[]}> {
    return this.requestJson(`/api/installations?limit=${limit}`);
  }

  exportWinGet(): Promise<ExportFileResponse> {
    return this.requestJson('/api/export/winget');
  }

  exportManifest(): Promise<ExportFileResponse> {
    return this.requestJson('/api/export/manifest');
  }

  exportReport(format: 'json' | 'markdown'): Promise<ExportFileResponse> {
    return this.requestJson(`/api/export/report?format=${format}`);
  }
}
