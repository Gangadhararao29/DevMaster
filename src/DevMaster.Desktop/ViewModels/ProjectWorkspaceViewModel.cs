using System.Collections.ObjectModel;
using System.Windows.Documents;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed record ResourceGroupViewItem(string Title, IReadOnlyList<ResourceRecord> Resources);

public sealed class RunnableTargetViewItem
{
    public DiscoveredProject Project { get; }
    public ObservableCollection<string> Scripts { get; }
    public string? SelectedScript { get; set; }

    public RunnableTargetViewItem(DiscoveredProject project)
    {
        Project = project;
        Scripts = new ObservableCollection<string>(project.Scripts);
        SelectedScript = project.Scripts.FirstOrDefault();
    }

    public string DisplayTitle => string.IsNullOrWhiteSpace(Project.PackageManager)
        ? $"{Project.Name} ({Project.Note ?? Project.Kind})"
        : $"{Project.Name} ({Project.PackageManager})";
}

public sealed partial class ProjectWorkspaceViewModel : ObservableObject
{
    private readonly IDevMasterStore _store;
    private readonly IProjectDiscoveryService _discovery;
    private readonly IRepositoryReadmeService _readmeService;
    private readonly ILaunchToolDetector _toolDetector;
    private readonly ILaunchService _launchService;
    private readonly IRunCommandBuilder _commandBuilder;
    private readonly IRunManager _runManager;
    private readonly IDialogService _dialogService;
    private readonly IClipboardService _clipboard;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;
    private readonly WorkspaceSessionState _session;
    private readonly IThemeService _themeService;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private bool _isLoadingProject;

    [ObservableProperty]
    private ProjectRecord? _project;

    [ObservableProperty]
    private RepositoryRecord? _selectedRepository;

    [ObservableProperty]
    private EnvironmentRecord? _selectedEnvironment;

    [ObservableProperty]
    private string _readmeMode = "Preview";

    [ObservableProperty]
    private string _readmeContent = string.Empty;

    [ObservableProperty]
    private string _readmeHeaderText = "Repository README";

    [ObservableProperty]
    private string? _readmeStatusMessage;

    [ObservableProperty]
    private GlobalJsonRollForwardDiagnostic? _globalJsonDiagnostic;

    [ObservableProperty]
    private string _activeRightPanel = "Readme";

    public ObservableCollection<ProjectRecord> AllProjects { get; } = [];
    public ObservableCollection<RunnableTargetViewItem> RunnableTargets { get; } = [];
    public ObservableCollection<MarkdownOutlineItem> ReadmeOutline { get; } = [];
    public ObservableCollection<ResourceGroupViewItem> GroupedResources { get; } = [];

    public bool HasProject => Project is not null;
    public bool IsProductionEnvironment => SelectedEnvironment?.IsProduction == true;
    public bool IsPreviewMode => ReadmeMode == "Preview";
    public bool IsRawMode => ReadmeMode is "Source" or "Raw";
    public bool HasReadmeStatusMessage => !string.IsNullOrWhiteSpace(ReadmeStatusMessage);
    public bool ShowReadmePreview => IsPreviewMode && !HasReadmeStatusMessage;
    public bool ShowReadmeSource => IsRawMode && !HasReadmeStatusMessage;
    public bool HasReadmeOutline => ReadmeOutline.Count > 0;
    public bool IsReadmePanelActive => ActiveRightPanel == "Readme";
    public bool IsEnvironmentsPanelActive => ActiveRightPanel == "Environments";
    public FlowDocument? LatestRenderedDocument { get; private set; }

    public event EventHandler<MarkdownRenderOutput>? ReadmeRendered;

