using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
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
        var p1 = await store.CreateProjectAsync(new ProjectRecord { Id = "p1", Name = "Alpha", Description = "desc", RootPath = _tempDir, IsFavourite = false, Tags = ["dotnet"] });
        var p2 = await store.CreateProjectAsync(new ProjectRecord { Id = "p2", Name = "Beta", Description = "desc", RootPath = _tempDir, IsFavourite = true, Tags = ["node"] });

        var vm = _provider.GetRequiredService<WorkspacesViewModel>();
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

        // Delete the currently selected project and verify selection updates cleanly
        vm.SelectedProject = vm.FilteredProjects.First(p => p.Id == p1.Id);
        await store.DeleteProjectAsync(p1.Id, p1.Revision);
        await vm.LoadProjectsCommand.ExecuteAsync(null);
        Assert.Single(vm.FilteredProjects);
        Assert.NotEqual(p1.Id, vm.SelectedProject?.Id);
        Assert.Equal(p2.Id, vm.SelectedProject?.Id);

        // Delete remaining project and verify SelectedProject becomes null
        await store.DeleteProjectAsync(p2.Id, p2.Revision);
        await vm.LoadProjectsCommand.ExecuteAsync(null);
        Assert.Empty(vm.FilteredProjects);
        Assert.Null(vm.SelectedProject);
        Assert.True(vm.HasNoProjects);
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
