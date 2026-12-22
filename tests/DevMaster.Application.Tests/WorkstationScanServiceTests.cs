using DevMaster.Application.Analysis;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;

namespace DevMaster.Application.Tests;

public sealed class WorkstationScanServiceTests
{
    [Fact]
    public void ComputeMetrics_DoesNotCountConflictOrUnhealthyAsHealthy()
    {
        var sut = new WorkstationScanService(new StubScanner([]), new StubHealthService(), new InMemoryStore());
        var tools = new List<DetectionResult>
        {
            MakeTool("dotnet", DetectionStatus.Installed),
            MakeTool("node", DetectionStatus.Conflict),
            MakeTool("python", DetectionStatus.Unhealthy),
            MakeTool("git", DetectionStatus.Missing),
            MakeTool("docker", DetectionStatus.Unknown)
        };

        var metrics = sut.ComputeMetrics(tools);

        Assert.Equal(5, metrics.TotalTools);
        Assert.Equal(1, metrics.HealthyCount);
        Assert.Equal(1, metrics.ConflictCount);
        Assert.Equal(1, metrics.UnhealthyCount);
        Assert.Equal(1, metrics.MissingCount);
        Assert.Equal(1, metrics.UnknownCount);
        Assert.Equal(3, metrics.DetectedCount);
        Assert.Equal(2, metrics.AttentionCount);
        Assert.Equal(3, metrics.IssueCount);
    }

    [Fact]
    public async Task ScanAndPersistAsync_PersistsAndRestoresLatestWorkstationHealth()
    {
        var store = new InMemoryStore();
        var tools = new List<DetectionResult>
        {
            MakeTool("dotnet", DetectionStatus.Installed),
            MakeTool("node", DetectionStatus.Conflict)
        };
        var health = new EnvironmentHealthReport(
            CheckedAt: "2026-12-22T00:00:00Z",
            OverallStatus: HealthState.Degraded,
            Summary: "1 PATH conflict detected",
            Checks: []);
        var bundle = new SystemScanBundle(
            ScannedAt: "2026-12-22T00:00:00Z",
            Tools: tools,
            PathFindings: [],
            Health: health,
            Feeds: null,
            FromCache: false);

        var sut = new WorkstationScanService(new StubScanner([bundle]), new StubHealthService(), store);
        var fresh = await sut.ScanAndPersistAsync(forceRefresh: true, offline: false);

        Assert.False(fresh.IsRestoredFromHistory);
        Assert.Equal(HealthState.Degraded, fresh.Bundle.Health.OverallStatus);
        Assert.Equal(1, fresh.Metrics.HealthyCount);
        Assert.Equal(1, fresh.Metrics.ConflictCount);

        var restored = await sut.GetLatestPersistedScanAsync();
        Assert.NotNull(restored);
        Assert.True(restored!.IsRestoredFromHistory);
        Assert.True(restored.Bundle.FromCache);
        Assert.Equal(HealthState.Degraded, restored.Bundle.Health.OverallStatus);
        Assert.Equal("1 PATH conflict detected", restored.Bundle.Health.Summary);
        Assert.Equal(1, restored.Metrics.HealthyCount);
        Assert.Equal(1, restored.Metrics.ConflictCount);
    }

    private static DetectionResult MakeTool(string id, DetectionStatus status) =>
        new(id, id, status, [], status == DetectionStatus.Missing ? null : "1.0.0", null, "test", [], []);

    private sealed class StubScanner(IReadOnlyList<SystemScanBundle> bundles) : IToolScanner
    {
        public Task<SystemScanBundle> ScanAllAsync(bool forceRefresh = false, bool offline = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(bundles[0]);

        public Task<DetectionResult?> ScanToolAsync(string toolId, CancellationToken cancellationToken = default) =>
            Task.FromResult<DetectionResult?>(null);

        public IReadOnlyList<PathDiagnosticFinding> DiagnosePaths(
            IReadOnlyList<DetectionResult> detections,
            IReadOnlyList<string>? userPathEntries = null,
            IReadOnlyList<string>? machinePathEntries = null) => [];
    }