    public ProjectWorkspaceViewModel(
        IDevMasterStore store,
        IProjectDiscoveryService discovery,
        IRepositoryReadmeService readmeService,
        ILaunchToolDetector toolDetector,
        ILaunchService launchService,
        IRunCommandBuilder commandBuilder,
        IRunManager runManager,
        IDialogService dialogService,
        IClipboardService clipboard,
        INavigationService navigation,
        INotificationService notifications,
        WorkspaceSessionState session,
        IThemeService themeService)
    {
        _store = store;
        _discovery = discovery;
        _readmeService = readmeService;
        _toolDetector = toolDetector;
        _launchService = launchService;
        _commandBuilder = commandBuilder;
        _runManager = runManager;
        _dialogService = dialogService;
        _clipboard = clipboard;
        _navigation = navigation;
        _notifications = notifications;
        _session = session;
        _themeService = themeService;
        _themeService.ThemeChanged += OnThemeChanged;

        _navigation.Navigated += async (_, key) =>
        {
            if (key == NavigationPageKey.ProjectWorkspace)
            {
                try
                {
                    await LoadActiveProjectAsync();
                }
                catch (ObjectDisposedException)
                {
                    // Store/provider disposed during shutdown or test teardown.
                }
                catch (Exception ex)
                {
                    _notifications.Notify("Workspace load failed", ex.Message, StatusTone.Danger);
                }
            }
        };
    }

    partial void OnProjectChanged(ProjectRecord? value)
    {
        OnPropertyChanged(nameof(HasProject));
    }

    partial void OnSelectedRepositoryChanged(RepositoryRecord? value)
    {
        _session.SelectedRepositoryId = value?.Id;
        if (!_isLoadingProject)
        {
            _ = LoadRepositoryReadmeAsync();
        }
    }

    partial void OnSelectedEnvironmentChanged(EnvironmentRecord? value)
    {
        _session.SelectedEnvironmentId = value?.Id;
        OnPropertyChanged(nameof(IsProductionEnvironment));
        RebuildResourceGroups();
    }

