using DevMaster.Core.Models;

namespace DevMaster.Core.Interfaces;

public sealed class DomainConflictException : Exception
{
    public DomainConflictException(string message) : base(message) { }
}

public sealed class DomainValidationException : Exception
{
    public IReadOnlyList<string> Errors { get; }

    public DomainValidationException(IReadOnlyList<string> errors)
        : base(string.Join(" ", errors))
    {
        Errors = errors;
    }
}

public sealed class DomainNotFoundException : Exception
{
    public DomainNotFoundException(string message) : base(message) { }
}

public interface IDevMasterStore
{
    // Projects & Nested Entities
    Task<IReadOnlyList<ProjectRecord>> ListProjectsAsync(CancellationToken cancellationToken = default);
    Task<ProjectRecord?> GetProjectAsync(string projectId, CancellationToken cancellationToken = default);
    Task<ProjectRecord> CreateProjectAsync(ProjectRecord project, CancellationToken cancellationToken = default);
    Task<ProjectRecord> UpdateProjectAsync(ProjectRecord project, int expectedRevision, CancellationToken cancellationToken = default);
    Task DeleteProjectAsync(string projectId, int expectedRevision, CancellationToken cancellationToken = default);
    Task SetProjectFavouriteAsync(string projectId, bool isFavourite, CancellationToken cancellationToken = default);
    Task TouchProjectOpenedAsync(string projectId, CancellationToken cancellationToken = default);

    // Overrides & Approvals
    Task<IReadOnlyDictionary<string, string>> GetToolPathOverridesAsync(CancellationToken cancellationToken = default);
    Task SetToolPathOverrideAsync(string toolId, string? executablePath, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, string>> GetRepositoryPathOverridesAsync(CancellationToken cancellationToken = default);
    Task SetRepositoryPathOverrideAsync(string repositoryId, string? localPath, CancellationToken cancellationToken = default);
    Task<CommandApprovalRecord?> GetCommandApprovalAsync(string approvalKey, CancellationToken cancellationToken = default);
    Task SaveCommandApprovalAsync(CommandApprovalRecord approval, CancellationToken cancellationToken = default);
    Task ClearCommandApprovalsAsync(CancellationToken cancellationToken = default);

    // Profiles
    Task<IReadOnlyList<DevelopmentProfile>> ListCustomProfilesAsync(CancellationToken cancellationToken = default);
    Task SaveCustomProfileAsync(DevelopmentProfile profile, CancellationToken cancellationToken = default);
    Task DeleteCustomProfileAsync(string profileId, CancellationToken cancellationToken = default);

    // History
    Task InsertScanHistoryAsync(ScanHistoryEntry entry, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ScanHistoryEntry>> ListScanHistoryAsync(int limit = 50, string? kindFilter = null, CancellationToken cancellationToken = default);
    Task InsertInstallationHistoryAsync(InstallationHistoryEntry entry, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InstallationHistoryEntry>> ListInstallationHistoryAsync(int limit = 50, CancellationToken cancellationToken = default);

    // Caches & Settings
    Task<(string PayloadJson, string FetchedAt)?> GetFeedCacheAsync(string toolId, CancellationToken cancellationToken = default);
    Task SaveFeedCacheAsync(string toolId, string payloadJson, string fetchedAt, CancellationToken cancellationToken = default);
    Task<(string PayloadJson, string FetchedAt)?> GetPackageMetadataCacheAsync(string cacheKey, CancellationToken cancellationToken = default);
    Task SavePackageMetadataCacheAsync(string cacheKey, string ecosystem, string packageName, string payloadJson, string fetchedAt, CancellationToken cancellationToken = default);
    Task<string?> GetAppSettingAsync(string key, CancellationToken cancellationToken = default);
    Task SaveAppSettingAsync(string key, string valueJson, CancellationToken cancellationToken = default);

    // Tool Definitions & Detections Cache
    Task SaveToolDetectionsAsync(IReadOnlyList<DetectionResult> detections, string scannedAt, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DetectionResult>> GetLatestToolDetectionsAsync(CancellationToken cancellationToken = default);

    // Remediation Plans
    Task SaveRemediationPlanAsync(RemediationPlan plan, string planKind, CancellationToken cancellationToken = default);
    Task UpdateRemediationActionAsync(string planId, PlanAction action, CancellationToken cancellationToken = default);

    // Transactional execution
    Task RunInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default) => action(cancellationToken);

    // Full reset
    Task ResetAllDataAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    Task ResetAllDataAsync(int retentionCount, CancellationToken cancellationToken = default) => ResetAllDataAsync(cancellationToken);

    // Database Backup & Restore
    Task<string?> CreateBackupAsync(string reason = "manual", int retentionCount = 10, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);
    Task<IReadOnlyList<DatabaseBackupInfo>> ListBackupsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DatabaseBackupInfo>>([]);
    Task<BackupVerificationResult> VerifyBackupAsync(string backupFilePath, CancellationToken cancellationToken = default) =>
        Task.FromResult(new BackupVerificationResult(false, 0, "Backup verification not supported.", "Not supported"));
    Task RestoreFromBackupAsync(string backupFilePath, int retentionCount = 10, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

public interface IConfigTransferService
{
    Task<ImportPreviewResult> PreviewImportAsync(string rawJson, bool merge = false, CancellationToken cancellationToken = default);
    Task<ConfigImportReport> ApplyImportAsync(string rawJson, bool merge = false, CancellationToken cancellationToken = default);
    Task<ConfigImportReport> ApplyImportAsync(string rawJson, bool merge, int retentionCount, CancellationToken cancellationToken = default);
    Task<string> ExportSanitizedConfigJsonAsync(CancellationToken cancellationToken = default);
}
