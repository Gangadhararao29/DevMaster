using System.Text.Json.Serialization;

namespace DevMaster.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DetectorKind
{
    Generic,
    DotNet,
    NodeJs
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InstallStrategy
{
    WinGet,
    NpmGlobal,
    Manual
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DetectionStatus
{
    Installed,
    Missing,
    Unknown,
    Unhealthy,
    Conflict
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DetectedVersionKind
{
    Sdk,
    Runtime,
    Cli
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RuntimeHealthState
{
    Healthy,
    Degraded,
    Unhealthy,
    Unknown
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HealthState
{
    Healthy,
    Degraded,
    Unhealthy,
    Unknown
}

public sealed record ToolDefinition
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public string Category { get; init; } = "Other";
    public IReadOnlyList<string> Executables { get; init; } = [];
    public IReadOnlyList<string> VersionArgs { get; init; } = [];
    public string ParsePattern { get; init; } = string.Empty;
    public IReadOnlyList<string> KnownInstallLocations { get; init; } = [];
    public string WinGetPackageId { get; init; } = string.Empty;
    public string? NpmPackageName { get; init; }
    public DetectorKind DetectorKind { get; init; } = DetectorKind.Generic;
    public InstallStrategy? InstallStrategy { get; init; }
    public IReadOnlyList<string>? InstallArgs { get; init; }
    public string? StoreAliasErrorPattern { get; init; }
    public bool IsTrackableInSystemDoctor { get; init; } = true;
}

public sealed record DetectedVersion(
    string Version,
    string Path,
    bool IsActive,
    DetectedVersionKind Kind,
    string? RuntimeName = null,
    string? Source = null,
    string? VersionManager = null,
    string? InstallSource = null,
    string? Architecture = null);

public sealed record PathResolutionSummary(
    bool OnPath,
    string? ResolvedPath,
    IReadOnlyList<string> ShadowedPaths);

public sealed record DetectionResult(
    string ToolId,
    string DisplayName,
    DetectionStatus Status,
    IReadOnlyList<DetectedVersion> Versions,
    string? ActiveVersion,
    string? ActivePath,
    string DetectionMethod,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> InstallPaths,
    string? VersionManager = null,
    string? InstallSource = null,
    string? Architecture = null,
    RuntimeHealthState RuntimeHealth = RuntimeHealthState.Unknown,
    PathResolutionSummary? PathResolution = null,
    string Category = "Other",
    string? OverridePath = null);

public sealed record PathDiagnosticFinding(
    string Severity,
    string Code,
    string ToolId,
    string Message);

public sealed record HealthDiagnosticDetail(
    string IssueType,
    string Location,
    string? AffectedTool,
    string Explanation,
    string RecommendedAction,
    string? ToolId = null);

public sealed record HealthCheckItem(
    string Id,
    string Category,
    string Title,
    HealthState Status,
    string Summary,
    string? Details = null,
    string? ToolId = null,
    IReadOnlyList<HealthDiagnosticDetail>? DiagnosticDetails = null);

public sealed record EnvironmentHealthReport(
    string CheckedAt,
    HealthState OverallStatus,
    string Summary,
    IReadOnlyList<HealthCheckItem> Checks);

public sealed record ToolReleaseInfo(
    string ToolId,
    string? LatestVersion,
    string? LtsVersion,
    string? LtsLabel,
    string Source,
    bool IsStale,
    string? FetchedAt,
    string? Error = null);

public sealed record VersionFeedSnapshot(
    ToolReleaseInfo DotNet,
    ToolReleaseInfo NodeJs);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VersionChannel
{
    Stable,
    Lts,
    Preview,
    Deprecated
}

public sealed record VersionCatalogEntry(
    string Version,
    VersionChannel Channel,
    bool IsSupported,
    string? ReleaseDate = null,
    string? Notes = null);

public sealed record VersionCatalogSnapshot(
    string ToolId,
    IReadOnlyList<VersionCatalogEntry> AvailableVersions,
    string? LatestStableVersion,
    string? LatestLtsVersion,
    string? LatestPrereleaseVersion,
    string? RecommendedVersion,
    string Source,
    string? RetrievedAt,
    bool IsStale,
    string? Error = null);

/// <summary>
/// Consistent, non-overlapping workstation tool summary metrics.
/// Conflicting or unhealthy tools are never counted as healthy installations.
/// </summary>
public sealed record WorkstationScanMetrics(
    int TotalTools,
    int DetectedCount,
    int HealthyCount,
    int MissingCount,
    int ConflictCount,
    int UnhealthyCount,
    int UnknownCount)
{
    /// <summary>
    /// Installed tools that require attention (PATH conflicts or unhealthy/broken installations).
    /// </summary>
    public int AttentionCount => ConflictCount + UnhealthyCount;

    /// <summary>
    /// All tools needing action (missing, conflicting, or unhealthy).
    /// </summary>
    public int IssueCount => MissingCount + ConflictCount + UnhealthyCount;
}
