using System.Text.Json.Serialization;

namespace DevMaster.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RequirementStatus
{
    Satisfied,
    Mismatch,
    Missing,
    Unknown
}

public sealed record ProjectRequirement(
    string Id,
    string ToolId,
    string DisplayName,
    string SourceFile,
    string RequiredExpression,
    string RequiredKind,
    string? RollForward = null,
    bool AllowPrerelease = true,
    string? Explanation = null,
    string? SuggestedResolution = null);

public sealed record RequirementCheckRow(
    ProjectRequirement Requirement,
    DetectionStatus ToolStatus,
    string? InstalledVersion,
    string? MatchingPath,
    RequirementStatus Status,
    string Summary,
    string Explanation,
    string? SuggestedResolution = null);

public sealed record ProjectAnalysisReport(
    string ProjectPath,
    string ProjectName,
    string AnalyzedAt,
    IReadOnlyList<string> DetectedFiles,
    IReadOnlyList<string> Technologies,
    IReadOnlyList<ProjectRequirement> Requirements,
    IReadOnlyList<RequirementCheckRow> Checks,
    bool Ready,
    IReadOnlyList<string> Warnings);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Ecosystem
{
    NodeJs,
    DotNet
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PackageManagerKind
{
    Npm,
    Pnpm,
    Yarn,
    NuGet,
    Unknown
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DependencyScope
{
    Production,
    Development,
    Unknown
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DependencyClassification
{
    Direct,
    Transitive
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UpdateKind
{
    UpToDate,
    Patch,
    Minor,
    Major,
    Prerelease,
    Unknown
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CompatibilityStatus
{
    Compatible,
    Incompatible,
    Unknown
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DependencyStatus
{
    UpToDate,
    Outdated,
    Deprecated,
    MissingLockfile,
    Unknown
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MetadataSource
{
    Live,
    CacheStale,
    Unavailable
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VulnerabilitySeverity
{
    Critical,
    High,
    Moderate,
    Low,
    Unknown
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VulnerabilityAuditStatus
{
    Clean,
    VulnerabilitiesFound,
    ScanUnavailable,
    IncompleteAnalysis,
    SkippedOffline
}

public sealed record ParsedManifestDependency(
    Ecosystem Ecosystem,
    PackageManagerKind PackageManager,
    string Name,
    string? DeclaredVersion,
    DependencyScope Scope,
    string SourceManifest,
    string? ManifestDir = null,
    string? WorkspaceRootDir = null,
    bool CentrallyManaged = false,
    IReadOnlyList<string>? TargetFrameworks = null,
    bool Conditional = false,
    string? UnresolvedVersionExpression = null,
    string? NodeEngineConstraint = null);

public sealed record ParsedLockfileEntry(
    Ecosystem Ecosystem,
    string Name,
    string ResolvedVersion,
    DependencyClassification Classification,
    DependencyScope Scope,
    string LockfilePath,
    PackageManagerKind? PackageManager = null,
    string? LockfileDir = null,
    string? WorkspaceDir = null,
    string? RequestedVersion = null,
    IReadOnlyList<string>? RequestedVersions = null,
    IReadOnlyList<string>? ParentPackages = null);

public sealed record PackageVersionDetail(
    string? Deprecated = null,
    string? EnginesNode = null,
    IReadOnlyList<string>? TargetFrameworks = null);

public sealed record PackageMetadata(
    Ecosystem Ecosystem,
    string Name,
    string? LatestStableVersion,
    string? LatestPrereleaseVersion,
    IReadOnlyList<string> Versions,
    string? DeprecatedMessage,
    IReadOnlyDictionary<string, PackageVersionDetail>? VersionDetails,
    MetadataSource Source,
    bool IsStale,
    string? FetchedAt,
    string? Error = null);

public sealed record NormalizedDependency(
    string Id,
    string Name,
    Ecosystem Ecosystem,
    PackageManagerKind PackageManager,
    string? DeclaredVersion,
    string? ResolvedVersion,
    string? LatestStableVersion,
    string? LatestPrereleaseVersion,
    string? LatestCompatibleVersion,
    DependencyClassification Classification,
    DependencyScope Scope,
    string SourceManifest,
    string? LockfilePath,
    bool CentrallyManaged,
    UpdateKind UpdateKind,
    CompatibilityStatus Compatibility,
    string CompatibilityReason,
    string? DeprecatedMessage,
    DependencyStatus Status,
    MetadataSource MetadataSource,
    bool IsStale,
    IReadOnlyList<string> ParentPackages);

public sealed record VulnerabilityFinding(
    string Id,
    IReadOnlyList<string> AdvisoryIds,
    string Title,
    VulnerabilitySeverity Severity,
    Ecosystem Ecosystem,
    string PackageName,
    string? AffectedVersion,
    string VulnerableRange,
    string? PatchedVersion,
    DependencyClassification Classification,
    string Source,
    string? AdvisoryUrl,
    string ScannedAt,
    string? DependencyId = null,
    string? SourceManifest = null,
    PackageManagerKind? PackageManager = null);

public sealed record DependencyRecommendation(
    string Id,
    string PackageName,
    Ecosystem Ecosystem,
    string Category,
    string Severity,
    string? CurrentVersion,
    string? RecommendedVersion,
    string Explanation,
    string Command,
    PackageManagerKind PackageManager,
    string ExpectedImpact,
    string? BreakingChangeWarning,
    string Source,
    bool RequiresUserApproval = true,
    string? DependencyId = null,
    string? SourceManifest = null,
    string? WorkingDirectory = null);

public sealed record NodeAuditScope(
    string DirectoryRel,
    PackageManagerKind PackageManager,
    bool HasLockfile,
    string? LockfilePath);

public sealed record DotnetAuditTarget(
    string Target,
    IReadOnlyList<string> CoveredManifests);

public sealed record ProjectDependencyContext(
    string ProjectPath,
    string ProjectName,
    IReadOnlyList<PackageManagerKind> PackageManagers,
    IReadOnlyList<string> DetectedManifests,
    IReadOnlyList<string> DetectedLockfiles,
    IReadOnlyList<string> MissingLockfiles,
    string? NodeEngineConstraint,
    IReadOnlyDictionary<string, string> NodeEngineConstraintsByDir,
    IReadOnlyList<string> DotnetTargetFrameworks,
    IReadOnlyList<ParsedManifestDependency> ManifestDependencies,
    IReadOnlyList<ParsedLockfileEntry> LockfileEntries,
    IReadOnlyList<NodeAuditScope> NodeAuditScopes,
    IReadOnlyList<DotnetAuditTarget> DotnetAuditTargets,
    IReadOnlyList<string> Warnings);

public sealed record DependencyAnalysisSummary(
    int Total,
    int Direct,
    int Transitive,
    int Outdated,
    int UpToDate,
    int MajorUpdates,
    int MinorUpdates,
    int PatchUpdates,
    int Deprecated,
    int CompatibleUpdates,
    int UnknownCompatibility,
    int VulnerabilitiesTotal,
    int CriticalOrHighVulnerabilities);

public sealed record DependencyAnalysisReport(
    string ProjectPath,
    string ProjectName,
    string AnalyzedAt,
    bool Offline,
    IReadOnlyList<PackageManagerKind> PackageManagers,
    IReadOnlyList<string> DetectedManifests,
    IReadOnlyList<string> DetectedLockfiles,
    IReadOnlyList<string> MissingLockfiles,
    IReadOnlyList<NormalizedDependency> Dependencies,
    IReadOnlyList<VulnerabilityFinding> Vulnerabilities,
    VulnerabilityAuditStatus AuditStatus,
    string AuditSummary,
    string? AuditTimestamp,
    IReadOnlyList<string> AuditSources,
    IReadOnlyList<DependencyRecommendation> Recommendations,
    IReadOnlyList<string> Warnings,
    DependencyAnalysisSummary Summary);

public sealed class DependencyExecutionAction
{
    public required string ActionId { get; init; }
    public string? PlanId { get; init; }
    public string? PlanExpiresAt { get; init; }
    public required string RecommendationId { get; init; }
    public required string PackageName { get; init; }
    public Ecosystem Ecosystem { get; init; }
    public PackageManagerKind PackageManager { get; init; }
    public required string Category { get; init; }
    public string? CurrentVersion { get; init; }
    public string? TargetVersion { get; init; }
    public string? SourceManifest { get; init; }
    public required string WorkingDirectory { get; init; }
    public string? Executable { get; init; }
    public IReadOnlyList<string> Args { get; init; } = [];
    public required string DisplayCommand { get; init; }
    public bool CanAutoExecute { get; init; }
    public string? ReasonUnavailable { get; init; }
    public string? BreakingChangeWarning { get; init; }
    public bool RequiresUserApproval { get; init; } = true;
    public string Status { get; set; } = "pending";
    public List<string> Logs { get; set; } = [];
}

public sealed record DependencyExecutionPlan(
    string PlanId,
    string ProjectPath,
    string CreatedAt,
    string ExpiresAt,
    IReadOnlyList<DependencyExecutionAction> Actions);

public sealed record SecurityAuditOutcome(
    VulnerabilityAuditStatus Status,
    string Summary,
    IReadOnlyList<VulnerabilityFinding> Findings,
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> Warnings);
