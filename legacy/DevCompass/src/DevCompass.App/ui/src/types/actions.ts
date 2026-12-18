import type { AppConfig, ApplicationRecord } from './config';

export interface ToolInfo {
  id: string;
  displayName: string;
  available: boolean;
  resolvedPath: string | null;
  version: string | null;
  overridePath: string | null;
  note: string | null;
}

export interface GlobalJsonCheckResult {
  hasGlobalJson: boolean;
  globalJsonPath: string | null;
  requiredSdkVersion: string | null;
  dotNetAvailable: boolean;
  isSatisfied: boolean;
  installedSdks: string[];
  message: string | null;
}

export interface DiscoveredProject {
  kind:
    | 'solution'
    | 'aspnetCore'
    | 'aspnetCoreMvc'
    | 'dotnetWorker'
    | 'dotnetConsole'
    | 'dotnetLibrary'
    | 'dotnetTest'
    | 'dotnetFrameworkMvc'
    | 'dotnetFramework'
    | 'dotnetProject'
    | 'packageJson'
    | 'sqlProject'
    | string;
  name: string;
  filePath: string;
  directoryPath: string;
  packageManager: string | null;
  scripts: string[];
  canRun: boolean;
  note: string | null;
}

export interface RepositoryScanResult {
  rootPath: string;
  projects: DiscoveredProject[];
  dotNetCheck: GlobalJsonCheckResult;
  nodeTool: ToolInfo;
}

export interface MasterFolderScanResult {
  masterFolderPath: string;
  suggestedAppName: string;
  backendPath: string;
  frontendPath: string;
  sqlPath: string;
  projects: DiscoveredProject[];
}

export interface DiscoveredRepository {
  name: string;
  localPath: string;
  relativePath: string;
  hasGit: boolean;
  gitHubUrl: string;
  defaultBranch: string;
  suggestedType: string;
  suggestedIde: string;
  projects: DiscoveredProject[];
}

export interface DiscoveredFolder {
  name: string;
  localPath: string;
  relativePath: string;
  kind: string;
}

export interface ProjectDiscoveryResult {
  rootPath: string;
  suggestedProjectName: string;
  repositories: DiscoveredRepository[];
  folders: DiscoveredFolder[];
}

export interface ProjectRootDiscoveryResponse {
  discovery: ProjectDiscoveryResult;
  createdConfig: AppConfig | null;
  application: ApplicationRecord | null;
}

export interface MasterFolderResponse {
  scan: MasterFolderScanResult;
  createdConfig: AppConfig | null;
  application?: ApplicationRecord;
}

export interface LaunchActionRequest {
  applicationId: string;
  environmentId?: string;
  resourceId?: string;
  repositoryId?: string;
  folderId?: string;
  projectPath?: string;
  linkType?: string;
  confirmProduction?: boolean;
}

export interface LaunchActionResult {
  launched: boolean;
  message: string;
  serverNameToCopy: string | null;
  remoteConnectionEstablished?: boolean;
  requiresManualCompletion?: boolean;
  targetHost?: string | null;
  nextSteps?: string | null;
}

export interface StartRunRequest {
  applicationId: string;
  repositoryId: string;
  commandId?: string;
  projectPath?: string;
  scriptName?: string;
  approve?: boolean;
}

export interface RunSummary {
  id: string;
  label: string;
  applicationId: string;
  applicationName: string;
  repositoryId: string;
  repositoryName: string;
  executable: string;
  arguments: string[];
  workingDirectory: string;
  status: 'running' | 'stopped' | 'failed' | string;
  exitCode: number | null;
  startedAtUtc: string;
  endedAtUtc: string | null;
  lineCount: number;
}

export interface RunOutputLine {
  sequence: number;
  timestampUtc: string;
  stream: 'stdout' | 'stderr' | 'system' | string;
  text: string;
}

export interface RepositoryReadmeResponse {
  repositoryId: string;
  repositoryName: string;
  fileName: string;
  relativePath: string;
  sizeBytes: number;
  lastModifiedUtc: string;
  isEmpty: boolean;
  content: string;
}

export interface CommandApprovalDetails {
  approvalHash: string;
  executable: string;
  arguments: string[];
  workingDirectory: string;
  commandDisplay: string;
  request: StartRunRequest;
}
