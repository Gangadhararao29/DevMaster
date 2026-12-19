using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Desktop.Services;
using DevMaster.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace DevMaster.Desktop.Tests;

public sealed class Phase6UnifiedWorkflowsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ServiceProvider _provider;

    public Phase6UnifiedWorkflowsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-desktop-p6-{Guid.NewGuid():N}");
        _provider = App.BuildServiceProvider(new AppPaths(_tempDir));
    }

    [Fact]
    public async Task OverviewAndPaletteProvider_UnifyProjectsToolsAndNavigation()
    {
        var workspacesVm = _provider.GetRequiredService<WorkspacesViewModel>();
        var overviewVm = _provider.GetRequiredService<OverviewViewModel>();
        var mainVm = _provider.GetRequiredService<MainWindowViewModel>();
        var palette = _provider.GetRequiredService<ICommandPaletteService>();
        var nav = _provider.GetRequiredService<INavigationService>();
        var session = _provider.GetRequiredService<WorkspaceSessionState>();
        var provider = _provider.GetRequiredService<UnifiedPaletteProvider>();

        await workspacesVm.LoadSampleProjectCommand.ExecuteAsync(null);
        await provider.RefreshProjectsCacheAsync();
        await overviewVm.LoadDashboardCommand.ExecuteAsync(null);

        Assert.Equal("1", overviewVm.ActiveProjectsValue);
        Assert.Single(overviewVm.RecentProjects);

        // Command palette indexes dynamic project workspace, repo, doctor, and tools
        var projResults = palette.Search("Orders");
        Assert.Contains(projResults, r => r.Category == "Projects");
        Assert.Contains(projResults, r => r.Category == "Project Doctor");
        Assert.Contains(projResults, r => r.Category == "Repositories");

        var toolResults = palette.Search("dotnet");
        Assert.Contains(toolResults, r => r.Category == "Developer Tools");

        // Triggering Project Doctor flow from Overview routes cleanly
        overviewVm.AnalyzeProjectCommand.Execute(overviewVm.RecentProjects[0]);
        Assert.Equal(NavigationPageKey.ProjectDoctor, nav.CurrentPage);
        Assert.Equal(overviewVm.RecentProjects[0].RootPath, session.DoctorTargetProjectPath);

        // Status bar project label reflects selection
        session.SelectedProjectId = overviewVm.RecentProjects[0].Id;
        await mainVm.InitializeAsync(new DesktopSettings { LastSelectedProjectId = overviewVm.RecentProjects[0].Id });
        Assert.Equal("Orders Portal (Sample)", mainVm.CurrentProjectLabel);
    }

    [Fact]
    public async Task SettingsAndWorkspacesViewModels_DiagnosticsAndFiltersWork()
    {
        var settingsVm = _provider.GetRequiredService<SettingsViewModel>();
        await settingsVm.RefreshDiagnosticsCommand.ExecuteAsync(null);
        Assert.NotNull(settingsVm.Diagnostics);
        Assert.Null(settingsVm.DiagnosticsErrorMessage);
        Assert.False(string.IsNullOrWhiteSpace(settingsVm.Diagnostics!.OsDescription));
        Assert.False(string.IsNullOrWhiteSpace(settingsVm.Diagnostics.DatabasePath));

        var workspacesVm = _provider.GetRequiredService<WorkspacesViewModel>();
        workspacesVm.SearchQuery = "nonexistent-filter";
        workspacesVm.FavouritesOnly = true;
        Assert.True(workspacesVm.HasActiveFilter);
        workspacesVm.ClearFiltersCommand.Execute(null);
        Assert.False(workspacesVm.HasActiveFilter);
        Assert.Equal(string.Empty, workspacesVm.SearchQuery);
        Assert.False(workspacesVm.FavouritesOnly);
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
