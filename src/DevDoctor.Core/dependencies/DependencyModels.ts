export type Ecosystem = 'nodejs' | 'dotnet';

export type PackageManagerKind = 'npm' | 'pnpm' | 'yarn' | 'nuget' | 'unknown';

export type DependencyScope = 'production' | 'development' | 'unknown';

export type DependencyClassification = 'direct' | 'transitive';

export type UpdateKind =
  | 'up-to-date'
  | 'patch'
  | 'minor'
  | 'major'
  | 'prerelease'
  | 'unknown';

export type CompatibilityStatus = 'compatible' | 'incompatible' | 'unknown';

export type DependencyStatus =
  | 'up-to-date'
  | 'outdated'
  | 'deprecated'
  | 'missing-lockfile'
  | 'unknown';

export type MetadataSource = 'live' | 'cache-stale' | 'unavailable';

export interface ParsedManifestDependency {
  readonly ecosystem: Ecosystem;
  readonly packageManager: PackageManagerKind;
  readonly name: string;
  readonly declaredVersion: string | null;
  readonly scope: DependencyScope;
  readonly sourceManifest: string;
  readonly manifestDir?: string;
  readonly workspaceRootDir?: string;
  readonly centrallyManaged?: boolean;
  readonly targetFrameworks?: readonly string[];
  readonly conditional?: boolean;
  readonly unresolvedVersionExpression?: string | null;
  readonly nodeEngineConstraint?: string | null;
}

export interface ParsedLockfileEntry {
  readonly ecosystem: Ecosystem;
  readonly packageManager?: PackageManagerKind;
  readonly name: string;
  readonly resolvedVersion: string;
  readonly classification: DependencyClassification;
  readonly scope: DependencyScope;
  readonly lockfilePath: string;
  readonly lockfileDir?: string;
  readonly workspaceDir?: string;
  readonly requestedVersion?: string | null;
  readonly requestedVersions?: readonly string[];
  readonly parentPackages?: readonly string[];
}

export interface PackageVersionDetail {
  readonly deprecated?: string | null;
  readonly enginesNode?: string | null;
  readonly targetFrameworks?: readonly string[];
}

export interface PackageMetadata {
  readonly ecosystem: Ecosystem;
  readonly name: string;
  readonly latestStableVersion: string | null;
  readonly latestPrereleaseVersion: string | null;
  readonly versions: readonly string[];
  readonly deprecatedMessage: string | null;
  readonly versionDetails?: Readonly<Record<string, PackageVersionDetail>>;
  readonly source: MetadataSource;
  readonly isStale: boolean;
  readonly fetchedAt: string | null;
  readonly error?: string;
}

export interface NormalizedDependency {
  readonly id: string;
  readonly name: string;
  readonly ecosystem: Ecosystem;
  readonly packageManager: PackageManagerKind;
  readonly declaredVersion: string | null;
  readonly resolvedVersion: string | null;
  readonly latestStableVersion: string | null;
  readonly latestPrereleaseVersion: string | null;
  readonly latestCompatibleVersion: string | null;
  readonly classification: DependencyClassification;
  readonly scope: DependencyScope;
  readonly sourceManifest: string;
  readonly lockfilePath: string | null;
  readonly centrallyManaged?: boolean;
  readonly updateKind: UpdateKind;
  readonly compatibility: CompatibilityStatus;
  readonly compatibilityReason: string;
  readonly deprecatedMessage: string | null;
  readonly status: DependencyStatus;
  readonly metadataSource: MetadataSource;
  readonly isStale: boolean;
  readonly parentPackages: readonly string[];
}

export type VulnerabilitySeverity =
  | 'critical'
  | 'high'
  | 'moderate'
  | 'low'
  | 'unknown';

export type VulnerabilityAuditStatus =
  | 'clean'
  | 'vulnerabilities-found'
  | 'scan-unavailable'
  | 'incomplete-analysis';

export interface VulnerabilityFinding {
  readonly id: string;
  readonly advisoryIds: readonly string[];
  readonly title: string;
  readonly severity: VulnerabilitySeverity;
  readonly ecosystem: Ecosystem;
  readonly packageName: string;
  readonly affectedVersion: string | null;
  readonly vulnerableRange: string;
  readonly patchedVersion: string | null;
  readonly classification: DependencyClassification;
  readonly source: string;
  readonly advisoryUrl: string | null;
  readonly scannedAt: string;
  readonly dependencyId?: string;
  readonly sourceManifest?: string;
  readonly packageManager?: PackageManagerKind;
}

