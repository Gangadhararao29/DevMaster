namespace DevMaster.Core.Models;

public sealed record DiscoveredFolder(
    string Id,
    string Name,
    string RelativePath,
    string LocalPath,
    string Kind);

public sealed record DiscoveredRepo(
    string Id,
    string Name,
    string Type,
    string GitHubUrl,
    string DefaultBranch,
    string LocalPath,
    string SuggestedIde);

public sealed record DiscoveredProject(
    string Kind,
    string Name,
    string FilePath,
    string DirectoryPath,
    string? PackageManager,
    IReadOnlyList<string> Scripts,
    bool CanRun,
    string? Note);

public sealed record DiscoverySuggestion(
    string RootPath,
    string SuggestedName,
    bool RootIsGitRepo,
    IReadOnlyList<DiscoveredFolder> Folders,
    IReadOnlyList<DiscoveredRepo> Repositories,
    IReadOnlyList<DiscoveredProject> RunnableProjects,
    IReadOnlyList<string> Warnings);

public enum ReadmeErrorKind
{
    None,
    NotFound,
    NotConfigured,
    AccessDenied,
    InvalidRoot,
    PathEscape,
    TooLarge,
    IoError
}

public sealed record ReadmeResult(
    bool Found,
    string? FileName,
    string? RelativePath,
    string? Content,
    ReadmeErrorKind ErrorKind,
    string? Message);

public sealed record ReadmeAssetResult(
    bool Found,
    string? ResolvedPath,
    string? MimeType,
    byte[]? Bytes,
    ReadmeErrorKind ErrorKind,
    string? Message);

public sealed record LaunchToolStatus(
    string Id,
    string DisplayName,
    bool IsInstalled,
    string? ResolvedPath,
    string? ConfiguredOverridePath,
    string? Version,
    string Source,
    bool IsRequiredByAnyProject = false);

public sealed record GlobalJsonRollForwardDiagnostic(
    string FilePath,
    string? SdkVersion,
    string? RollForward,
    string Message,
    bool NeedsAttention);

public sealed record LaunchActionRequest(
    string ProjectId,
    string? EnvironmentId = null,
    string? ResourceId = null,
    string? RepositoryId = null,
    string? FolderId = null,
    string? Ide = null,
    string? Branch = null,
    bool ConfirmedProduction = false);

public sealed record LaunchActionResult(
    bool Succeeded,
    bool RequiresProductionConfirmation,
    string Message,
    string? LaunchedTarget = null);

public enum RunStatus
{
    Starting,
    Running,
    Stopping,
    Exited,
    Failed
}

public sealed record RunOutputLine(
    long Sequence,
    DateTimeOffset TimestampUtc,
    bool IsError,
    string Text);

public sealed record RunSnapshot(
    string RunId,
    string ProjectId,
    string? RepositoryId,
    string Label,
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    string DisplayCommand,
    RunStatus Status,
    int? ProcessId,
    int? ExitCode,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? EndedAtUtc,
    string? FailureReason,
    IReadOnlyList<RunOutputLine> OutputLines);

public sealed record RunStreamEvent(
    string EventType,
    string RunId,
    RunStatus? Status = null,
    RunOutputLine? Line = null,
    int? ExitCode = null,
    string? FailureReason = null);

public sealed record CommandApprovalContext(
    string Scope,
    string ProjectId,
    string? RepositoryId,
    string? CommandId,
    string Label,
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    string DisplayCommand);

public sealed record RunCommandPreparationResult(
    bool IsValid,
    bool RequiresApproval,
    string? ApprovalKey,
    string? CommandHash,
    string Label,
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    string DisplayCommand,
    string? Error = null);

public sealed record StartRunRequest(
    string ProjectId,
    string? RepositoryId,
    string Label,
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    string DisplayCommand,
    string ApprovalKey);

public sealed record DiagnosticsSummary(
    string AppVersion,
    string RuntimeDescription,
    string OsDescription,
    string DataDirectory,
    string DatabasePath,
    string LogsDirectory,
    string BackupsDirectory,
    int ProjectCount,
    int ScanHistoryCount,
    int InstallHistoryCount,
    int ActiveRunCount,
    string? LatestLogFile,
    IReadOnlyList<string> RecentLogLines,
    IReadOnlyList<LaunchToolStatus> LaunchTools,
    IReadOnlyList<LogFileInfo> LogFiles);

public sealed record LogFileInfo(
    string FileName,
    string FullPath,
    long SizeBytes,
    DateTimeOffset LastWriteTime,
    int LineCount,
    int TraceCount,
    int DebugCount,
    int InformationCount,
    int WarningCount,
    int ErrorCount,
    int FatalCount);

public sealed record SampleProjectCreateResult(
    ProjectRecord Project,
    bool CreatedOnDisk,
    string Message);
