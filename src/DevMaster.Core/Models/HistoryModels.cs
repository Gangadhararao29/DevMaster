namespace DevMaster.Core.Models;

public sealed record ScanHistoryEntry(
    string Id,
    string ScannedAt,
    string Kind,
    string? ProjectPath,
    string? ProjectName,
    bool? Ready,
    string Summary,
    string PayloadJson,
    string? ProjectId = null,
    long? DurationMs = null);

public sealed record InstallationHistoryEntry(
    string Id,
    string ExecutedAt,
    string PlanId,
    string ActionId,
    string ToolId,
    string PackageId,
    string TargetVersion,
    string Status,
    string Summary,
    string LogsJson);

public sealed record CommandApprovalRecord(
    string ApprovalKey,
    string FingerprintSha256,
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    string ApprovedAt);

public sealed record LegacyImportReport(
    bool Succeeded,
    string SourceKind,
    string SourcePath,
    int ProjectsImported,
    int ProjectsUpdated,
    int RepositoriesImported,
    int FoldersImported,
    int EnvironmentsImported,
    int ResourcesImported,
    int ToolOverridesImported,
    int RepoOverridesImported,
    int HistoryEntriesImported,
    int InstallationsImported,
    int ProfilesImported,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors);

public sealed record DatabaseBackupInfo(
    string FileName,
    string FullPath,
    long SizeBytes,
    string CreatedAt);

public sealed record BackupVerificationResult(
    bool IsValid,
    int SchemaVersion,
    string Summary,
    string? Error = null);
