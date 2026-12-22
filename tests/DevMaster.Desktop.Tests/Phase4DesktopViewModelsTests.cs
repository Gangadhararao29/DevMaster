using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Desktop.Services;
using DevMaster.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System.Windows.Documents;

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
    public async Task MarkdownRenderer_PreservesContentInsideSafeHtmlDivElements()
    {
        var output = await MarkdownRenderer.RenderAsync(
            """
            <div align="center">
            ## HTML Section

            Readable text with **bold content** and a [link](https://example.com).

            <img src="sample.png" alt="Sample" />
            </div>
            """,
            null,
            null,
            null);

        var text = new TextRange(output.Document.ContentStart, output.Document.ContentEnd).Text;

        Assert.Contains("HTML Section", text);
        Assert.Contains("Readable text", text);
        var heading = Assert.Single(output.Outline);
        Assert.Equal("HTML Section", heading.Title);
    }

    [Fact]
    public async Task SettingsViewModel_RefreshesToolsAndDiagnostics()
    {
        var settingsVm = _provider.GetRequiredService<SettingsViewModel>();
        settingsVm.SelectedCategory = "Developer Tools";
        await settingsVm.RefreshCommand.ExecuteAsync(null);
        Assert.NotEmpty(settingsVm.LaunchTools);
        Assert.Null(settingsVm.Diagnostics);

        settingsVm.SelectedCategory = "Support & Diagnostics";
        await settingsVm.RefreshCommand.ExecuteAsync(null);
        Assert.NotNull(settingsVm.Diagnostics);

        settingsVm.SetDarkThemeCommand.Execute(null);
        Assert.True(settingsVm.IsDarkTheme);
        settingsVm.SetLightThemeCommand.Execute(null);
        Assert.False(settingsVm.IsDarkTheme);
    }

    [Fact]
    public async Task SettingsViewModel_ImportsWorkspaceRootSubfoldersAsSeparateProjects()
    {
        var root = Path.Combine(_tempDir, "workspace-root");
        var projA = Path.Combine(root, "alpha-api");
        var projB = Path.Combine(root, "beta-web");
        var hidden = Path.Combine(root, ".git");
        Directory.CreateDirectory(projA);
        Directory.CreateDirectory(projB);
        Directory.CreateDirectory(hidden);

        var settingsVm = _provider.GetRequiredService<SettingsViewModel>();
        var settingsSvc = _provider.GetRequiredService<IDesktopSettingsService>();
        var store = _provider.GetRequiredService<IDevMasterStore>();

        settingsVm.WorkspaceRootPath = root;
        await settingsVm.ImportWorkspaceRootCommand.ExecuteAsync(null);

        var projects = await store.ListProjectsAsync();
        Assert.Equal(2, projects.Count);
        Assert.Contains(projects, p => p.Name == "alpha-api" && p.RootPath == projA);
        Assert.Contains(projects, p => p.Name == "beta-web" && p.RootPath == projB);

        var savedSettings = await settingsSvc.LoadAsync();
        Assert.Equal(root, savedSettings.WorkspaceRootPath);

        // Re-running import skips already imported folders
        await settingsVm.ImportWorkspaceRootCommand.ExecuteAsync(null);
        var projectsAfterSecondRun = await store.ListProjectsAsync();
        Assert.Equal(2, projectsAfterSecondRun.Count);
    }

    [Fact]
    public void WorkspacePathDisplayConverter_FormatsPathsRelativeToRoot()
    {
        Assert.Equal(
            "{{root}}/my-app",
            DevMaster.Desktop.Converters.WorkspacePathDisplayConverter.FormatPath(@"D:\Code\my-app", @"D:\Code"));
        Assert.Equal(
            "{{root}}",
            DevMaster.Desktop.Converters.WorkspacePathDisplayConverter.FormatPath(@"D:\Code", @"D:\Code\"));
        Assert.Equal(
            @"E:\Other\my-app",
            DevMaster.Desktop.Converters.WorkspacePathDisplayConverter.FormatPath(@"E:\Other\my-app", @"D:\Code"));
    }

    [Fact]
    public async Task WorkspacesViewModel_HidesSampleProjectOptionOnceProjectsExist()
    {
        var workspacesVm = _provider.GetRequiredService<WorkspacesViewModel>();
        await workspacesVm.LoadProjectsCommand.ExecuteAsync(null);
        Assert.True(workspacesVm.ShowSampleProjectOption);

        await workspacesVm.LoadSampleProjectCommand.ExecuteAsync(null);
        await workspacesVm.LoadProjectsCommand.ExecuteAsync(null);
        Assert.False(workspacesVm.ShowSampleProjectOption);
    }

    [Fact]
    public async Task ProjectWorkspaceViewModel_TogglesRightPanelAndClearsMissingReadme()
    {
        var workspacesVm = _provider.GetRequiredService<WorkspacesViewModel>();
        var workspaceVm = _provider.GetRequiredService<ProjectWorkspaceViewModel>();
        var store = _provider.GetRequiredService<IDevMasterStore>();

        await workspacesVm.LoadSampleProjectCommand.ExecuteAsync(null);
        await workspaceVm.LoadActiveProjectCommand.ExecuteAsync(null);

        Assert.True(workspaceVm.IsReadmePanelActive);
        Assert.False(workspaceVm.IsEnvironmentsPanelActive);

        workspaceVm.SetRightPanelCommand.Execute("Environments");
        Assert.False(workspaceVm.IsReadmePanelActive);
        Assert.True(workspaceVm.IsEnvironmentsPanelActive);

        // Create a project with a repo that has no README and verify preview state clears
        var emptyRepoDir = Path.Combine(_tempDir, "empty-repo");
        Directory.CreateDirectory(emptyRepoDir);
        var noReadmeProject = await store.CreateProjectAsync(new DevMaster.Core.Models.ProjectRecord
        {
            Id = "no-readme-proj",
            Name = "No Readme",
            RootPath = emptyRepoDir,
            Repositories =
            [
                new DevMaster.Core.Models.RepositoryRecord
                {
                    Id = "repo-1",
                    Name = "empty-repo",
                    LocalPath = emptyRepoDir,
                    Ide = "vsCode"
                }
            ]
        });

        await workspaceVm.SwitchProjectCommand.ExecuteAsync(noReadmeProject);
        Assert.True(workspaceVm.HasReadmeStatusMessage);
        Assert.False(workspaceVm.ShowReadmePreview);
        Assert.Null(workspaceVm.LatestRenderedDocument);
    }

    [Fact]
    public async Task SettingsViewModel_ResetAppData_ClearsProjectsLogsCacheAndSettings()
    {
        var settingsVm = _provider.GetRequiredService<SettingsViewModel>();
        var store = _provider.GetRequiredService<IDevMasterStore>();
        var settingsSvc = _provider.GetRequiredService<IDesktopSettingsService>();
        var paths = _provider.GetRequiredService<AppPaths>();
        paths.EnsureCreated();

        var projRoot = Path.Combine(_tempDir, "reset-proj");
        Directory.CreateDirectory(projRoot);
        await store.CreateProjectAsync(new DevMaster.Core.Models.ProjectRecord
        {
            Id = "reset-proj-1",
            Name = "Reset Test",
            RootPath = projRoot
        });

        var dummyLog = Path.Combine(paths.LogsDirectory, "old.log");
        var dummyCache = Path.Combine(paths.CacheDirectory, "cache.json");
        await File.WriteAllTextAsync(dummyLog, "log");
        await File.WriteAllTextAsync(dummyCache, "{}");

        await settingsSvc.SaveAsync(new DesktopSettings { Theme = "Dark", WorkspaceRootPath = _tempDir });

        await settingsVm.ExecuteResetAppDataCoreAsync();

        Assert.Empty(await store.ListProjectsAsync());
        Assert.False(File.Exists(dummyLog));
        Assert.False(File.Exists(dummyCache));
        var resetSettings = await settingsSvc.LoadAsync();
        Assert.Equal("Light", resetSettings.Theme);
        Assert.Null(resetSettings.WorkspaceRootPath);
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
