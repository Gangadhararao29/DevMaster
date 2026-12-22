using DevMaster.Core.Models;

namespace DevMaster.Core.Interfaces;

public enum ExportFormat
{
    Json,
    Markdown,
    WingetDsc,
    TeamManifest
}

public sealed record ScanDiffItem(
    string ToolId,
    string DisplayName,
    string ChangeKind,
    string? BaselineVersion,
    string? TargetVersion,
    DetectionStatus BaselineStatus,
    DetectionStatus TargetStatus,
    string Summary);

public sealed record ScanComparisonReport(
    string BaselineScanId,
    string TargetScanId,
    string BaselineScannedAt,
    string TargetScannedAt,
    IReadOnlyList<ScanDiffItem> Changes,
    int AddedCount,
    int RemovedCount,
    int ChangedCount);

public sealed record SystemScanBundle(
    string ScannedAt,
    IReadOnlyList<DetectionResult> Tools,
    IReadOnlyList<PathDiagnosticFinding> PathFindings,
    EnvironmentHealthReport Health,
    VersionFeedSnapshot? Feeds,
    bool FromCache);

public interface IToolCatalogue
{
    IReadOnlyList<ToolDefinition> GetAllTools();
    ToolDefinition? FindById(string toolId);
}

public interface IToolScanner
{
    Task<SystemScanBundle> ScanAllAsync(bool forceRefresh = false, bool offline = false, CancellationToken cancellationToken = default);
    Task<DetectionResult?> ScanToolAsync(string toolId, CancellationToken cancellationToken = default);
    IReadOnlyList<PathDiagnosticFinding> DiagnosePaths(
        IReadOnlyList<DetectionResult> detections,
        IReadOnlyList<string>? userPathEntries = null,
        IReadOnlyList<string>? machinePathEntries = null);
}

public interface IEnvironmentHealthService
{
    Task<EnvironmentHealthReport> EvaluateAsync(
        IReadOnlyList<DetectionResult> detections,
        IReadOnlyList<PathDiagnosticFinding> pathFindings,
        CancellationToken cancellationToken = default);
}

public interface IVersionFeedService
{
    Task<VersionFeedSnapshot> GetFeedsAsync(
        bool forceRefresh = false,
        bool offline = false,
        CancellationToken cancellationToken = default);
}

public interface IProjectAnalyzer
{
    Task<ProjectAnalysisReport> AnalyzeAsync(
        string projectPath,
        IReadOnlyList<DetectionResult> detections,
        CancellationToken cancellationToken = default);
}

public interface IPackageMetadataService
{
    Task<PackageMetadata> GetMetadataAsync(
        Ecosystem ecosystem,
        string packageName,
        bool offline = false,
        CancellationToken cancellationToken = default);
}

public interface IManifestDependencyParser
{
    Task<ProjectDependencyContext> ParseAsync(
        string projectPath,
        CancellationToken cancellationToken = default);
}

public interface ISecurityAuditService
{
    Task<SecurityAuditOutcome> AuditAsync(
        ProjectDependencyContext context,
        IReadOnlyList<NormalizedDependency> dependencies,
        bool offline,
        CancellationToken cancellationToken = default);
}

public interface IProjectDependencyAnalyzer
{
    Task<DependencyAnalysisReport> AnalyzeAsync(
        string projectPath,
        bool offline = false,
        CancellationToken cancellationToken = default);
}

public interface IDependencyExecutionService
{
    DependencyExecutionPlan BuildPlan(
        DependencyAnalysisReport report,
        IReadOnlyList<string>? selectedRecommendationIds = null);

    Task<DependencyExecutionAction> ExecuteActionAsync(
        DependencyExecutionAction action,
        bool approved,
        CancellationToken cancellationToken = default);

    Task<DependencyExecutionAction> ExecuteActionAsync(
        DependencyExecutionPlan plan,
        DependencyExecutionAction action,
        bool approved,
        CancellationToken cancellationToken = default);
}

public interface IPlanGenerator
{
    RemediationPlan CreatePlan(
        ProjectAnalysisReport report,
        string? planId = null);

    RemediationPlan CreateToolInstallPlan(
        string toolId,
        string reason,
        string? targetVersion = null,
        string actionKind = "install");
}

public interface IWinGetActionExecutor
{
    Task<PackageAvailabilityResult> CheckAvailabilityAsync(
        string winGetPackageId,
        CancellationToken cancellationToken = default);

    Task<PlanAction> ExecuteActionAsync(
        PlanAction action,
        bool approved,
        CancellationToken cancellationToken = default);
}

public interface IDevelopmentProfileService
{
    Task<IReadOnlyList<DevelopmentProfile>> ListAllProfilesAsync(CancellationToken cancellationToken = default);
    Task SaveCustomProfileAsync(DevelopmentProfile profile, CancellationToken cancellationToken = default);
    Task DeleteCustomProfileAsync(string profileId, CancellationToken cancellationToken = default);
    ProfileValidationReport ValidateProfile(
        DevelopmentProfile profile,
        IReadOnlyList<DetectionResult> detections);
}

public interface IManifestExporter
{
    string Export(
        ExportFormat format,
        IReadOnlyList<DetectionResult> detections,
        EnvironmentHealthReport? health = null,
        ProjectAnalysisReport? project = null,
        DependencyAnalysisReport? dependencies = null,
        DevelopmentProfile? profile = null);
}

public interface IScanComparisonService
{
    ScanComparisonReport Compare(ScanHistoryEntry baseline, ScanHistoryEntry target);
}

public sealed record WorkstationScanSnapshot(
    SystemScanBundle Bundle,
    WorkstationScanMetrics Metrics,
    bool IsRestoredFromHistory);

/// <summary>
/// Unified application service for executing, evaluating, persisting, and restoring workstation scans.
/// </summary>
public interface IWorkstationScanService
{
    Task<WorkstationScanSnapshot> ScanAndPersistAsync(
        bool forceRefresh = false,
        bool offline = false,
        CancellationToken cancellationToken = default);

    Task<WorkstationScanSnapshot?> GetLatestPersistedScanAsync(
        CancellationToken cancellationToken = default);

    WorkstationScanMetrics ComputeMetrics(IReadOnlyList<DetectionResult> tools);
}

public interface IVersionCatalogProvider
{
    bool SupportsTool(string toolId);
    Task<VersionCatalogSnapshot> GetCatalogAsync(
        string toolId,
        bool forceRefresh = false,
        bool offline = false,
        CancellationToken cancellationToken = default);
}

public interface IDiagnosticCommandService
{
    IReadOnlyList<DiagnosticCommandDefinition> GetCommandsForTool(string toolId, ToolDefinition? toolDefinition = null);
    Task<DiagnosticCommandResult> ExecuteAsync(
        DiagnosticCommandDefinition command,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default);
}
