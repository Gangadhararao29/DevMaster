import { apiFetch, ApiError } from './client';
import { getSessionToken } from './sessionToken';
import type {
  AppConfig,
  ApplicationRecord,
  BackupEntry,
  ConfigLoadResult,
  DiagnosticsSnapshot,
  ImportPreviewResult,
  UserState
} from '../types/config';
import type { ProblemDetails } from '../types/system';

export async function getConfig(): Promise<ConfigLoadResult> {
  return apiFetch<ConfigLoadResult>('/api/config');
}

export async function createApplication(
  expectedRevision: number,
  application: ApplicationRecord
): Promise<AppConfig> {
  return apiFetch<AppConfig>('/api/applications', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ expectedRevision, application })
  });
}

export async function updateApplication(
  id: string,
  expectedRevision: number,
  application: ApplicationRecord
): Promise<AppConfig> {
  return apiFetch<AppConfig>(`/api/applications/${encodeURIComponent(id)}`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ expectedRevision, application })
  });
}

export async function deleteApplication(id: string, expectedRevision: number): Promise<AppConfig> {
  return apiFetch<AppConfig>(
    `/api/applications/${encodeURIComponent(id)}?expectedRevision=${encodeURIComponent(String(expectedRevision))}`,
    { method: 'DELETE' }
  );
}

export async function getState(): Promise<UserState> {
  return apiFetch<UserState>('/api/state');
}

export async function saveState(state: UserState): Promise<UserState> {
  return apiFetch<UserState>('/api/state', {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(state)
  });
}

export async function pickFolder(initialPath?: string): Promise<{ cancelled: boolean; path: string | null }> {
  return apiFetch<{ cancelled: boolean; path: string | null }>('/api/dialogs/folder', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ initialPath: initialPath ?? null })
  });
}

export async function getBackups(): Promise<BackupEntry[]> {
  return apiFetch<BackupEntry[]>('/api/backups');
}

export async function recoverBackup(backupFileName?: string): Promise<AppConfig> {
  return apiFetch<AppConfig>('/api/config/recover', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ backupFileName: backupFileName ?? null })
  });
}

export async function previewImport(rawJson: string, merge = false): Promise<ImportPreviewResult> {
  return apiFetch<ImportPreviewResult>('/api/import', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ rawJson, apply: false, merge })
  });
}

export async function applyImport(
  rawJson: string,
  expectedRevision?: number,
  merge = false
): Promise<AppConfig> {
  return apiFetch<AppConfig>('/api/import', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ rawJson, apply: true, expectedRevision: expectedRevision ?? null, merge })
  });
}

export async function getDiagnostics(): Promise<DiagnosticsSnapshot> {
  return apiFetch<DiagnosticsSnapshot>('/api/diagnostics');
}

export async function downloadExport(): Promise<void> {
  const headers = new Headers();
  const token = getSessionToken();
  if (token) {
    headers.set('X-DevCompass-Token', token);
  }

  const response = await fetch('/api/export', { headers, cache: 'no-store' });
  if (!response.ok) {
    let detail = `HTTP ${response.status}`;
    try {
      const problem = (await response.json()) as ProblemDetails;
      if (problem.detail) detail = problem.detail;
    } catch {
      // Ignore parse error.
    }
    throw new ApiError(response.status, response.statusText || 'Export failed', detail);
  }

  const blob = await response.blob();
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = 'devcompass-config.json';
  document.body.appendChild(link);
  link.click();
  document.body.removeChild(link);
  URL.revokeObjectURL(url);
}
