using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed partial class WorkspacesViewModel : ObservableObject
{
    private readonly IDevMasterStore _store;
    private readonly IDesktopSettingsService _desktopSettings;
    private readonly ISampleProjectService _sampleService;
    private readonly IProjectDiscoveryService _discoveryService;
    private readonly IDialogService _dialogService;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;
    private readonly WorkspaceSessionState _session;

    private List<ProjectRecord> _allProjects = [];

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _favouritesOnly;

    [ObservableProperty]
    private string _sortBy = "LastOpened";

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private ProjectRecord? _selectedProject;

    [ObservableProperty]
    private string? _workspaceRootPath;

    [ObservableProperty]
    private bool _isCompactGridView = true;

    public IReadOnlyList<string> SortOptions { get; } = ["LastOpened", "Name", "Repos", "Favourite"];

    public ObservableCollection<ProjectRecord> FilteredProjects { get; } = [];

    public bool HasNoProjects => !IsLoading && FilteredProjects.Count == 0;

    public bool ShowSampleProjectOption => _allProjects.Count == 0;

    public bool HasActiveFilter => FavouritesOnly || !string.IsNullOrWhiteSpace(SearchQuery);
    public bool HasWorkspaceRootPath => !string.IsNullOrWhiteSpace(WorkspaceRootPath);
    public string WorkspaceRootStatusText => HasWorkspaceRootPath ? WorkspaceRootPath! : "Not configured";

    public WorkspacesViewModel(
        IDevMasterStore store,
        IDesktopSettingsService desktopSettings,
        ISampleProjectService sampleService,
        IProjectDiscoveryService discoveryService,
        IDialogService dialogService,
        INavigationService navigation,
        INotificationService notifications,
        WorkspaceSessionState session)
    {
        _store = store;
        _desktopSettings = desktopSettings;
        _sampleService = sampleService;
        _discoveryService = discoveryService;
        _dialogService = dialogService;
        _navigation = navigation;
        _notifications = notifications;
        _session = session;

        _session.ProjectsCatalogChanged += async (_, _) => await LoadProjectsAsync();
        _navigation.Navigated += async (_, key) =>
        {
            if (key == NavigationPageKey.Workspaces)
            {
                await LoadProjectsAsync();
            }
        };
    }

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasActiveFilter));
        ApplyFilter();
    }

    partial void OnFavouritesOnlyChanged(bool value)
    {
        OnPropertyChanged(nameof(HasActiveFilter));
        ApplyFilter();
    }

    partial void OnSortByChanged(string value) => ApplyFilter();

    partial void OnWorkspaceRootPathChanged(string? value)
    {
        OnPropertyChanged(nameof(HasWorkspaceRootPath));
        OnPropertyChanged(nameof(WorkspaceRootStatusText));
    }

    [RelayCommand]
    private void ClearFilters()
    {
        SearchQuery = string.Empty;
        FavouritesOnly = false;
    }

    [RelayCommand]
    private void ImportWorkspaceRoot()
    {
        _session.SettingsCategory = "General";
        _navigation.Navigate(NavigationPageKey.Settings);
    }

    [RelayCommand]
    public async Task LoadProjectsAsync()
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            var settings = await _desktopSettings.LoadAsync();
            WorkspaceRootPath = settings.WorkspaceRootPath;
            var items = await _store.ListProjectsAsync();
            _allProjects = items.ToList();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            _notifications.Notify("Failed to load projects", ex.Message, StatusTone.Danger);
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(HasNoProjects));
            OnPropertyChanged(nameof(ShowSampleProjectOption));
        }
    }

    [RelayCommand]
    public async Task OpenWizardAsync()
    {
        var created = await _dialogService.ShowProjectWizardAsync();
        if (created is null) return;

        try
        {
            var saved = await _store.CreateProjectAsync(created);
            _session.SelectedProjectId = saved.Id;
            _session.NotifyProjectsCatalogChanged();
            _notifications.Notify("Project created", $"Added '{saved.Name}' to DevMaster.", StatusTone.Success);
            _navigation.Navigate(NavigationPageKey.ProjectWorkspace);
        }
        catch (Exception ex)
        {
            _notifications.Notify("Could not save project", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public async Task LoadSampleProjectAsync()
    {
        try
        {
            var result = await _sampleService.CreateSampleProjectAsync();
            _session.SelectedProjectId = result.Project.Id;
            _session.NotifyProjectsCatalogChanged();
            _notifications.Notify("Sample project created", result.Message, StatusTone.Success);
            _navigation.Navigate(NavigationPageKey.ProjectWorkspace);
        }
        catch (Exception ex)
        {
            _notifications.Notify("Sample creation failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public async Task OpenWorkspaceAsync(ProjectRecord? project)
    {
        var target = project ?? SelectedProject;
        if (target is null) return;

        _session.SelectedProjectId = target.Id;
        await _store.TouchProjectOpenedAsync(target.Id);
        _navigation.Navigate(NavigationPageKey.ProjectWorkspace);
    }

    [RelayCommand]
    public void EditProject(ProjectRecord? project)
    {
        var target = project ?? SelectedProject;
        _session.EditingProjectId = target?.Id;
        _navigation.Navigate(NavigationPageKey.ProjectEditor);
    }

    [RelayCommand]
    public void NewEmptyProjectInEditor()
    {
        _session.EditingProjectId = null;
        _navigation.Navigate(NavigationPageKey.ProjectEditor);
    }

    [RelayCommand]
    public async Task ToggleFavouriteAsync(ProjectRecord? project)
    {
        if (project is null) return;
        var nextFavourite = !project.IsFavourite;
        try
        {
            await _store.SetProjectFavouriteAsync(project.Id, nextFavourite);
            project.IsFavourite = nextFavourite;
            ApplyFilter();
        }
        catch (Exception ex)
        {
            _notifications.Notify("Favourite update failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public async Task DeleteProjectAsync(ProjectRecord? project)
    {
        if (project is null) return;

        var confirmed = await _dialogService.ConfirmAsync(
            "Delete Project",
            $"Remove '{project.Name}' from DevMaster? Files inside '{project.RootPath}' will NOT be deleted.",
            "Delete",
            isDangerous: true);

        if (!confirmed) return;

        try
        {
            await _store.DeleteProjectAsync(project.Id, project.Revision);
            if (_session.SelectedProjectId == project.Id) _session.SelectedProjectId = null;
            if (SelectedProject?.Id == project.Id) SelectedProject = null;
            _allProjects.RemoveAll(p => p.Id == project.Id);
            ApplyFilter();
            _session.NotifyProjectsCatalogChanged();
            _notifications.Notify("Project removed", $"Removed '{project.Name}' from DevMaster.", StatusTone.Success);
        }
        catch (Exception ex)
        {
            _notifications.Notify("Delete failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    private void OpenProjectWorkspace() => _navigation.Navigate(NavigationPageKey.ProjectWorkspace);

    [RelayCommand]
    private void OpenProjectEditor() => _navigation.Navigate(NavigationPageKey.ProjectEditor);

    [RelayCommand]
    private void RunProjectDoctor(ProjectRecord? project)
    {
        var target = project ?? SelectedProject;
        if (target is null) return;
        _session.DoctorTargetProjectId = target.Id;
        _session.DoctorTargetProjectPath = target.RootPath;
        _navigation.Navigate(NavigationPageKey.ProjectDoctor);
    }

    [RelayCommand]
    private void OpenProjectFolder(ProjectRecord? project)
    {
        var target = project ?? SelectedProject;
        if (target is null || !System.IO.Directory.Exists(target.RootPath)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = target.RootPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _notifications.Notify("Could not open folder", ex.Message, StatusTone.Warning);
        }
    }

    private void ApplyFilter()
    {
        IEnumerable<ProjectRecord> query = _allProjects;

        if (FavouritesOnly)
        {
            query = query.Where(p => p.IsFavourite);
        }

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            var q = SearchQuery.Trim();
            query = query.Where(p =>
                p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.RootPath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                p.Repositories.Any(r =>
                    r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    r.Type.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        query = SortBy switch
        {
            "Name" => query.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            "Repos" => query.OrderByDescending(p => p.Repositories.Count).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            "Favourite" => query.OrderByDescending(p => p.IsFavourite).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            _ => query.OrderByDescending(p => p.LastOpenedAtUtc ?? DateTimeOffset.MinValue)
                      .ThenByDescending(p => p.IsFavourite)
                      .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
        };

        FilteredProjects.Clear();
        foreach (var item in query)
        {
            FilteredProjects.Add(item);
        }

        if (SelectedProject is null || FilteredProjects.All(p => p.Id != SelectedProject.Id))
        {
            SelectedProject = FilteredProjects.FirstOrDefault();
        }

        OnPropertyChanged(nameof(HasNoProjects));
    }
}
