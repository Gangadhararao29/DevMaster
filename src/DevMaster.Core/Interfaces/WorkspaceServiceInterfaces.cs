using System.Threading.Channels;
using DevMaster.Core.Models;

namespace DevMaster.Core.Interfaces;

public interface ILaunchToolDetector
{
    Task<IReadOnlyList<LaunchToolStatus>> DetectToolsAsync(CancellationToken cancellationToken = default);
    Task<string?> ResolveExecutableAsync(string toolId, CancellationToken cancellationToken = default);
    Task<GlobalJsonRollForwardDiagnostic?> CheckGlobalJsonAsync(string rootPath, CancellationToken cancellationToken = default);
}

public interface IProjectDiscoveryService
{
    Task<DiscoverySuggestion> DiscoverAsync(string rootPath, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DiscoveredProject>> DiscoverRunnableProjectsAsync(
        string rootPath,
        string? subPath = null,
        CancellationToken cancellationToken = default);
}

public interface IRepositoryReadmeService
{
    Task<ReadmeResult> GetRepositoryReadmeAsync(
        string projectId,
        string repositoryId,
        CancellationToken cancellationToken = default);

    Task<ReadmeAssetResult> GetReadmeAssetAsync(
        string projectId,
        string repositoryId,
        string relativePath,
        CancellationToken cancellationToken = default);
}

public interface ILaunchService
{
    Task<LaunchActionResult> ExecuteAsync(
        string action,
        LaunchActionRequest request,
        CancellationToken cancellationToken = default);
}

public interface IRunCommandBuilder
{
    Task<RunCommandPreparationResult> PrepareRepositoryCommandAsync(
        string projectId,
        string repositoryId,
        string commandId,
        bool saveApproval = false,
        CancellationToken cancellationToken = default);

    Task<RunCommandPreparationResult> PrepareRunnableProjectAsync(
        string projectId,
        string projectFilePath,
        string? scriptName,
        bool saveApproval = false,
        CancellationToken cancellationToken = default);

    Task<RunCommandPreparationResult> PrepareCustomCommandAsync(
        CommandApprovalContext context,
        bool saveApproval = false,
        CancellationToken cancellationToken = default);
}

public interface IRunManager : IRunTracker, IAsyncDisposable, IDisposable
{
    IReadOnlyList<RunSnapshot> ListRuns();
    RunSnapshot? GetRun(string runId);
    Task<RunSnapshot> StartRunAsync(StartRunRequest request, CancellationToken cancellationToken = default);
    Task<RunSnapshot> StopRunAsync(string runId, CancellationToken cancellationToken = default);
    ChannelReader<RunStreamEvent> Subscribe();
    event EventHandler<RunStreamEvent>? RunEventReceived;
}

public interface ISampleProjectService
{
    Task<SampleProjectCreateResult> CreateSampleProjectAsync(
        string? targetRootDirectory = null,
        CancellationToken cancellationToken = default);
}

public interface IDiagnosticsService
{
    Task<DiagnosticsSummary> GetDiagnosticsAsync(CancellationToken cancellationToken = default);
    Task<string> FormatDiagnosticsMarkdownAsync(CancellationToken cancellationToken = default);
}
