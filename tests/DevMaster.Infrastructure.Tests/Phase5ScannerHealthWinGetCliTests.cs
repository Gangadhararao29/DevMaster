using DevMaster.Application.Export;
using DevMaster.Cli;
using DevMaster.Core.Common;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Dependencies;
using DevMaster.Infrastructure.Detection;
using DevMaster.Infrastructure.Feeds;
using DevMaster.Infrastructure.Health;
using DevMaster.Infrastructure.Persistence;
using DevMaster.Infrastructure.WinGet;

namespace DevMaster.Infrastructure.Tests;

public sealed class Phase5ScannerHealthWinGetCliTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;
    private readonly DevMasterSqliteStore _store;

    public Phase5ScannerHealthWinGetCliTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-p5-infra-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _paths = new AppPaths(Path.Combine(_tempDir, "appdata"));
        _paths.EnsureCreated();
        _store = new DevMasterSqliteStore(_paths);
    }

    [Fact]
    public async Task ToolScanner_DetectsDotnetAndUsesTtlCache()
    {
        var scanner = new ToolScanner(new ToolCatalogue(), _store, new EnvironmentHealthService(), new VersionFeedService(_store));
        var first = await scanner.ScanAllAsync(forceRefresh: true, offline: true);

        Assert.False(first.FromCache);
        Assert.Contains(first.Tools, t => t.ToolId == "dotnet" && t.Status is DetectionStatus.Installed or DetectionStatus.Conflict);
        Assert.Equal(5, first.Health.Checks.Count);

        var second = await scanner.ScanAllAsync(forceRefresh: false, offline: true);
        Assert.True(second.FromCache);
    }

    [Fact]
    public async Task ToolPathOverrides_PreserveStableNodeToolId()
    {
        await _store.SetToolPathOverrideAsync("node", @"C:\tools\node.exe");

        var overrides = await _store.GetToolPathOverridesAsync();

        Assert.Equal(@"C:\tools\node.exe", overrides["node"]);
        Assert.DoesNotContain("nodejs", overrides.Keys);
    }

    [Fact]
    public async Task WinGetExecutor_RefusesUnapprovedExecution()
    {
        var scanner = new ToolScanner(new ToolCatalogue(), _store, new EnvironmentHealthService(), new VersionFeedService(_store));
        var executor = new WinGetActionExecutor(scanner, _store);

        var action = new PlanAction
        {
            ActionId = "act-1",
            ToolId = "git",
            DisplayName = "Git",
            ActionKind = "install",
            WinGetPackageId = "Git.Git",
            TargetVersion = "latest",
            InstallSource = "winget",
            TargetDescription = "Git",
            VerificationProcedure = "git --version",
            Reason = "Test",
            Command = new PlanCommand("winget", "winget", ["install", "--id", "Git.Git"])
        };

        var result = await executor.ExecuteActionAsync(action, approved: false);
        Assert.Equal(PlanActionStatus.Cancelled, result.Status);
    }

    [Fact]
    public async Task CliRunner_SupportsHelpProfilesAndCheckOffline()
    {
        var projDir = Path.Combine(_tempDir, "sample-proj");
        Directory.CreateDirectory(projDir);
        await File.WriteAllTextAsync(Path.Combine(projDir, "App.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");

        using var provider = CliRunner.BuildServiceProvider(_paths);

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var helpCode = await CliRunner.ExecuteAsync(["--help"], provider, stdout, stderr);
        Assert.Equal(0, helpCode);
        Assert.Contains("profile check", stdout.ToString());
        Assert.DoesNotContain("serve", stdout.ToString(), StringComparison.OrdinalIgnoreCase);

        stdout = new StringWriter();
        var profCode = await CliRunner.ExecuteAsync(["profile", "list", "--json"], provider, stdout, stderr);
        Assert.Equal(0, profCode);
        Assert.Contains("dotnet-developer", stdout.ToString());

        stdout = new StringWriter();
        var checkCode = await CliRunner.ExecuteAsync(["check", projDir, "--json", "--offline"], provider, stdout, stderr);
        Assert.Equal(0, checkCode);
        Assert.Contains("sample-proj", stdout.ToString());
    }

    [Fact]
    public void PathResolver_IsWindowsStoreAliasStub_DoesNotFlagWinGetExe()
    {
        var wingetAlias = @"C:\Users\test\AppData\Local\Microsoft\WindowsApps\winget.exe";
        Assert.False(PathResolver.IsWindowsStoreAliasStub(wingetAlias));
    }

    [Fact]
    public void PathResolver_InspectPathEntries_DistinguishesMissingInvalidAndDuplicate()
    {
        var existingDir = _tempDir;
        var missingDir = Path.Combine(_tempDir, "Tools", "NodeJS");
        var issues = PathResolver.InspectPathEntries(
        [
            existingDir,
            existingDir,               // Duplicate
            missingDir,                // Missing (and inferred Node.js)
            "%UNEXPANDED_VAR%\\bin",   // Invalid
            "relative\\path"           // Invalid
        ]);

        Assert.Contains(issues, i => i.IssueType == "Duplicate PATH entry" && i.Location == existingDir);
        Assert.Contains(issues, i => i.IssueType == "Missing directory" && i.Location == missingDir && i.AffectedTool == "Node.js");
        Assert.Contains(issues, i => i.IssueType == "Invalid PATH entry" && i.Location.Contains("%UNEXPANDED_VAR%"));
        Assert.Contains(issues, i => i.IssueType == "Invalid PATH entry" && i.Location == "relative\\path");
    }

    [Fact]
    public async Task WinGetLocator_InspectAsync_DetectsWorkingWinGetOnThisMachine()
    {
        var info = await WinGetLocator.InspectAsync();
        Assert.Equal(WinGetState.Working, info.State);
        Assert.False(string.IsNullOrWhiteSpace(info.ExecutablePath));
        Assert.False(string.IsNullOrWhiteSpace(info.Version));
        Assert.Equal(0, info.ExitCode);
    }

    [Fact]
    public async Task ToolScanner_DetectsAngularCliFromFakeNgCmd()
    {
        var fakeDir = Path.Combine(_tempDir, "fake-ng");
        Directory.CreateDirectory(fakeDir);
        var fakeNg = Path.Combine(fakeDir, "ng.cmd");
        await File.WriteAllTextAsync(fakeNg, "@echo off\r\necho Angular CLI: 19.0.6\r\necho Node: 22.12.0\r\n");

        await _store.SetToolPathOverrideAsync("angular-cli", fakeNg);
        var scanner = new ToolScanner(new ToolCatalogue(), _store, new EnvironmentHealthService(), new VersionFeedService(_store));

        var detected = await scanner.ScanToolAsync("angular-cli");
        Assert.NotNull(detected);
        Assert.True(detected!.Status is DetectionStatus.Installed or DetectionStatus.Conflict);
        Assert.Equal("19.0.6", detected.ActiveVersion);
        Assert.Equal(fakeNg, detected.ActivePath);

        // Deterministic missing check using an isolated catalogue entry with no matching executable on PATH
        var missingCatalogue = new SingleToolCatalogue(new ToolDefinition
        {
            Id = "angular-cli",
            DisplayName = "Angular CLI",
            Category = "CLI",
            Executables = ["ng-missing-for-test.cmd"],
            VersionArgs = ["version"],
            ParsePattern = @"Angular CLI:\s*(\d+\.\d+\.\d+)",
            KnownInstallLocations = [],
            NpmPackageName = "@angular/cli",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.NpmGlobal
        });
        await _store.SetToolPathOverrideAsync("angular-cli", null);
        var missingScanner = new ToolScanner(missingCatalogue, _store, new EnvironmentHealthService(), new VersionFeedService(_store));
        var missing = await missingScanner.ScanToolAsync("angular-cli");
        Assert.NotNull(missing);
        Assert.Equal(DetectionStatus.Missing, missing!.Status);
    }

    private sealed class SingleToolCatalogue(ToolDefinition tool) : IToolCatalogue
    {
        public IReadOnlyList<ToolDefinition> GetAllTools() => [tool];
        public ToolDefinition? FindById(string toolId) =>
            tool.Id.Equals(toolId, StringComparison.OrdinalIgnoreCase) ? tool : null;
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
