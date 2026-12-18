export interface CommandRecord {
  id: string;
  label: string;
  executable: string;
  arguments: string[];
  workingDirectory: string;
}

export type RepoType =
  | ''
  | 'ui'
  | 'api'
  | 'database'
  | 'worker'
  | 'shared-library'
  | 'other'
  | 'backend'
  | 'frontend'
  | 'sql'
  | 'shared';
export type RepoIde = '' | 'visualStudio' | 'vsCode' | 'ssms' | 'none';
export type ResourceKind = 'url' | 'sql' | 'server' | 'folder' | 'cloud' | 'other';

export interface ProjectFolderRecord {
  id: string;
  name: string;
  localPath: string;
  kind: string;
  notes: string;
}

export interface RepositoryRecord {
  id: string;
  name: string;
  type: RepoType | string;
  gitHubUrl: string;
  defaultBranch: string;
  localPath: string;
  ide: RepoIde | string;
  commands: CommandRecord[];
}

export interface ResourceRecord {
  id: string;
  kind: ResourceKind | string;
  label: string;
  fields: Record<string, string>;
  notes: string;
}

export interface EnvironmentRecord {
  id: string;
  name: string;
  order: number;
  isProduction: boolean;
  resources: ResourceRecord[];
}

export interface ApplicationRecord {
  id: string;
  name: string;
  description: string;
  tags: string[];
  notes: string;
  rootPath: string;
  repositories: RepositoryRecord[];
  folders: ProjectFolderRecord[];
  environments: EnvironmentRecord[];
}

export interface AppConfig {
  schemaVersion: number;
  revision: number;
  applications: ApplicationRecord[];
}

export interface BackupEntry {
  fileName: string;
  createdAtUtc: string;
  sizeBytes: number;
}

export interface ConfigLoadResult {
  isCorrupt: boolean;
  corruptError: string | null;
  config: AppConfig | null;
  backups: BackupEntry[];
}

export interface UserState {
  favourites: string[];
  recentApplicationIds: string[];
  lastSelectedApplicationId: string | null;
  lastSelectedEnvironmentByApp: Record<string, string>;
  theme: 'light' | 'dark';
  toolPaths: Record<string, string>;
  localRepositoryPathOverrides: Record<string, string>;
  commandApprovals: Record<string, string>;
}

export interface ImportPreviewResult {
  isValid: boolean;
  errors: string[];
  warnings: string[];
  addedApplications: string[];
  updatedApplications: string[];
  unchangedCount: number;
  normalizedConfig: AppConfig | null;
}

export interface DiagnosticsSnapshot {
  appVersion: string;
  milestone: string;
  runtimeDescription: string;
  osDescription: string;
  port: number | null;
  dataDirectory: string;
  logsDirectory: string;
  backupsDirectory: string;
  configExists: boolean;
  configIsCorrupt: boolean;
  configRevision: number | null;
  applicationCount: number;
  backupCount: number;
  activeRunCount: number;
  latestLogFile: string | null;
  recentLogLines: string[];
}

export interface GitHubLinks {
  repo: string;
  pullRequests: string;
  branch: string;
  actions: string;
}

export const RESOURCE_FIELD_TEMPLATES: Record<ResourceKind, string[]> = {
  url: ['url', 'role'],
  sql: ['server', 'instance', 'port', 'database', 'auth'],
  server: ['host', 'siteName', 'appPool', 'physicalPath'],
  folder: ['path', 'component', 'repositoryId'],
  cloud: ['provider', 'projectOrSubscription', 'resourceName', 'portalUrl'],
  other: ['key', 'value']
};

export function isSafeHttpUrl(value: string | undefined | null): boolean {
  if (!value) return false;
  try {
    const parsed = new URL(value.trim());
    return parsed.protocol === 'http:' || parsed.protocol === 'https:';
  } catch {
    return false;
  }
}

export function buildGitHubLinks(gitHubUrl: string, defaultBranch: string): GitHubLinks | null {
  if (!isSafeHttpUrl(gitHubUrl)) return null;

  const trimmed = gitHubUrl.trim().replace(/\/+$/, '').replace(/\.git$/i, '');
  const branch = encodeURIComponent((defaultBranch || 'main').trim() || 'main');

  return {
    repo: trimmed,
    pullRequests: `${trimmed}/pulls`,
    branch: `${trimmed}/tree/${branch}`,
    actions: `${trimmed}/actions`
  };
}

export function createGuid(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
    const r = Math.floor(Math.random() * 16);
    const v = c === 'x' ? r : (r & 0x3) | 0x8;
    return v.toString(16);
  });
}

export function isWindowsAbsolutePath(value: string): boolean {
  const trimmed = value.trim().replace(/^"|"$/g, '');
  return /^[A-Za-z]:[\\/]/.test(trimmed) || /^\\\\[^\\]/.test(trimmed);
}

export function resolvePathUnderRoot(rootPath: string, candidatePath: string): string {
  const root = rootPath.trim().replace(/^"|"$/g, '').replace(/[\\/]+$/, '');
  const cand = candidatePath.trim().replace(/^"|"$/g, '');
  if (!root || !cand) return cand;
  if (isWindowsAbsolutePath(cand)) return cand.replace(/[\\/]+$/, '');
  const rel = cand.replace(/^[.\\/]+/, '').replace(/\//g, '\\');
  return rel ? `${root}\\${rel}` : root;
}

export function isCandidateInsideRoot(rootPath: string, candidatePath: string): boolean {
  const root = rootPath.trim().replace(/^"|"$/g, '').replace(/\//g, '\\').replace(/\\+$/, '');
  const cand = candidatePath.trim().replace(/^"|"$/g, '').replace(/\//g, '\\');
  if (!root) return true;
  if (!cand) return false;

  // Partial rooted paths like "C:foo" or "\foo"
  if ((/^[A-Za-z]:/.test(cand) && !/^[A-Za-z]:\\/.test(cand)) || (cand.startsWith('\\') && !cand.startsWith('\\\\'))) {
    return false;
  }

  const normalizeSegments = (baseSegments: string[], relSegments: string[]): string[] | null => {
    const stack = [...baseSegments];
    for (const seg of relSegments) {
      if (!seg || seg === '.') continue;
      if (seg === '..') {
        if (stack.length <= baseSegments.length) return null;
        stack.pop();
      } else {
        stack.push(seg);
      }
    }
    return stack;
  };

  if (isWindowsAbsolutePath(cand)) {
    const cleanCand = cand.replace(/\\+$/, '');
    if (cleanCand.split('\\').includes('..')) {
      // Canonicalize segments
      const parts = cleanCand.split('\\').filter(Boolean);
      const resolved: string[] = [];
      for (const p of parts) {
        if (p === '.') continue;
        if (p === '..') {
          if (resolved.length <= 1) return false;
          resolved.pop();
        } else {
          resolved.push(p);
        }
      }
      const rebuilt = resolved.join('\\').toLowerCase();
      const lowerRoot = root.toLowerCase();
      return rebuilt === lowerRoot || rebuilt.startsWith(`${lowerRoot}\\`);
    }
    const lowerCand = cleanCand.toLowerCase();
    const lowerRoot = root.toLowerCase();
    return lowerCand === lowerRoot || lowerCand.startsWith(`${lowerRoot}\\`);
  }

  const rootParts = root.split('\\').filter(Boolean);
  const relParts = cand.split('\\');
  const resolved = normalizeSegments(rootParts, relParts);
  return resolved !== null;
}
