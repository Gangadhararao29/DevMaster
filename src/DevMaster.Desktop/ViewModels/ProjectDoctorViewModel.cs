using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed partial class ProjectDoctorViewModel : ObservableObject
{
    private readonly IToolScanner _scanner;
    private readonly IOfflineModeProvider _offlineModeProvider;
    private readonly IProjectAnalyzer _analyzer;
    private readonly IProjectDependencyAnalyzer _depAnalyzer;
    private readonly IDependencyExecutionService _depExecution;
    private readonly IDevMasterStore _store;
    private readonly IFolderPicker _folderPicker;
    private readonly IDialogService _dialogService;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;
    private readonly WorkspaceSessionState _session;

    [ObservableProperty] private string _targetFolder = string.Empty;
    [ObservableProperty] private ProjectRecord? _selectedSavedProject;
    [ObservableProperty] private bool _offlineMode;
    [ObservableProperty] private OperationState _analysisState = OperationState.Idle;
    [ObservableProperty] private bool _isAnalyzing;
    [ObservableProperty] private bool _isExecutingAction;
    [ObservableProperty] private ProjectAnalysisReport? _analysisReport;
    [ObservableProperty] private DependencyAnalysisReport? _dependencyReport;
    [ObservableProperty] private DependencyExecutionPlan? _executionPlan;
    [ObservableProperty] private string _dependencySearchQuery = string.Empty;
    [ObservableProperty] private string _selectedEcosystemFilter = "All";
    [ObservableProperty] private string _selectedDependencyStatusFilter = "All";
    [ObservableProperty] private StatusTone _securityAuditTone = StatusTone.Neutral;
    [ObservableProperty] private string _securityAuditBadgeText = "Not Audited";

    public IReadOnlyList<string> EcosystemFilters { get; } = ["All", "NodeJs", "DotNet"];
    public IReadOnlyList<string> DependencyStatusFilters { get; } = ["All", "Outdated", "Deprecated", "UpToDate", "MissingLockfile", "Unknown"];

    private CancellationTokenSource? _analysisCts;
    private int _analysisVersion;
    [ObservableProperty] private string _statusHeadline = "Select a saved project or browse a folder to inspect.";
    [ObservableProperty] private StatusTone _headlineTone = StatusTone.Neutral;

    public ObservableCollection<ProjectRecord> SavedProjects { get; } = [];
    public ObservableCollection<RequirementCheckRow> RequirementChecks { get; } = [];
    public ObservableCollection<NormalizedDependency> FilteredDependencies { get; } = [];
    public ObservableCollection<NormalizedDependency> OutdatedDependencies { get; } = [];
    public ObservableCollection<VulnerabilityFinding> Vulnerabilities { get; } = [];
    public ObservableCollection<DependencyExecutionAction> ExecutionActions { get; } = [];

    public bool CanAnalyze => !IsAnalyzing && !IsExecutingAction;
    public bool CanExecuteAction => !IsAnalyzing && !IsExecutingAction;
    public bool IsBusy => IsAnalyzing || IsExecutingAction;
    public bool HasAnalysis => AnalysisReport is not null;
    public bool HasDependencies => DependencyReport is not null;
    public bool HasNoRequirements => HasAnalysis && !IsAnalyzing && RequirementChecks.Count == 0;
    public bool CanFixMismatches => AnalysisReport is { Ready: false };

    public ProjectDoctorViewModel(
        IToolScanner scanner,
        IOfflineModeProvider offlineModeProvider,
        IProjectAnalyzer analyzer,
        IProjectDependencyAnalyzer depAnalyzer,
        IDependencyExecutionService depExecution,
        IDevMasterStore store,
        IFolderPicker folderPicker,
        IDialogService dialogService,
        INavigationService navigation,
        INotificationService notifications,
        WorkspaceSessionState session)
    {
        _scanner = scanner;
        _offlineModeProvider = offlineModeProvider;
        _analyzer = analyzer;
        _depAnalyzer = depAnalyzer;
        _depExecution = depExecution;
        _store = store;
        _folderPicker = folderPicker;
        _dialogService = dialogService;
        _navigation = navigation;
        _notifications = notifications;
        _session = session;

        _navigation.Navigated += async (_, key) =>
        {
            if (key == NavigationPageKey.ProjectDoctor)
            {
                await InitializeAsync();
            }
        };
    }

    partial void OnSelectedSavedProjectChanged(ProjectRecord? value)
    {
        if (value is not null && !string.Equals(TargetFolder, value.RootPath, StringComparison.OrdinalIgnoreCase))
        {
            TargetFolder = value.RootPath;
        }
    }

    partial void OnIsAnalyzingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanAnalyze));
        OnPropertyChanged(nameof(CanExecuteAction));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(HasNoRequirements));
    }

    partial void OnIsExecutingActionChanged(bool value)
    {
        OnPropertyChanged(nameof(CanAnalyze));
        OnPropertyChanged(nameof(CanExecuteAction));
        OnPropertyChanged(nameof(IsBusy));
    }

    partial void OnDependencySearchQueryChanged(string value) => ApplyDependencyFilter();
    partial void OnSelectedEcosystemFilterChanged(string value) => ApplyDependencyFilter();
    partial void OnSelectedDependencyStatusFilterChanged(string value) => ApplyDependencyFilter();

    [RelayCommand]
    public async Task InitializeAsync()
    {
        var projects = await _store.ListProjectsAsync();
        SavedProjects.Clear();
        foreach (var p in projects) SavedProjects.Add(p);

        if (!string.IsNullOrWhiteSpace(_session.DoctorTargetProjectPath))
        {
            var requestedPath = _session.DoctorTargetProjectPath!;
            var requestedId = _session.DoctorTargetProjectId;
            _session.DoctorTargetProjectPath = null;
            _session.DoctorTargetProjectId = null;

            TargetFolder = requestedPath;
            SelectedSavedProject = SavedProjects.FirstOrDefault(p =>
                p.Id == requestedId ||
                p.RootPath.Equals(TargetFolder, StringComparison.OrdinalIgnoreCase));
            await AnalyzeAllAsync();
        }
        else if (string.IsNullOrWhiteSpace(TargetFolder) && SavedProjects.Count > 0)
        {
            SelectedSavedProject = SavedProjects[0];
            TargetFolder = SavedProjects[0].RootPath;
        }
    }

    [RelayCommand]
    public async Task BrowseFolderAsync()
    {
        var picked = await _folderPicker.PickFolderAsync(TargetFolder);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            TargetFolder = picked;
            await AnalyzeAllAsync();
        }
    }

    [RelayCommand]
    public void CancelAnalysis()
    {
        _analysisCts?.Cancel();
    }

    [RelayCommand]
    public async Task AnalyzeAllAsync()
    {
        var targetPath = TargetFolder.Trim();
        var targetProjectId = SelectedSavedProject?.Id;

        if (string.IsNullOrWhiteSpace(targetPath) || !Directory.Exists(targetPath))
        {
            _notifications.Notify("Invalid folder", "Select an existing project directory to check.", StatusTone.Warning);
            return;
        }

        _analysisCts?.Cancel();
        _analysisCts?.Dispose();
        _analysisCts = new CancellationTokenSource();
        var ct = _analysisCts.Token;
        var version = Interlocked.Increment(ref _analysisVersion);

        // Reset previous results immediately so stale data can never be mistaken for current results.
        AnalysisReport = null;
        DependencyReport = null;
        ExecutionPlan = null;
        RequirementChecks.Clear();
        FilteredDependencies.Clear();
        OutdatedDependencies.Clear();
        Vulnerabilities.Clear();
        ExecutionActions.Clear();
        SecurityAuditTone = StatusTone.Neutral;
        SecurityAuditBadgeText = "Auditing...";
        OnPropertyChanged(nameof(HasAnalysis));
        OnPropertyChanged(nameof(HasDependencies));
        OnPropertyChanged(nameof(HasNoRequirements));
        OnPropertyChanged(nameof(CanFixMismatches));

        IsAnalyzing = true;
        AnalysisState = OperationState.Running;
        StatusHeadline = "Analyzing project requirements, manifests, and dependencies...";
        HeadlineTone = StatusTone.Info;
        try
        {
            var offline = OfflineMode || await _offlineModeProvider.IsOfflineAsync(ct);
            var scan = await _scanner.ScanAllAsync(forceRefresh: false, offline, ct);
            var analysis = await _analyzer.AnalyzeAsync(targetPath, scan.Tools, ct);
            if (version != _analysisVersion) return;

            AnalysisReport = analysis;

            RequirementChecks.Clear();
            foreach (var r in analysis.Checks) RequirementChecks.Add(r);
            OnPropertyChanged(nameof(HasAnalysis));
            OnPropertyChanged(nameof(HasNoRequirements));

            await _store.InsertScanHistoryAsync(new ScanHistoryEntry(
                Id: $"chk-proj-{Guid.NewGuid():N}"[..18],
                ScannedAt: analysis.AnalyzedAt,
                Kind: "project-check",
                ProjectPath: analysis.ProjectPath,
                ProjectName: analysis.ProjectName,
                Ready: analysis.Ready,
                Summary: $"{analysis.Checks.Count(c => c.Status == RequirementStatus.Satisfied)}/{analysis.Checks.Count} requirements satisfied",
                PayloadJson: JsonSerializer.Serialize(analysis),
                ProjectId: targetProjectId), ct);

            var depReport = await _depAnalyzer.AnalyzeAsync(targetPath, offline, ct);
            if (version != _analysisVersion) return;

            DependencyReport = depReport;

            OutdatedDependencies.Clear();
            foreach (var d in depReport.Dependencies.Where(d => d.Status is DependencyStatus.Outdated or DependencyStatus.Deprecated))
            {
                OutdatedDependencies.Add(d);
            }

            Vulnerabilities.Clear();
            foreach (var v in depReport.Vulnerabilities) Vulnerabilities.Add(v);

            ApplyDependencyFilter();

            ExecutionPlan = _depExecution.BuildPlan(depReport);
            ExecutionActions.Clear();
            foreach (var act in ExecutionPlan.Actions) ExecutionActions.Add(act);

            (SecurityAuditBadgeText, SecurityAuditTone) = depReport.AuditStatus switch
            {
                VulnerabilityAuditStatus.Clean => ("Clean", StatusTone.Success),
                VulnerabilityAuditStatus.VulnerabilitiesFound => (
                    depReport.Summary.CriticalOrHighVulnerabilities > 0 ? "Critical/High Found" : "Vulnerabilities Found",
                    depReport.Summary.CriticalOrHighVulnerabilities > 0 ? StatusTone.Danger : StatusTone.Warning),
                VulnerabilityAuditStatus.IncompleteAnalysis => ("Incomplete Analysis", StatusTone.Warning),
                VulnerabilityAuditStatus.ScanUnavailable => ("Scan Unavailable", StatusTone.Warning),
                VulnerabilityAuditStatus.SkippedOffline => ("Skipped Offline", StatusTone.Info),
                _ => ("Unknown", StatusTone.Neutral)
            };

            StatusHeadline = analysis.Ready
                ? $"Project '{analysis.ProjectName}' meets all workstation runtime requirements."
                : $"Project '{analysis.ProjectName}' has {analysis.Checks.Count(c => c.Status != RequirementStatus.Satisfied)} unmet requirement(s).";

            // Never show a green status when requirements fail or security audit is not clean.
            HeadlineTone = !analysis.Ready
                ? StatusTone.Danger
                : depReport.AuditStatus switch
                {
                    VulnerabilityAuditStatus.VulnerabilitiesFound when depReport.Summary.CriticalOrHighVulnerabilities > 0 => StatusTone.Danger,
                    VulnerabilityAuditStatus.VulnerabilitiesFound => StatusTone.Warning,
                    VulnerabilityAuditStatus.IncompleteAnalysis or VulnerabilityAuditStatus.ScanUnavailable or VulnerabilityAuditStatus.SkippedOffline => StatusTone.Warning,
                    VulnerabilityAuditStatus.Clean => StatusTone.Success,
                    _ => StatusTone.Warning
                };

            AnalysisState = offline
                ? OperationState.Offline
                : HeadlineTone == StatusTone.Success
                    ? OperationState.Completed
                    : OperationState.CompletedWithWarnings;

            OnPropertyChanged(nameof(HasAnalysis));
            OnPropertyChanged(nameof(HasDependencies));
            OnPropertyChanged(nameof(CanFixMismatches));
        }
        catch (OperationCanceledException)
        {
            if (version == _analysisVersion)
            {
                AnalysisState = OperationState.Cancelled;
                StatusHeadline = "Project analysis cancelled.";
                HeadlineTone = StatusTone.Warning;
                SecurityAuditTone = StatusTone.Neutral;
                SecurityAuditBadgeText = "Cancelled";
            }
        }
        catch (Exception ex)
        {
            if (version == _analysisVersion)
            {
                AnalysisState = OperationState.Failed;
                StatusHeadline = $"Project analysis failed: {ex.Message}";
                HeadlineTone = StatusTone.Danger;
                SecurityAuditTone = StatusTone.Danger;
                SecurityAuditBadgeText = "Failed";
                _notifications.Notify("Project check failed", ex.Message, StatusTone.Danger);
            }
        }
        finally
        {
            if (version == _analysisVersion)
            {
                IsAnalyzing = false;
            }
        }
    }

    [RelayCommand]
    public void FixRequirementInSetupAssistant(RequirementCheckRow? row)
    {
        if (row is not null)
        {
            _session.SetupTargetToolId = row.Requirement.ToolId;
        }
        _session.DoctorTargetProjectPath = TargetFolder;
        _navigation.Navigate(NavigationPageKey.SetupAssistant);
    }

    [RelayCommand]
    public async Task ExecuteDependencyActionAsync(DependencyExecutionAction? action)
    {
        if (action is null || IsExecutingAction || IsAnalyzing) return;
        if (ExecutionPlan is not null &&
            DateTimeOffset.TryParse(ExecutionPlan.ExpiresAt, out var expiresAt) &&
            DateTimeOffset.UtcNow > expiresAt)
        {
            _notifications.Notify(
                "Plan expired",
                "This dependency remediation plan has expired. Re-analyze the project to generate a fresh plan.",
                StatusTone.Warning);
            return;
        }

        if (!action.CanAutoExecute)
        {
            _notifications.Notify("Manual step required", action.ReasonUnavailable ?? "Review command manually.", StatusTone.Warning);
            return;
        }

        var approved = await _dialogService.RequestApprovalAsync(
            $"Update Package: {action.PackageName}",
            $"Approve running {action.PackageManager} update for '{action.PackageName}' in '{action.WorkingDirectory}'.",
            action.DisplayCommand,
            action.WorkingDirectory,
            action.BreakingChangeWarning,
            "Approve & Execute");

        if (!approved) return;

        IsExecutingAction = true;
        StatusHeadline = $"Executing {action.PackageManager} update for '{action.PackageName}'...";
        HeadlineTone = StatusTone.Info;
        try
        {
            var result = ExecutionPlan is not null
                ? await _depExecution.ExecuteActionAsync(ExecutionPlan, action, approved: true)
                : await _depExecution.ExecuteActionAsync(action, approved: true);

            if (result.Status == "succeeded")
            {
                _notifications.Notify(
                    "Package updated",
                    result.Logs.LastOrDefault() ?? "Update succeeded.",
                    StatusTone.Success);
                IsExecutingAction = false;
                await AnalyzeAllAsync();
            }
            else
            {
                StatusHeadline = $"Package update failed for '{action.PackageName}'.";
                HeadlineTone = StatusTone.Danger;
                _notifications.Notify(
                    "Package update failed",
                    result.Logs.LastOrDefault() ?? result.Status,
                    StatusTone.Danger);
            }
        }
        catch (OperationCanceledException)
        {
            StatusHeadline = $"Package update cancelled for '{action.PackageName}'.";
            HeadlineTone = StatusTone.Warning;
        }
        catch (Exception ex)
        {
            StatusHeadline = $"Package update failed: {ex.Message}";
            HeadlineTone = StatusTone.Danger;
            _notifications.Notify("Package update failed", ex.Message, StatusTone.Danger);
        }
        finally
        {
            IsExecutingAction = false;
        }
    }

    private void ApplyDependencyFilter()
    {
        FilteredDependencies.Clear();
        if (DependencyReport is null) return;

        IEnumerable<NormalizedDependency> items = DependencyReport.Dependencies;
        if (!string.Equals(SelectedEcosystemFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            items = items.Where(d => d.Ecosystem.ToString().Equals(SelectedEcosystemFilter, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.Equals(SelectedDependencyStatusFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            items = items.Where(d => d.Status.ToString().Equals(SelectedDependencyStatusFilter, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(DependencySearchQuery))
        {
            var q = DependencySearchQuery.Trim();
            items = items.Where(d =>
                d.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                d.SourceManifest.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var d in items) FilteredDependencies.Add(d);
    }
}