export interface DependencyRecommendation {
  readonly id: string;
  readonly packageName: string;
  readonly ecosystem: Ecosystem;
  readonly category: 'security' | 'outdated' | 'deprecated' | 'lockfile';
  readonly severity: 'critical' | 'high' | 'warning' | 'info';
  readonly currentVersion: string | null;
  readonly recommendedVersion: string | null;
  readonly explanation: string;
  readonly command: string;
  readonly packageManager: PackageManagerKind;
  readonly expectedImpact: string;
  readonly breakingChangeWarning: string | null;
  readonly source: string;
  readonly requiresUserApproval: true;
  readonly dependencyId?: string;
  readonly sourceManifest?: string;
  readonly workingDirectory?: string;
}

export interface NodeAuditScope {
  readonly directoryRel: string;
  readonly packageManager: PackageManagerKind;
  readonly hasLockfile: boolean;
  readonly lockfilePath: string | null;
}

export interface DotnetAuditTarget {
  readonly target: string;
  readonly coveredManifests: readonly string[];
}

export interface ProjectDependencyContext {
  readonly projectPath: string;
  readonly projectName: string;
  readonly packageManagers: readonly PackageManagerKind[];
  readonly detectedManifests: readonly string[];
  readonly detectedLockfiles: readonly string[];
  readonly missingLockfiles: readonly string[];
  readonly nodeEngineConstraint: string | null;
  readonly nodeEngineConstraintsByDir?: Readonly<Record<string, string>>;
  readonly dotnetTargetFrameworks: readonly string[];
  readonly manifestDependencies: readonly ParsedManifestDependency[];
  readonly lockfileEntries: readonly ParsedLockfileEntry[];
  readonly nodeAuditScopes?: readonly NodeAuditScope[];
  readonly dotnetAuditTargets?: readonly DotnetAuditTarget[];
  readonly warnings: readonly string[];
}

export interface DependencyAnalysisSummary {
  readonly total: number;
  readonly direct: number;
  readonly transitive: number;
  readonly outdated: number;
  readonly upToDate: number;
  readonly majorUpdates: number;
  readonly minorUpdates: number;
  readonly patchUpdates: number;
  readonly deprecated: number;
  readonly compatibleUpdates: number;
  readonly unknownCompatibility: number;
  readonly vulnerabilitiesTotal: number;
  readonly criticalOrHighVulnerabilities: number;
}

export interface DependencyAnalysisReport {
  readonly projectPath: string;
  readonly projectName: string;
  readonly analyzedAt: string;
  readonly offline: boolean;
  readonly packageManagers: readonly PackageManagerKind[];
  readonly detectedManifests: readonly string[];
  readonly detectedLockfiles: readonly string[];
  readonly missingLockfiles: readonly string[];
  readonly dependencies: readonly NormalizedDependency[];
  readonly vulnerabilities: readonly VulnerabilityFinding[];
  readonly auditStatus: VulnerabilityAuditStatus;
  readonly auditSummary: string;
  readonly auditTimestamp: string | null;
  readonly auditSources: readonly string[];
  readonly recommendations: readonly DependencyRecommendation[];
  readonly warnings: readonly string[];
  readonly summary: DependencyAnalysisSummary;
}

export interface DependencyExecutionAction {
  readonly actionId: string;
  readonly recommendationId: string;
  readonly packageName: string;
  readonly ecosystem: Ecosystem;
  readonly packageManager: PackageManagerKind;
  readonly category: DependencyRecommendation['category'];
  readonly currentVersion: string | null;
  readonly targetVersion: string | null;
  readonly sourceManifest: string | null;
  readonly workingDirectory: string;
  readonly executable: string | null;
  readonly args: readonly string[];
  readonly displayCommand: string;
  readonly canAutoExecute: boolean;
  readonly reasonUnavailable: string | null;
  readonly breakingChangeWarning: string | null;
  readonly requiresUserApproval: true;
  status: 'pending' | 'running' | 'verifying' | 'verified' | 'failed' | 'inconclusive';
  logs: string[];
}

export interface DependencyExecutionPlan {
  readonly planId: string;
  readonly projectPath: string;
  readonly createdAt: string;
  readonly expiresAt: string;
  readonly actions: DependencyExecutionAction[];
}

export interface DependencyExecutionStreamEvent {
  readonly type: 'progress' | 'log' | 'verifying' | 'complete';
  readonly actionId: string;
  readonly recommendationId: string;
  readonly packageName: string;
  readonly message: string;
  readonly status?: DependencyExecutionAction['status'];
  readonly updatedReport?: DependencyAnalysisReport;
  readonly updatedPlan?: DependencyExecutionPlan;
}
