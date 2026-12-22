using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Services;
using DevMaster.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace DevMaster.Desktop.Tests;

public sealed class FollowUpRegressionTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ServiceProvider _provider;

    public FollowUpRegressionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-followup-{Guid.NewGuid():N}");
        _provider = App.BuildServiceProvider(new AppPaths(_tempDir));
    }

    [Fact]
    public void SystemDoctorViewModel_SelectingNullOrNonCatalogTool_ResetsIsLoadingToolCatalog()
    {
        var vm = _provider.GetRequiredService<SystemDoctorViewModel>();
        var dotnetCard = new ToolCardItem(
            new DetectionResult("dotnet", ".NET", DetectionStatus.Installed, [], "10.0.100", null, "CLI", [], []),
            "Installed", StatusTone.Success, "10.0.100", "CLI", @"C:\dotnet.exe", string.Empty, false);

        vm.SelectToolCommand.Execute(dotnetCard);
        vm.SelectToolCommand.Execute(null);

        Assert.False(vm.IsLoadingToolCatalog);
        Assert.Null(vm.SelectedToolCatalog);
        Assert.False(vm.HasSelectedTool);
    }

    [Fact]
    public async Task SettingsViewModel_LoadForActiveCategory_DoesNotLoadDiagnosticsOnGeneral()
    {
        var vm = _provider.GetRequiredService<SettingsViewModel>();
        Assert.Equal("General", vm.SelectedCategory);

        await vm.LoadForActiveCategoryAsync();

        Assert.Null(vm.Diagnostics);
        Assert.Empty(vm.LaunchTools);
        Assert.Empty(vm.Backups);
    }

    [Fact]
    public async Task WorkspacesViewModel_FilterSortAndDelete_MaintainsSelectionConsistency()
    {
        var store = _provider.GetRequiredService<IDevMasterStore>();
        var session = _provider.GetRequiredService<WorkspaceSessionState>();
        var p1 = await store.CreateProjectAsync(new ProjectRecord { Id = "p1", Name = "Alpha", Description = "desc", RootPath = _tempDir, IsFavourite = false, Tags = ["dotnet"] });
        var p2 = await store.CreateProjectAsync(new ProjectRecord { Id = "p2", Name = "Beta", Description = "desc", RootPath = _tempDir, IsFavourite = true, Tags = ["node"] });

        var vm = new WorkspacesViewModel(
            store,
            _provider.GetRequiredService<IDesktopSettingsService>(),
            _provider.GetRequiredService<ISampleProjectService>(),
            _provider.GetRequiredService<IProjectDiscoveryService>(),
            new ConfirmingDialogService(),
            _provider.GetRequiredService<INavigationService>(),
            _provider.GetRequiredService<INotificationService>(),
            session);

        await vm.LoadProjectsCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.FilteredProjects.Count);

        vm.SortBy = "Name";
        Assert.Equal("Alpha", vm.FilteredProjects[0].Name);

        vm.SortBy = "Favourite";
        Assert.Equal("Beta", vm.FilteredProjects[0].Name);

        vm.FavouritesOnly = true;
        Assert.Single(vm.FilteredProjects);
        Assert.Equal(p2.Id, vm.FilteredProjects[0].Id);

        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal(2, vm.FilteredProjects.Count);
        Assert.False(vm.HasActiveFilter);

        // Delete the currently selected project via ViewModel command and verify selection & session cleanup
        var targetP1 = vm.FilteredProjects.First(p => p.Id == p1.Id);
        vm.SelectedProject = targetP1;
        session.SelectedProjectId = p1.Id;
        await vm.DeleteProjectCommand.ExecuteAsync(targetP1);

        Assert.Null(session.SelectedProjectId);
        Assert.Single(vm.FilteredProjects);
        Assert.NotEqual(p1.Id, vm.SelectedProject?.Id);
        Assert.Equal(p2.Id, vm.SelectedProject?.Id);

        // Delete remaining project via ViewModel command and verify empty state
        var targetP2 = vm.FilteredProjects.First(p => p.Id == p2.Id);
        vm.SelectedProject = targetP2;
        session.SelectedProjectId = p2.Id;
        await vm.DeleteProjectCommand.ExecuteAsync(targetP2);

        Assert.Null(session.SelectedProjectId);
        Assert.Empty(vm.FilteredProjects);
        Assert.Null(vm.SelectedProject);
        Assert.True(vm.HasNoProjects);
    }

    private sealed class ConfirmingDialogService : IDialogService
    {
        public Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "Confirm", bool isDangerous = false) =>
            Task.FromResult(true);

        public Task<bool> RequestApprovalAsync(string title, string description, string commandText, string workingDirectory, string? warningText = null, string approveLabel = "Approve & Run") =>
            Task.FromResult(true);

        public Task<string?> PickIdeAsync(string repositoryName, string currentIde) =>
            Task.FromResult<string?>(null);

        public Task<ProjectRecord?> ShowProjectWizardAsync() =>
            Task.FromResult<ProjectRecord?>(null);
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
