using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Desktop.Services;
using DevMaster.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace DevMaster.Desktop.Tests;

public sealed class Phase4DesktopViewModelsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ServiceProvider _provider;

    public Phase4DesktopViewModelsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-desktop-p4-{Guid.NewGuid():N}");
        _provider = App.BuildServiceProvider(new AppPaths(_tempDir));
    }

    [Fact]
    public async Task WorkspacesAndProjectWorkspace_SampleFlowWorksEndToEnd()
    {
        var workspacesVm = _provider.GetRequiredService<WorkspacesViewModel>();
        var workspaceVm = _provider.GetRequiredService<ProjectWorkspaceViewModel>();
        var nav = _provider.GetRequiredService<INavigationService>();

        await workspacesVm.LoadSampleProjectCommand.ExecuteAsync(null);
        Assert.Equal(NavigationPageKey.ProjectWorkspace, nav.CurrentPage);

        await workspaceVm.LoadActiveProjectCommand.ExecuteAsync(null);
        Assert.NotNull(workspaceVm.Project);
        Assert.Equal("Orders Portal (Sample)", workspaceVm.Project!.Name);
        Assert.NotEmpty(workspaceVm.GroupedResources);

        var prodEnv = workspaceVm.Project.Environments.First(e => e.IsProduction);
        workspaceVm.SelectEnvironmentCommand.Execute(prodEnv);
        Assert.True(workspaceVm.IsProductionEnvironment);

        workspacesVm.SearchQuery = "Orders";
        await workspacesVm.LoadProjectsCommand.ExecuteAsync(null);
        Assert.Single(workspacesVm.FilteredProjects);
    }

    [Fact]
    public async Task ProjectEditorViewModel_ValidatesAndPersistsNewProject()
    {
        var editorVm = _provider.GetRequiredService<ProjectEditorViewModel>();
        var session = _provider.GetRequiredService<WorkspaceSessionState>();
        var store = _provider.GetRequiredService<IDevMasterStore>();

        session.EditingProjectId = null;
        await editorVm.LoadCommand.ExecuteAsync(null);

        editorVm.Name = string.Empty;
        await editorVm.SaveCommand.ExecuteAsync(null);
        Assert.False(string.IsNullOrWhiteSpace(editorVm.ValidationError));

        var projRoot = Path.Combine(_tempDir, "my-app");
        Directory.CreateDirectory(projRoot);

        editorVm.Name = "My App";
        editorVm.RootPath = projRoot;
        editorVm.TagsText = ".net, api";
        editorVm.AddEnvironmentCommand.Execute(null);
        editorVm.SelectedEnvironment!.Name = "DEV";
        await editorVm.SaveCommand.ExecuteAsync(null);

        Assert.Null(editorVm.ValidationError);
        var savedList = await store.ListProjectsAsync();
        Assert.Contains(savedList, p => p.Name == "My App");
    }

    [Fact]
    public async Task MarkdownRenderer_ParsesHeadingsAndLinksSafely()
    {
        var output = await MarkdownRenderer.RenderAsync(
            "# Main Title\n\nSome text with [link](https://example.com) and [bad](javascript:alert(1)).\n\n## Sub Section\n",
            null,
            null,
            null);

        Assert.Equal(2, output.Outline.Count);
        Assert.Equal("Main Title", output.Outline[0].Title);
        Assert.Equal(1, output.Outline[0].Level);
        Assert.Equal("Sub Section", output.Outline[1].Title);
        Assert.Equal(2, output.Outline[1].Level);
        Assert.NotEmpty(output.Document.Blocks);
    }

    [Fact]
    public async Task SettingsViewModel_RefreshesToolsAndDiagnostics()
    {
        var settingsVm = _provider.GetRequiredService<SettingsViewModel>();
        await settingsVm.RefreshCommand.ExecuteAsync(null);

        Assert.NotEmpty(settingsVm.LaunchTools);
        Assert.NotNull(settingsVm.Diagnostics);

        settingsVm.SetDarkThemeCommand.Execute(null);
        Assert.True(settingsVm.IsDarkTheme);
        settingsVm.SetLightThemeCommand.Execute(null);
        Assert.False(settingsVm.IsDarkTheme);
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
