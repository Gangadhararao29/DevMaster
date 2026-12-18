using DevMaster.Application.Discovery;
using DevMaster.Application.Runs;
using DevMaster.Core.Common;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Infrastructure.Diagnostics;
using DevMaster.Infrastructure.Launch;
using DevMaster.Infrastructure.Persistence;
using DevMaster.Infrastructure.Runs;
using Microsoft.Extensions.Logging.Abstractions;

namespace DevMaster.Infrastructure.Tests;

public sealed class Phase4RunManagerLaunchDiagnosticsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;
    private readonly DevMasterSqliteStore _store;

    public Phase4RunManagerLaunchDiagnosticsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-infra-p4-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _paths = new AppPaths(Path.Combine(_tempDir, "appdata"));
        _paths.EnsureCreated();
        _store = new DevMasterSqliteStore(_paths);
    }

    [Fact]
    public async Task LaunchToolDetector_DetectsDotnetAndChecksGlobalJson()
    {
        var globalJsonDir = Path.Combine(_tempDir, "gj");
        Directory.CreateDirectory(globalJsonDir);
        await File.WriteAllTextAsync(Path.Combine(globalJsonDir, "global.json"), """
            {
              "sdk": {
                "version": "10.0.100",
                "rollForward": "disable"
              }
            }
            """);

        var detector = new LaunchToolDetector(_store);
        var tools = await detector.DetectToolsAsync();
        Assert.Contains(tools, t => t.Id == "dotnet" && t.IsInstalled);

        var diag = await detector.CheckGlobalJsonAsync(globalJsonDir);
        Assert.NotNull(diag);
        Assert.True(diag.NeedsAttention);
        Assert.Equal("disable", diag.RollForward);
    }

    [Fact]
    public async Task LaunchService_EnforcesProductionConfirmationAndSafeUrls()
    {
        var projectDir = Path.Combine(_tempDir, "proj");
        Directory.CreateDirectory(projectDir);

        await _store.CreateProjectAsync(new ProjectRecord
        {
            Id = "p1",
            Name = "ProdApp",
            RootPath = projectDir,
            Environments =
            [
                new EnvironmentRecord
                {
                    Id = "env-prod",
                    Name = "PROD",
                    IsProduction = true,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Id = "res-prod",
                            Kind = "url",
                            Label = "Prod Portal",
                            Fields = new Dictionary<string, string> { ["url"] = "https://prod.example.com" }
                        },
                        new ResourceRecord
                        {
                            Id = "res-missing-dir",
                            Kind = "folder",
                            Label = "Missing Folder",
                            Fields = new Dictionary<string, string> { ["path"] = Path.Combine(projectDir, "does-not-exist") }
                        }
                    ]
                }
            ]
        });

        var launch = new LaunchService(_store, new LaunchToolDetector(_store), NullLogger<LaunchService>.Instance);

        var needsConfirm = await launch.ExecuteAsync("url", new LaunchActionRequest("p1", "env-prod", "res-prod", ConfirmedProduction: false));
        Assert.False(needsConfirm.Succeeded);
        Assert.True(needsConfirm.RequiresProductionConfirmation);

        var missingFolder = await launch.ExecuteAsync("folder", new LaunchActionRequest("p1", "env-prod", "res-missing-dir", ConfirmedProduction: true));
        Assert.False(missingFolder.Succeeded);
        Assert.Contains("does not exist", missingFolder.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunManager_ExecutesApprovedCommandAndCapturesOutput()
    {
        var workDir = Path.Combine(_tempDir, "work");
        Directory.CreateDirectory(workDir);

        await _store.CreateProjectAsync(new ProjectRecord
        {
            Id = "p-run",
            Name = "Runner",
            RootPath = workDir
        });

        var builder = new RunCommandBuilder(_store, new ProjectDiscoveryService(NullLogger<ProjectDiscoveryService>.Instance));
        var prep = await builder.PrepareCustomCommandAsync(
            new CommandApprovalContext("custom", "p-run", null, "dotnet-version", "Dotnet Version", "dotnet", ["--version"], workDir, "dotnet --version"),
            saveApproval: true);

        Assert.True(prep.IsValid);
        Assert.False(prep.RequiresApproval);

        await using var manager = new RunManager(_store, NullLogger<RunManager>.Instance);
        var snap = await manager.StartRunAsync(new StartRunRequest(
            "p-run",
            null,
            prep.Label,
            prep.Executable,
            prep.Arguments,
            prep.WorkingDirectory,
            prep.DisplayCommand,
            prep.ApprovalKey!));

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var current = manager.GetRun(snap.RunId);
            if (current is { Status: RunStatus.Exited or RunStatus.Failed })
            {
                Assert.Equal(RunStatus.Exited, current.Status);
                Assert.Equal(0, current.ExitCode);
                Assert.NotEmpty(current.OutputLines);
                Assert.Equal(0, manager.ActiveRunCount);
                break;
            }
            await Task.Delay(50);
        }

        var final = manager.GetRun(snap.RunId);
        Assert.NotNull(final);
        Assert.Equal(RunStatus.Exited, final.Status);
    }

    [Fact]
    public async Task DiagnosticsService_ReturnsSummaryAndMarkdown()
    {
        await using var manager = new RunManager(_store, NullLogger<RunManager>.Instance);
        var diagSvc = new DiagnosticsService(_paths, _store, new LaunchToolDetector(_store), manager);

        var summary = await diagSvc.GetDiagnosticsAsync();
        Assert.Equal(_paths.DataDirectory, summary.DataDirectory);
        Assert.NotEmpty(summary.LaunchTools);

        var md = await diagSvc.FormatDiagnosticsMarkdownAsync();
        Assert.Contains("# DevMaster Diagnostics", md);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
