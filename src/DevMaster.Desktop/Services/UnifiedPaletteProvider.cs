using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;

namespace DevMaster.Desktop.Services;

/// <summary>
/// Provides live Command Palette (Ctrl+K) search entries across saved Projects,
/// Repositories, tracked Tools, and core DevMaster workflows.
/// </summary>
public sealed class UnifiedPaletteProvider
{
    private readonly IDevMasterStore _store;
    private readonly IToolCatalogue _catalogue;
    private readonly INavigationService _navigation;
    private readonly WorkspaceSessionState _session;

    private IReadOnlyList<ProjectRecord> _cachedProjects = [];

    public UnifiedPaletteProvider(
        IDevMasterStore store,
        IToolCatalogue catalogue,
        INavigationService navigation,
        WorkspaceSessionState session,
        ICommandPaletteService palette)
    {
        _store = store;
        _catalogue = catalogue;
        _navigation = navigation;
        _session = session;

        palette.RegisterDynamicProvider(GetItems);
        _session.ProjectsCatalogChanged += async (_, _) => await RefreshProjectsCacheAsync();
    }

    public async Task RefreshProjectsCacheAsync()
    {
        try
        {
            _cachedProjects = await _store.ListProjectsAsync().ConfigureAwait(false);
        }
        catch
        {
            // Keep existing cache if DB busy
        }
    }

    private IEnumerable<CommandPaletteItem> GetItems()
    {
        foreach (var proj in _cachedProjects)
        {
            var projectId = proj.Id;
            var rootPath = proj.RootPath;
            yield return new CommandPaletteItem(
                Id: $"proj:ws:{projectId}",
                Category: "Projects",
                Title: $"Open Workspace: {proj.Name}",
                Subtitle: proj.RootPath,
                Keywords: $"{proj.Name} {string.Join(' ', proj.Tags)} workspace open",
                Execute: () =>
                {
                    _session.SelectedProjectId = projectId;
                    _navigation.Navigate(NavigationPageKey.ProjectWorkspace);
                });

            yield return new CommandPaletteItem(
                Id: $"proj:doc:{projectId}",
                Category: "Project Doctor",
                Title: $"Analyze Project: {proj.Name}",
                Subtitle: proj.RootPath,
                Keywords: $"{proj.Name} doctor check dependencies security",
                Execute: () =>
                {
                    _session.DoctorTargetProjectId = projectId;
                    _session.DoctorTargetProjectPath = rootPath;
                    _navigation.Navigate(NavigationPageKey.ProjectDoctor);
                });

            foreach (var repo in proj.Repositories)
            {
                var repoId = repo.Id;
                yield return new CommandPaletteItem(
                    Id: $"repo:{projectId}:{repoId}",
                    Category: "Repositories",
                    Title: $"{proj.Name} / {repo.Name}",
                    Subtitle: $"{repo.Ide} — {repo.LocalPath}",
                    Keywords: $"{proj.Name} {repo.Name} {repo.Type} {repo.Ide} repo",
                    Execute: () =>
                    {
                        _session.SelectedProjectId = projectId;
                        _session.SelectedRepositoryId = repoId;
                        _navigation.Navigate(NavigationPageKey.ProjectWorkspace);
                    });
            }
        }

        foreach (var tool in _catalogue.GetAllTools())
        {
            var toolId = tool.Id;
            yield return new CommandPaletteItem(
                Id: $"tool:setup:{toolId}",
                Category: "Developer Tools",
                Title: $"Install / Update {tool.DisplayName}",
                Subtitle: $"WinGet: {tool.WinGetPackageId} ({tool.Category})",
                Keywords: $"{tool.Id} {tool.DisplayName} {tool.Category} install setup winget",
                Execute: () =>
                {
                    _session.SetupTargetToolId = toolId;
                    _navigation.Navigate(NavigationPageKey.SetupAssistant);
                });
        }
    }
}