    private sealed class StubHealthService : IEnvironmentHealthService
    {
        public Task<EnvironmentHealthReport> EvaluateAsync(
            IReadOnlyList<DetectionResult> detections,
            IReadOnlyList<PathDiagnosticFinding> pathFindings,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new EnvironmentHealthReport(DateTimeOffset.UtcNow.ToString("O"), HealthState.Healthy, "OK", []));
    }

    private sealed class InMemoryStore : IDevMasterStore
    {
        private readonly List<ScanHistoryEntry> _scans = [];

        public Task InsertScanHistoryAsync(ScanHistoryEntry entry, CancellationToken cancellationToken = default)
        {
            _scans.Insert(0, entry);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ScanHistoryEntry>> ListScanHistoryAsync(int limit = 50, string? kindFilter = null, CancellationToken cancellationToken = default)
        {
            IEnumerable<ScanHistoryEntry> q = _scans;
            if (!string.IsNullOrWhiteSpace(kindFilter))
                q = q.Where(s => s.Kind == kindFilter);
            return Task.FromResult<IReadOnlyList<ScanHistoryEntry>>(q.Take(limit).ToList());
        }

        public Task<IReadOnlyList<ProjectRecord>> ListProjectsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ProjectRecord>>([]);
        public Task<ProjectRecord?> GetProjectAsync(string projectId, CancellationToken cancellationToken = default) => Task.FromResult<ProjectRecord?>(null);
        public Task<ProjectRecord> CreateProjectAsync(ProjectRecord project, CancellationToken cancellationToken = default) => Task.FromResult(project);
        public Task<ProjectRecord> UpdateProjectAsync(ProjectRecord project, int expectedRevision, CancellationToken cancellationToken = default) => Task.FromResult(project);
        public Task DeleteProjectAsync(string projectId, int expectedRevision, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetProjectFavouriteAsync(string projectId, bool isFavourite, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task TouchProjectOpenedAsync(string projectId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyDictionary<string, string>> GetToolPathOverridesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        public Task SetToolPathOverrideAsync(string toolId, string? executablePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyDictionary<string, string>> GetRepositoryPathOverridesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        public Task SetRepositoryPathOverrideAsync(string repositoryId, string? localPath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<CommandApprovalRecord?> GetCommandApprovalAsync(string approvalKey, CancellationToken cancellationToken = default) => Task.FromResult<CommandApprovalRecord?>(null);
        public Task SaveCommandApprovalAsync(CommandApprovalRecord approval, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ClearCommandApprovalsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DevelopmentProfile>> ListCustomProfilesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DevelopmentProfile>>([]);
        public Task SaveCustomProfileAsync(DevelopmentProfile profile, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteCustomProfileAsync(string profileId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task InsertInstallationHistoryAsync(InstallationHistoryEntry entry, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<InstallationHistoryEntry>> ListInstallationHistoryAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<InstallationHistoryEntry>>([]);
        public Task<(string PayloadJson, string FetchedAt)?> GetFeedCacheAsync(string toolId, CancellationToken cancellationToken = default) => Task.FromResult<(string, string)?>(null);
        public Task SaveFeedCacheAsync(string toolId, string payloadJson, string fetchedAt, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<(string PayloadJson, string FetchedAt)?> GetPackageMetadataCacheAsync(string cacheKey, CancellationToken cancellationToken = default) => Task.FromResult<(string, string)?>(null);
        public Task SavePackageMetadataCacheAsync(string cacheKey, string ecosystem, string packageName, string payloadJson, string fetchedAt, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string?> GetAppSettingAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task SaveAppSettingAsync(string key, string valueJson, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveToolDetectionsAsync(IReadOnlyList<DetectionResult> detections, string scannedAt, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DetectionResult>> GetLatestToolDetectionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DetectionResult>>([]);
        public Task SaveRemediationPlanAsync(RemediationPlan plan, string planKind, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UpdateRemediationActionAsync(string planId, PlanAction action, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
