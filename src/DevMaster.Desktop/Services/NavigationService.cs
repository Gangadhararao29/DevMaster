using DevMaster.Core.Enums;

namespace DevMaster.Desktop.Services;

public sealed record NavigationDescriptor(
    NavigationPageKey Key,
    string Title,
    string Description,
    string Group);

public interface INavigationService
{
    NavigationPageKey CurrentPage { get; }
    NavigationDescriptor CurrentDescriptor { get; }
    IReadOnlyList<NavigationDescriptor> Pages { get; }
    event EventHandler<NavigationPageKey>? Navigated;
    void Navigate(NavigationPageKey pageKey);
    bool TryNavigateByName(string? pageName);
}

/// <summary>
/// Manages page navigation across the 11 DevMaster desktop screens.
/// </summary>
public sealed class NavigationService : INavigationService
{
    private static readonly IReadOnlyList<NavigationDescriptor> AllPages =
    [
        new(NavigationPageKey.Overview, "Overview", "Workstation health, recent projects, active runs, and quick actions.", "OVERVIEW"),
        new(NavigationPageKey.Workspaces, "Workspaces", "Browse, create, and manage developer projects and root folders.", "PROJECTS"),
        new(NavigationPageKey.ProjectWorkspace, "Project Workspace", "Inspect repositories, documentation, launch targets, and environment resources.", "PROJECTS"),
        new(NavigationPageKey.ProjectEditor, "Project Editor", "Configure project details, repositories, folders, environments, and resources.", "PROJECTS"),
        new(NavigationPageKey.ActiveRuns, "Active Runs", "Monitor live process consoles, output streams, and Job Object process trees.", "PROJECTS"),
        new(NavigationPageKey.SystemDoctor, "System Doctor", "Inspect installed SDKs, CLI tools, PATH diagnostics, and release feeds.", "ENVIRONMENT"),
        new(NavigationPageKey.ProjectDoctor, "Project Doctor", "Run read-only project requirements, dependency inventory, and security checks.", "ENVIRONMENT"),
        new(NavigationPageKey.SetupAssistant, "Setup Assistant", "Verify package availability, approve remediation plans, and install or update tools.", "ENVIRONMENT"),
        new(NavigationPageKey.Profiles, "Profiles", "Evaluate built-in and custom workstation readiness profiles.", "ENVIRONMENT"),
        new(NavigationPageKey.History, "History", "Review past workstation scans, project checks, installations, and scan diffs.", "ACTIVITY"),
        new(NavigationPageKey.Reports, "Reports", "Export diagnostic reports, WinGet DSC YAML, and team environment manifests.", "ACTIVITY"),
        new(NavigationPageKey.Settings, "Settings", "Configure appearance, tool overrides, storage, imports/exports, and diagnostics.", "SETTINGS")
    ];

    public NavigationPageKey CurrentPage { get; private set; } = NavigationPageKey.Overview;

    public NavigationDescriptor CurrentDescriptor =>
        AllPages.First(p => p.Key == CurrentPage);

    public IReadOnlyList<NavigationDescriptor> Pages => AllPages;

    public event EventHandler<NavigationPageKey>? Navigated;

    public void Navigate(NavigationPageKey pageKey)
    {
        if (CurrentPage == pageKey && Navigated is null)
        {
            return;
        }

        CurrentPage = pageKey;
        Navigated?.Invoke(this, pageKey);
    }

    public bool TryNavigateByName(string? pageName)
    {
        if (string.IsNullOrWhiteSpace(pageName))
        {
            return false;
        }

        if (Enum.TryParse<NavigationPageKey>(pageName.Trim(), ignoreCase: true, out var parsed))
        {
            Navigate(parsed);
            return true;
        }

        return false;
    }
}
