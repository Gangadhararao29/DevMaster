using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace DevMaster.Desktop.Tests;

public sealed class Sprint1CorrectnessTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ServiceProvider _provider;

    public Sprint1CorrectnessTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-sprint1-{Guid.NewGuid():N}");
        _provider = App.BuildServiceProvider(new AppPaths(_tempDir));
    }

    [Fact]
    public async Task OverviewViewModel_LoadDashboard_ShowsNotScannedWhenNoHistoryExists()
    {
        var vm = _provider.GetRequiredService<OverviewViewModel>();
        await vm.LoadDashboardCommand.ExecuteAsync(null);

        Assert.Equal("Not Scanned", vm.WorkstationHealthValue);
        Assert.Equal("-", vm.InstalledToolsValue);
        Assert.Equal("-", vm.MissingToolsValue);
        Assert.Equal("-", vm.AttentionRequiredValue);
        Assert.Equal(OperationState.Idle, vm.ScanState);
    }

    [Fact]
    public async Task OverviewViewModel_LoadDashboard_RestoresPersistedSystemScan()
    {
        var store = _provider.GetRequiredService<IDevMasterStore>();
        var bundle = new SystemScanBundle(
            ScannedAt: "2026-12-22T01:00:00Z",
            Tools:
            [
                new DetectionResult("dotnet", ".NET", DetectionStatus.Installed, [], "10.0.100", null, "test", [], []),
                new DetectionResult("node", "Node.js", DetectionStatus.Conflict, [], "22.0.0", null, "test", [], []),
                new DetectionResult("docker", "Docker", DetectionStatus.Missing, [], null, null, "test", [], [])
            ],
            PathFindings: [],
            Health: new EnvironmentHealthReport("2026-12-22T01:00:00Z", HealthState.Degraded, "1 conflict", []),
            Feeds: null,
            FromCache: false);

        await store.InsertScanHistoryAsync(new ScanHistoryEntry(
            Id: "scan-sys-test1",
            ScannedAt: bundle.ScannedAt,
            Kind: "system-scan",
            ProjectPath: null,
            ProjectName: "TESTPC",
            Ready: false,
            Summary: bundle.Health.Summary,
            PayloadJson: System.Text.Json.JsonSerializer.Serialize(bundle)));

        var vm = _provider.GetRequiredService<OverviewViewModel>();
        await vm.LoadDashboardCommand.ExecuteAsync(null);

        Assert.Equal("Degraded", vm.WorkstationHealthValue);
        Assert.Equal(StatusTone.Warning, vm.WorkstationHealthTone);
        Assert.Equal("1", vm.InstalledToolsValue);
        Assert.Equal("1", vm.MissingToolsValue);
        Assert.Equal("1", vm.AttentionRequiredValue);
        Assert.Equal(OperationState.Cached, vm.ScanState);
    }

    [Fact]
    public async Task ProjectDoctorViewModel_OfflineAnalysis_NeverShowsGreenSecurityStatus()
    {
        var projDir = Path.Combine(_tempDir, "sample-node-proj");
        Directory.CreateDirectory(projDir);
        await File.WriteAllTextAsync(Path.Combine(projDir, "package.json"), """{"name":"sample","version":"1.0.0","dependencies":{}}""");

        var vm = _provider.GetRequiredService<ProjectDoctorViewModel>();
        vm.TargetFolder = projDir;
        vm.OfflineMode = true;

        await vm.AnalyzeAllCommand.ExecuteAsync(null);

        Assert.NotNull(vm.DependencyReport);
        Assert.Equal(VulnerabilityAuditStatus.SkippedOffline, vm.DependencyReport!.AuditStatus);
        Assert.NotEqual(StatusTone.Success, vm.HeadlineTone);
        Assert.Equal("Skipped Offline", vm.SecurityAuditBadgeText);
        Assert.Equal(StatusTone.Info, vm.SecurityAuditTone);
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
