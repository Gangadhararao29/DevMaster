using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed partial class OverviewViewModel : ObservableObject
{
    private readonly IDevMasterStore _store;
    private readonly IDesktopSettingsService _desktopSettings;
    private readonly IOfflineModeProvider _offlineModeProvider;
    private readonly IWorkstationScanService _workstationScan;
    private readonly IRunManager _runManager;
    private readonly IDialogService _dialogService;
    private readonly ISampleProjectService _sampleService;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;
    private readonly WorkspaceSessionState _session;

    [ObservableProperty] private OperationState _scanState = OperationState.Idle;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _workstationHealthValue = "Not Scanned";
    [ObservableProperty] private string _workstationHealthDetail = "Click Scan Workstation to inspect installed tools";
    [ObservableProperty] private StatusTone _workstationHealthTone = StatusTone.Info;
    [ObservableProperty] private string _installedToolsValue = "-";
    [ObservableProperty] private string _missingToolsValue = "-";
    [ObservableProperty] private string _attentionRequiredValue = "-";
    [ObservableProperty] private string _activeProjectsValue = "0";
    [ObservableProperty] private string _runningProcessesValue = "0";
    [ObservableProperty] private string? _workspaceRootPath;
    [ObservableProperty] private bool _showSampleProjectOption = true;

    public ObservableCollection<ProjectRecord> RecentProjects { get; } = [];
    public ObservableCollection<RunSnapshot> ActiveRuns { get; } = [];
    public ObservableCollection<ScanHistoryEntry> RecentActivity { get; } = [];

    public bool HasRecentProjects => RecentProjects.Count > 0;
    public bool HasActiveRuns => ActiveRuns.Count > 0;
    public bool HasRecentActivity => RecentActivity.Count > 0;

    public OverviewViewModel(
        IDevMasterStore store,
        IDesktopSettingsService desktopSettings,
        IOfflineModeProvider offlineModeProvider,
        IWorkstationScanService workstationScan,
        IRunManager runManager,
        IDialogService dialogService,
        ISampleProjectService sampleService,
        INavigationService navigation,
        INotificationService notifications,
        WorkspaceSessionState session)
    {
        _store = store;
        _desktopSettings = desktopSettings;
        _offlineModeProvider = offlineModeProvider;
        _workstationScan = workstationScan;
        _runManager = runManager;
        _dialogService = dialogService;
        _sampleService = sampleService;
        _navigation = navigation;
        _notifications = notifications;
        _session = session;

        _runManager.ActiveRunsChanged += (_, _) =>
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is not null && !dispatcher.CheckAccess())
            {
                dispatcher.InvokeAsync(RefreshActiveRuns);
            }
            else
            {
                RefreshActiveRuns();
            }
        };

        _navigation.Navigated += async (_, key) =>
        {
            if (key == NavigationPageKey.Overview)
            {
                await LoadDashboardAsync();
            }
        };
    }

    [RelayCommand]
    public async Task LoadDashboardAsync()
    {
        var settings = await _desktopSettings.LoadAsync();
        WorkspaceRootPath = settings.WorkspaceRootPath;

        var projects = await _store.ListProjectsAsync();
        ActiveProjectsValue = projects.Count.ToString();
        ShowSampleProjectOption = projects.Count == 0;

        RecentProjects.Clear();
        foreach (var p in projects
            .OrderByDescending(x => x.IsFavourite)
            .ThenByDescending(x => x.LastOpenedAtUtc ?? DateTimeOffset.MinValue)
            .Take(5))
        {
            RecentProjects.Add(p);
        }

        var latestSnapshot = await _workstationScan.GetLatestPersistedScanAsync();
        if (latestSnapshot is not null)
        {
            ApplyWorkstationSnapshot(latestSnapshot);
            ScanState = OperationState.Cached;
        }
        else
        {
            WorkstationHealthValue = "Not Scanned";
            WorkstationHealthDetail = "Click Scan Workstation to inspect installed tools";
            WorkstationHealthTone = StatusTone.Info;
            InstalledToolsValue = "-";
            MissingToolsValue = "-";
            AttentionRequiredValue = "-";
            ScanState = OperationState.Idle;
        }

        var scans = await _store.ListScanHistoryAsync(limit: 8);
        RecentActivity.Clear();
        foreach (var s in scans) RecentActivity.Add(s);

        RefreshActiveRuns();

        OnPropertyChanged(nameof(HasRecentProjects));
        OnPropertyChanged(nameof(HasRecentActivity));
    }

    [RelayCommand]
    public async Task QuickScanWorkstationAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        ScanState = OperationState.Running;
        try
        {
            var offline = await _offlineModeProvider.IsOfflineAsync();
            var snapshot = await _workstationScan.ScanAndPersistAsync(forceRefresh: true, offline: offline);
            ApplyWorkstationSnapshot(snapshot);
            ScanState = snapshot.Bundle.Health.OverallStatus == HealthState.Healthy
                ? OperationState.Completed
                : OperationState.CompletedWithWarnings;

            var scans = await _store.ListScanHistoryAsync(limit: 8);
            RecentActivity.Clear();
            foreach (var s in scans) RecentActivity.Add(s);
            OnPropertyChanged(nameof(HasRecentActivity));

            _notifications.Notify("Scan complete", snapshot.Bundle.Health.Summary, WorkstationHealthTone);
        }
        catch (Exception ex)
        {
            ScanState = OperationState.Failed;
            _notifications.Notify("Scan failed", ex.Message, StatusTone.Danger);
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    public void OpenProjectWorkspace(ProjectRecord? project)
    {
        if (project is null) return;
        _session.SelectedProjectId = project.Id;
        _navigation.Navigate(NavigationPageKey.ProjectWorkspace);
    }

    [RelayCommand]
    public void AnalyzeProject(ProjectRecord? project)
    {
        if (project is null) return;
        _session.DoctorTargetProjectId = project.Id;
        _session.DoctorTargetProjectPath = project.RootPath;
        _navigation.Navigate(NavigationPageKey.ProjectDoctor);
    }

    [RelayCommand]
    public async Task StopRunAsync(RunSnapshot? run)
    {
        if (run is null) return;
        await _runManager.StopRunAsync(run.RunId);
        RefreshActiveRuns();
        _notifications.Notify("Process stopped", $"Stopped '{run.Label}'.", StatusTone.Info);
    }

    [RelayCommand]
    public async Task CreateProjectWizardAsync()
    {
        var created = await _dialogService.ShowProjectWizardAsync();
        if (created is null) return;

        var saved = await _store.CreateProjectAsync(created);
        _session.SelectedProjectId = saved.Id;
        _session.NotifyProjectsCatalogChanged();
        _navigation.Navigate(NavigationPageKey.ProjectWorkspace);
    }

    [RelayCommand]
    public async Task LoadSampleProjectAsync()
    {
        var res = await _sampleService.CreateSampleProjectAsync();
        _session.SelectedProjectId = res.Project.Id;
        _session.NotifyProjectsCatalogChanged();
        _navigation.Navigate(NavigationPageKey.ProjectWorkspace);
    }

    [RelayCommand] private void OpenWorkspaces() => _navigation.Navigate(NavigationPageKey.Workspaces);
    [RelayCommand] private void OpenSystemDoctor() => _navigation.Navigate(NavigationPageKey.SystemDoctor);
    [RelayCommand] private void OpenProjectDoctor() => _navigation.Navigate(NavigationPageKey.ProjectDoctor);
    [RelayCommand] private void OpenSetupAssistant() => _navigation.Navigate(NavigationPageKey.SetupAssistant);
    [RelayCommand] private void OpenProfiles() => _navigation.Navigate(NavigationPageKey.Profiles);
    [RelayCommand] private void OpenHistory() => _navigation.Navigate(NavigationPageKey.History);
    [RelayCommand] private void OpenReports() => _navigation.Navigate(NavigationPageKey.Reports);
    [RelayCommand] private void OpenActiveRuns() => _navigation.Navigate(NavigationPageKey.ActiveRuns);

    private void RefreshActiveRuns()
    {
        var active = _runManager.ListRuns()
            .Where(r => r.Status is RunStatus.Starting or RunStatus.Running or RunStatus.Stopping)
            .ToList();
        RunningProcessesValue = active.Count.ToString();
        ActiveRuns.Clear();
        foreach (var r in active) ActiveRuns.Add(r);
        OnPropertyChanged(nameof(HasActiveRuns));
    }

    private void ApplyWorkstationSnapshot(WorkstationScanSnapshot snapshot)
    {
        var bundle = snapshot.Bundle;
        var metrics = snapshot.Metrics;

        InstalledToolsValue = metrics.HealthyCount.ToString();
        MissingToolsValue = metrics.MissingCount.ToString();
        AttentionRequiredValue = metrics.AttentionCount.ToString();

        var timestampLabel = DateTimeOffset.TryParse(bundle.ScannedAt, out var parsed)
            ? parsed.LocalDateTime.ToString("g")
            : bundle.ScannedAt;
        var sourceTag = snapshot.IsRestoredFromHistory || bundle.FromCache ? "Cached" : "Fresh";

        WorkstationHealthValue = bundle.Health.OverallStatus.ToString();
        WorkstationHealthDetail = $"{bundle.Health.Summary} ({sourceTag} • {timestampLabel})";
        WorkstationHealthTone = bundle.Health.OverallStatus switch
        {
            HealthState.Healthy => StatusTone.Success,
            HealthState.Degraded => StatusTone.Warning,
            HealthState.Unhealthy => StatusTone.Danger,
            _ => StatusTone.Neutral
        };
    }
}