    partial void OnReadmeModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsPreviewMode));
        OnPropertyChanged(nameof(IsRawMode));
        OnPropertyChanged(nameof(ShowReadmePreview));
        OnPropertyChanged(nameof(ShowReadmeSource));
    }

    partial void OnReadmeStatusMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasReadmeStatusMessage));
        OnPropertyChanged(nameof(ShowReadmePreview));
        OnPropertyChanged(nameof(ShowReadmeSource));
    }

    partial void OnActiveRightPanelChanged(string value)
    {
        OnPropertyChanged(nameof(IsReadmePanelActive));
        OnPropertyChanged(nameof(IsEnvironmentsPanelActive));
    }

    private async void OnThemeChanged(object? sender, bool isDarkTheme)
    {
        if (Project is null || SelectedRepository is null)
        {
            return;
        }

        try
        {
            await LoadRepositoryReadmeAsync();
        }
        catch (Exception ex)
        {
            _notifications.Notify("README refresh failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public async Task LoadActiveProjectAsync()
    {
        await _loadLock.WaitAsync();
        _isLoadingProject = true;
        try
        {
            var projects = await _store.ListProjectsAsync();
            AllProjects.Clear();
            foreach (var p in projects)
            {
                AllProjects.Add(p);
            }

            ProjectRecord? target = null;
            if (!string.IsNullOrWhiteSpace(_session.SelectedProjectId))
            {
                target = projects.FirstOrDefault(p => p.Id == _session.SelectedProjectId);
            }
            target ??= projects.FirstOrDefault();

            if (target is null)
            {
                Project = null;
                SelectedRepository = null;
                SelectedEnvironment = null;
                RunnableTargets.Clear();
                ReadmeOutline.Clear();
                OnPropertyChanged(nameof(HasReadmeOutline));
                GroupedResources.Clear();
                LatestRenderedDocument = null;
                return;
            }

            _session.SelectedProjectId = target.Id;
            Project = target;

            SelectedRepository = (!string.IsNullOrWhiteSpace(_session.SelectedRepositoryId)
                    ? target.Repositories.FirstOrDefault(r => r.Id == _session.SelectedRepositoryId)
                    : null)
                ?? target.Repositories.FirstOrDefault();

            SelectedEnvironment = (!string.IsNullOrWhiteSpace(_session.SelectedEnvironmentId)
                    ? target.Environments.FirstOrDefault(e => e.Id == _session.SelectedEnvironmentId)
                    : null)
                ?? target.Environments.OrderBy(e => e.Order).FirstOrDefault();

            GlobalJsonDiagnostic = await _toolDetector.CheckGlobalJsonAsync(target.RootPath);

            try
            {
                var runnables = await _discovery.DiscoverRunnableProjectsAsync(target.RootPath);
                RunnableTargets.Clear();
                foreach (var r in runnables.Where(r => r.CanRun))
                {
                    RunnableTargets.Add(new RunnableTargetViewItem(r));
                }
            }
            catch
            {
                RunnableTargets.Clear();
            }

            RebuildResourceGroups();
            await LoadRepositoryReadmeAsync();
        }
        finally
        {
            _isLoadingProject = false;
            _loadLock.Release();
        }
    }

    [RelayCommand]
    public async Task SwitchProjectAsync(ProjectRecord? selected)
    {
        if (selected is null || selected.Id == Project?.Id) return;
        _session.SelectedProjectId = selected.Id;
        await LoadActiveProjectAsync();
    }

    [RelayCommand]
    public void SelectEnvironment(EnvironmentRecord? env)
    {
        if (env is not null)
        {
            SelectedEnvironment = env;
        }
    }

    [RelayCommand]
    public void SetReadmeMode(string mode) => ReadmeMode = mode;

    [RelayCommand]
    public void SetRightPanel(string panel) =>
        ActiveRightPanel = string.Equals(panel, "Environments", StringComparison.OrdinalIgnoreCase)
            ? "Environments"
            : "Readme";

    [RelayCommand]
    public async Task LoadRepositoryReadmeAsync()
    {
        if (Project is null || SelectedRepository is null)
        {
            ReadmeHeaderText = "Repository README";
            ReadmeContent = string.Empty;
            ReadmeStatusMessage = "Select a repository to inspect its README documentation.";
            ReadmeOutline.Clear();
            OnPropertyChanged(nameof(HasReadmeOutline));
            LatestRenderedDocument = null;
            ReadmeRendered?.Invoke(this, new MarkdownRenderOutput(new FlowDocument(), []));
            return;
        }

        ReadmeHeaderText = $"{SelectedRepository.Name} — README";
        var result = await _readmeService.GetRepositoryReadmeAsync(Project.Id, SelectedRepository.Id);
        if (!result.Found || result.Content is null)
        {
            ReadmeContent = string.Empty;
            ReadmeStatusMessage = result.Message ?? "No README found.";
            ReadmeOutline.Clear();
            OnPropertyChanged(nameof(HasReadmeOutline));
            LatestRenderedDocument = null;
            ReadmeRendered?.Invoke(this, new MarkdownRenderOutput(new FlowDocument(), []));
            return;
        }

        ReadmeStatusMessage = null;
        ReadmeContent = result.Content;
        ReadmeHeaderText = $"{SelectedRepository.Name} — {result.RelativePath ?? result.FileName}";

        try
        {
            var rendered = await MarkdownRenderer.RenderAsync(
                result.Content,
                Project.Id,
                SelectedRepository.Id,
                _readmeService);

            ReadmeOutline.Clear();
            foreach (var item in rendered.Outline)
            {
                ReadmeOutline.Add(item);
            }
            OnPropertyChanged(nameof(HasReadmeOutline));
            LatestRenderedDocument = rendered.Document;
            ReadmeRendered?.Invoke(this, rendered);
        }
        catch (Exception ex)
        {
            LatestRenderedDocument = null;
            ReadmeStatusMessage = $"Markdown render fallback ({ex.Message})";
        }
    }

    [RelayCommand]
    public async Task OpenRepoInIdeAsync(RepositoryRecord? repo)
    {
        if (Project is null || repo is null) return;
        await ExecuteLaunchAsync("ide", new LaunchActionRequest(Project.Id, RepositoryId: repo.Id, Ide: repo.Ide));
    }

    [RelayCommand]
    public async Task ChooseIdeAndOpenAsync(RepositoryRecord? repo)
    {
        if (Project is null || repo is null) return;
        var chosen = await _dialogService.PickIdeAsync(repo.Name, repo.Ide);
        if (string.IsNullOrWhiteSpace(chosen)) return;

        if (chosen == "terminal")
        {
            await ExecuteLaunchAsync("terminal", new LaunchActionRequest(Project.Id, RepositoryId: repo.Id));
            return;
        }

        await ExecuteLaunchAsync("ide", new LaunchActionRequest(Project.Id, RepositoryId: repo.Id, Ide: chosen));
    }

    [RelayCommand]
    public async Task OpenRepoTerminalAsync(RepositoryRecord? repo)
    {
        if (Project is null || repo is null) return;
        await ExecuteLaunchAsync("terminal", new LaunchActionRequest(Project.Id, RepositoryId: repo.Id));
    }

    [RelayCommand]
    public async Task OpenRepoFolderAsync(RepositoryRecord? repo)
    {
        if (Project is null || repo is null) return;
        await ExecuteLaunchAsync("folder", new LaunchActionRequest(Project.Id, RepositoryId: repo.Id));
    }

    [RelayCommand]
    public async Task OpenRepoGitHubAsync(RepositoryRecord? repo)
    {
        if (Project is null || repo is null) return;
        await ExecuteLaunchAsync("github", new LaunchActionRequest(Project.Id, RepositoryId: repo.Id, Branch: repo.DefaultBranch));
    }

    [RelayCommand]
    public async Task OpenRootFolderAsync()
    {
        if (Project is null) return;
        await ExecuteLaunchAsync("folder", new LaunchActionRequest(Project.Id));
    }

    [RelayCommand]
    public async Task RunRepositoryCommandAsync(object? parameter)
    {
        if (Project is null || parameter is not CommandRecord cmd) return;
        var repo = Project.Repositories.FirstOrDefault(r => r.Commands.Any(c => c.Id == cmd.Id));
        if (repo is null) return;

        var prep = await _commandBuilder.PrepareRepositoryCommandAsync(Project.Id, repo.Id, cmd.Id, saveApproval: false);
        await ApproveAndStartRunAsync(prep, Project.Id, repo.Id, () =>
            _commandBuilder.PrepareRepositoryCommandAsync(Project.Id, repo.Id, cmd.Id, saveApproval: true));
    }

    [RelayCommand]
    public async Task RunDiscoveredTargetAsync(RunnableTargetViewItem? item)
    {
        if (Project is null || item is null) return;

        var prep = await _commandBuilder.PrepareRunnableProjectAsync(
            Project.Id,
            item.Project.FilePath,
            item.SelectedScript,
            saveApproval: false);

        await ApproveAndStartRunAsync(prep, Project.Id, null, () =>
            _commandBuilder.PrepareRunnableProjectAsync(
                Project.Id,
                item.Project.FilePath,
                item.SelectedScript,
                saveApproval: true));
    }

    [RelayCommand]
    public async Task LaunchResourceActionAsync(object? param)
    {
        if (Project is null || SelectedEnvironment is null || param is not Tuple<string, ResourceRecord> tuple)
        {
            return;
        }

        var (action, res) = tuple;
        await ExecuteLaunchAsync(action, new LaunchActionRequest(
            ProjectId: Project.Id,
            EnvironmentId: SelectedEnvironment.Id,
            ResourceId: res.Id,
            ConfirmedProduction: false));
    }

    [RelayCommand]
    public async Task ExecuteResourcePrimaryActionAsync(ResourceRecord? res)
    {
        if (Project is null || SelectedEnvironment is null || res is null) return;
        var action = res.Kind.ToLowerInvariant() switch
        {
            "url" or "cloud" => "url",
            "sql" => "ssms",
            "server" => "rdp",
            "folder" => "folder",
            _ => "url"
        };
        await ExecuteLaunchAsync(action, new LaunchActionRequest(Project.Id, SelectedEnvironment.Id, res.Id));
    }

    [RelayCommand]
    public async Task LaunchResourceIisAsync(ResourceRecord? res)
    {
        if (Project is null || SelectedEnvironment is null || res is null) return;
        await ExecuteLaunchAsync("iis", new LaunchActionRequest(Project.Id, SelectedEnvironment.Id, res.Id));
    }

    [RelayCommand]
    public async Task LaunchResourceFolderAsync(ResourceRecord? res)
    {
        if (Project is null || SelectedEnvironment is null || res is null) return;
        await ExecuteLaunchAsync("folder", new LaunchActionRequest(Project.Id, SelectedEnvironment.Id, res.Id));
    }

    [RelayCommand]
    public void CopyText(string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        _clipboard.TrySetText(value);
        _notifications.Notify("Copied", "Value copied to clipboard.", StatusTone.Info);
    }

    [RelayCommand]
    private async Task ScanProjectAsync()
    {
        var project = Project;
        if (project is null) return;

        try
        {
            var suggestion = await _discovery.DiscoverAsync(project.RootPath);
            _notifications.Notify(
                "Discovery complete",
                $"Found {suggestion.Repositories.Count} repos and {suggestion.RunnableProjects.Count(r => r.CanRun)} runnable targets in '{project.Name}'.",
                StatusTone.Info);
        }
        catch (Exception ex)
        {
            _notifications.Notify("Discovery failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    private void OpenProjectEditor()
    {
        _session.EditingProjectId = Project?.Id;
        _navigation.Navigate(NavigationPageKey.ProjectEditor);
    }

    [RelayCommand]
    private void OpenProjectDoctor()
    {
        if (Project is not null)
        {
            _session.DoctorTargetProjectId = Project.Id;
            _session.DoctorTargetProjectPath = Project.RootPath;
        }
        _navigation.Navigate(NavigationPageKey.ProjectDoctor);
    }

    [RelayCommand]
    private void BackToWorkspaces() => _navigation.Navigate(NavigationPageKey.Workspaces);

    private async Task ApproveAndStartRunAsync(
        RunCommandPreparationResult prep,
        string projectId,
        string? repoId,
        Func<Task<RunCommandPreparationResult>> saveApprovalCallback)
    {
        if (!prep.IsValid)
        {
            _notifications.Notify("Cannot run command", prep.Error ?? "Command is invalid.", StatusTone.Danger);
            return;
        }

        if (prep.RequiresApproval)
        {
            var approved = await _dialogService.RequestApprovalAsync(
                "Approve Command Execution",
                $"DevMaster requires one-time approval before executing '{prep.Label}'. Future runs with identical arguments and working directory reuse this SHA-256 approval.",
                prep.DisplayCommand,
                prep.WorkingDirectory);

            if (!approved)
            {
                return;
            }

            prep = await saveApprovalCallback();
            if (!prep.IsValid || prep.ApprovalKey is null)
            {
                _notifications.Notify("Approval failed", prep.Error ?? "Could not store command approval.", StatusTone.Danger);
                return;
            }
        }

        try
        {
            var run = await _runManager.StartRunAsync(new StartRunRequest(
                projectId,
                repoId,
                prep.Label,
                prep.Executable,
                prep.Arguments,
                prep.WorkingDirectory,
                prep.DisplayCommand,
                prep.ApprovalKey!));

            _session.SelectedRunId = run.RunId;
            _notifications.Notify("Process started", $"Running '{run.Label}' (PID {run.ProcessId}).", StatusTone.Success);
            _navigation.Navigate(NavigationPageKey.ActiveRuns);
        }
        catch (Exception ex)
        {
            _notifications.Notify("Run failed to start", ex.Message, StatusTone.Danger);
        }
    }

    private async Task ExecuteLaunchAsync(string action, LaunchActionRequest request)
    {
        try
        {
            var result = await _launchService.ExecuteAsync(action, request);
            if (result.RequiresProductionConfirmation)
            {
                var confirmed = await _dialogService.ConfirmAsync(
                    "Production Environment Action",
                    result.Message + "\n\nAre you sure you want to proceed against PRODUCTION?",
                    "Proceed Against PROD",
                    isDangerous: true);

                if (!confirmed) return;

                result = await _launchService.ExecuteAsync(action, request with { ConfirmedProduction = true });
            }

            _notifications.Notify(
                result.Succeeded ? "Launched" : "Launch failed",
                result.Message,
                result.Succeeded ? StatusTone.Success : StatusTone.Warning);
        }
        catch (Exception ex)
        {
            _notifications.Notify("Launch error", ex.Message, StatusTone.Danger);
        }
    }

    private void RebuildResourceGroups()
    {
        GroupedResources.Clear();
        if (SelectedEnvironment is null) return;

        (string Key, string Title)[] groups =
        [
            ("url", "Web & URLs"),
            ("sql", "SQL Databases"),
            ("server", "Servers & IIS"),
            ("folder", "Folders"),
            ("cloud", "Cloud"),
            ("other", "Others")
        ];

        foreach (var (key, title) in groups)
        {
            var matching = SelectedEnvironment.Resources
                .Where(r => r.Kind.Equals(key, StringComparison.OrdinalIgnoreCase) ||
                            (key == "other" && !new[] { "url", "sql", "server", "folder", "cloud" }.Contains(r.Kind, StringComparer.OrdinalIgnoreCase)))
                .ToList();

            if (matching.Count > 0)
            {
                GroupedResources.Add(new ResourceGroupViewItem(title, matching));
            }
        }
    }
}
