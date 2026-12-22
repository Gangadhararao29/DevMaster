using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed partial class SetupAssistantViewModel : ObservableObject
{
    private readonly IToolCatalogue _catalogue;
    private readonly IToolScanner _scanner;
    private readonly IWorkstationScanService _workstationScan;
    private readonly IVersionCatalogProvider _versionCatalog;
    private readonly IOfflineModeProvider _offlineModeProvider;
    private readonly IProjectAnalyzer _projectAnalyzer;
    private readonly IPlanGenerator _planGenerator;
    private readonly IWinGetActionExecutor _executor;
    private readonly IDevMasterStore _store;
    private readonly IDialogService _dialogService;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;
    private readonly WorkspaceSessionState _session;

    [ObservableProperty] private ToolDefinition? _selectedTool;
    [ObservableProperty] private string _targetVersion = string.Empty;
    [ObservableProperty] private VersionCatalogSnapshot? _catalogSnapshot;
    [ObservableProperty] private VersionCatalogEntry? _selectedCatalogVersion;
    [ObservableProperty] private bool _isLoadingVersions;
    [ObservableProperty] private string _actionKind = "install";
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private PackageAvailabilityResult? _availability;
    [ObservableProperty] private RemediationPlan? _currentPlan;
    [ObservableProperty] private PlanAction? _selectedAction;
    [ObservableProperty] private string _progressMessage = string.Empty;
    [ObservableProperty] private string _selectedActionCommandPreview = string.Empty;
    [ObservableProperty] private bool _canRetrySelectedAction;

    private CancellationTokenSource? _executionCts;
    private CancellationTokenSource? _versionCts;

    public IReadOnlyList<ToolDefinition> AvailableTools { get; }
    public ObservableCollection<VersionCatalogEntry> CatalogVersions { get; } = [];
    public ObservableCollection<VersionOptionItem> VersionOptions { get; } = [];
    public ObservableCollection<PlanAction> PlanActions { get; } = [];
    public ObservableCollection<string> SelectedActionLogs { get; } = [];

    public sealed record VersionOptionItem(string Version, string Tag, StatusTone TagTone);

    public SetupAssistantViewModel(
        IToolCatalogue catalogue,
        IToolScanner scanner,
        IWorkstationScanService workstationScan,
        IVersionCatalogProvider versionCatalog,
        IOfflineModeProvider offlineModeProvider,
        IProjectAnalyzer projectAnalyzer,
        IPlanGenerator planGenerator,
        IWinGetActionExecutor executor,
        IDevMasterStore store,
        IDialogService dialogService,
        INavigationService navigation,
        INotificationService notifications,
        WorkspaceSessionState session)
    {
        _catalogue = catalogue;
        _scanner = scanner;
        _workstationScan = workstationScan;
        _versionCatalog = versionCatalog;
        _offlineModeProvider = offlineModeProvider;
        _projectAnalyzer = projectAnalyzer;
        _planGenerator = planGenerator;
        _executor = executor;
        _store = store;
        _dialogService = dialogService;
        _navigation = navigation;
        _notifications = notifications;
        _session = session;

        AvailableTools = _catalogue.GetAllTools().Where(t => t.IsTrackableInSystemDoctor).ToList();
        SelectedTool = AvailableTools.FirstOrDefault();

        _navigation.Navigated += (_, key) =>
        {
            if (key == NavigationPageKey.SetupAssistant && !string.IsNullOrWhiteSpace(_session.SetupTargetToolId))
            {
                var target = AvailableTools.FirstOrDefault(t => t.Id.Equals(_session.SetupTargetToolId, StringComparison.OrdinalIgnoreCase));
                if (target is not null)
                {
                    SelectedTool = target;
                    GenerateSingleToolPlan();
                }
            }
        };
    }

    partial void OnSelectedCatalogVersionChanged(VersionCatalogEntry? value)
    {
        if (value is not null)
        {
            TargetVersion = value.Version;
        }
    }

    partial void OnSelectedToolChanged(ToolDefinition? value)
    {
        CatalogVersions.Clear();
        VersionOptions.Clear();
        CatalogSnapshot = null;
        SelectedCatalogVersion = null;
        TargetVersion = string.Empty;
    }

    [RelayCommand]
    public async Task LoadAvailableVersionsAsync()
    {
        if (SelectedTool is null) return;
        _versionCts?.Cancel();
        _versionCts?.Dispose();
        _versionCts = new CancellationTokenSource();
        var ct = _versionCts.Token;

        IsLoadingVersions = true;
        try
        {
            var offline = await _offlineModeProvider.IsOfflineAsync(ct);
            var snapshot = await _versionCatalog.GetCatalogAsync(SelectedTool.Id, forceRefresh: false, offline: offline, ct);
            if (!ct.IsCancellationRequested)
            {
                CatalogSnapshot = snapshot;
                CatalogVersions.Clear();
                VersionOptions.Clear();
                foreach (var v in snapshot.AvailableVersions)
                {
                    CatalogVersions.Add(v);
                    var (tag, tone) = GetVersionTag(v, snapshot);
                    VersionOptions.Add(new VersionOptionItem(v.Version, tag, tone));
                }
                if (!string.IsNullOrWhiteSpace(snapshot.RecommendedVersion) && string.IsNullOrWhiteSpace(TargetVersion))
                {
                    TargetVersion = snapshot.RecommendedVersion;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsLoadingVersions = false;
        }
    }

    private static (string Tag, StatusTone Tone) GetVersionTag(VersionCatalogEntry entry, VersionCatalogSnapshot snapshot)
    {
        if (!string.IsNullOrWhiteSpace(snapshot.LatestLtsVersion) &&
            string.Equals(entry.Version, snapshot.LatestLtsVersion, StringComparison.OrdinalIgnoreCase))
        {
            return ("Latest LTS", StatusTone.Success);
        }

        if (!string.IsNullOrWhiteSpace(snapshot.LatestStableVersion) &&
            string.Equals(entry.Version, snapshot.LatestStableVersion, StringComparison.OrdinalIgnoreCase))
        {
            return ("Latest Stable", StatusTone.Info);
        }

        if (!string.IsNullOrWhiteSpace(snapshot.RecommendedVersion) &&
            string.Equals(entry.Version, snapshot.RecommendedVersion, StringComparison.OrdinalIgnoreCase))
        {
            return ("Recommended", StatusTone.Accent);
        }

        return (entry.Channel.ToString(), StatusTone.Neutral);
    }

    [RelayCommand]
    public void SelectLatestLtsVersion()
    {
        if (!string.IsNullOrWhiteSpace(CatalogSnapshot?.LatestLtsVersion))
        {
            TargetVersion = CatalogSnapshot.LatestLtsVersion;
        }
    }

    [RelayCommand]
    public void SelectLatestStableVersion()
    {
        if (!string.IsNullOrWhiteSpace(CatalogSnapshot?.LatestStableVersion))
        {
            TargetVersion = CatalogSnapshot.LatestStableVersion;
        }
    }

    partial void OnSelectedActionChanged(PlanAction? value)
    {
        SelectedActionLogs.Clear();
        if (value is not null)
        {
            foreach (var l in value.Logs) SelectedActionLogs.Add(l);
            SelectedActionCommandPreview = $"{value.Command.Executable} {string.Join(' ', value.Command.Args)}".Trim();
            CanRetrySelectedAction = value.Status is PlanActionStatus.Failed or PlanActionStatus.Cancelled;
        }
        else
        {
            SelectedActionCommandPreview = string.Empty;
            CanRetrySelectedAction = false;
        }
    }

    [RelayCommand]
    public async Task CheckAvailabilityAsync()
    {
        if (SelectedTool is null) return;
        IsWorking = true;
        ProgressMessage = $"Checking WinGet availability for {SelectedTool.DisplayName}...";
        try
        {
            if (SelectedTool.InstallStrategy == InstallStrategy.NpmGlobal &&
                string.IsNullOrWhiteSpace(SelectedTool.WinGetPackageId))
            {
                var pkg = string.IsNullOrWhiteSpace(SelectedTool.NpmPackageName) ? SelectedTool.Id : SelectedTool.NpmPackageName;
                Availability = new PackageAvailabilityResult(
                    pkg,
                    true,
                    "npm",
                    null,
                    $"Installed via global npm package '{pkg}'.");
            }
            else
            {
                Availability = await _executor.CheckAvailabilityAsync(SelectedTool.WinGetPackageId);
            }
            _notifications.Notify(
                Availability.Available ? "Package Available" : "Package Check",
                Availability.Message,
                Availability.Available ? StatusTone.Success : StatusTone.Warning);
        }
        finally
        {
            IsWorking = false;
            ProgressMessage = string.Empty;
        }
    }

    [RelayCommand]
    public void GenerateSingleToolPlan()
    {
        if (SelectedTool is null) return;
        var plan = _planGenerator.CreateToolInstallPlan(
            SelectedTool.Id,
            $"User requested {ActionKind} for {SelectedTool.DisplayName}",
            string.IsNullOrWhiteSpace(TargetVersion) ? null : TargetVersion,
            ActionKind);

        ApplyPlan(plan);
    }

    [RelayCommand]
    public async Task GeneratePlanFromProjectAsync()
    {
        var targetPath = _session.DoctorTargetProjectPath;
        if (string.IsNullOrWhiteSpace(targetPath) && !string.IsNullOrWhiteSpace(_session.SelectedProjectId))
        {
            var project = await _store.GetProjectAsync(_session.SelectedProjectId);
            targetPath = project?.RootPath;
        }

        if (string.IsNullOrWhiteSpace(targetPath) || !Directory.Exists(targetPath))
        {
            _notifications.Notify("No project selected", "Select a project in Workspaces or Project Doctor first, or build a single-tool plan below.", StatusTone.Info);
            return;
        }

        IsWorking = true;
        ProgressMessage = $"Scanning workstation and analyzing '{Path.GetFileName(targetPath)}' for runtime mismatches...";
        try
        {
            var offline = await _offlineModeProvider.IsOfflineAsync();
            var scan = await _scanner.ScanAllAsync(offline: offline);
            var analysis = await _projectAnalyzer.AnalyzeAsync(targetPath, scan.Tools);
            var plan = _planGenerator.CreatePlan(analysis);
            await _store.SaveRemediationPlanAsync(plan, "project-remediation");
            ApplyPlan(plan);

            if (plan.Actions.Count == 0)
            {
                _notifications.Notify(
                    "No Runtime Mismatches",
                    $"Project '{analysis.ProjectName}' already satisfies all detected runtime requirements.",
                    StatusTone.Success);
            }
            else
            {
                _notifications.Notify(
                    "Remediation Plan Ready",
                    $"Generated {plan.Actions.Count} action(s) for '{analysis.ProjectName}'.",
                    StatusTone.Info);
            }
        }
        catch (Exception ex)
        {
            _notifications.Notify("Plan generation failed", ex.Message, StatusTone.Danger);
        }
        finally
        {
            IsWorking = false;
            ProgressMessage = string.Empty;
        }
    }

    [RelayCommand]
    public void CancelAction()
    {
        _executionCts?.Cancel();
        ProgressMessage = "Cancelling...";
    }

    [RelayCommand]
    public Task RetryActionAsync(PlanAction? action)
    {
        var target = action ?? SelectedAction;
        if (target is null) return Task.CompletedTask;
        target.Status = PlanActionStatus.PendingApproval;
        CanRetrySelectedAction = false;
        return ApproveAndExecuteActionAsync(target);
    }

    [RelayCommand]
    public async Task ApproveAndExecuteActionAsync(PlanAction? action)
    {
        var target = action ?? SelectedAction;
        if (target is null) return;

        if (CurrentPlan is not null &&
            DateTimeOffset.TryParse(CurrentPlan.ExpiresAt, out var expiresAt) &&
            DateTimeOffset.UtcNow > expiresAt)
        {
            _notifications.Notify(
                "Plan expired",
                "This remediation plan has expired. Re-run System Doctor or Project Doctor to generate a fresh plan.",
                StatusTone.Warning);
            return;
        }

        var cmdDisplay = $"{target.Command.Executable} {string.Join(' ', target.Command.Args)}";
        SelectedActionCommandPreview = cmdDisplay;
        var approved = await _dialogService.RequestApprovalAsync(
            $"Approve Setup Action: {target.DisplayName}",
            $"Reason: {target.Reason}\n\nVerification: {target.VerificationProcedure}",
            cmdDisplay,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            target.RequiresAdmin ? "Administrator elevation may be prompted by Windows UAC." : null,
            "Approve & Install");

        if (!approved) return;

        _executionCts?.Dispose();
        _executionCts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        IsWorking = true;
        ProgressMessage = $"Executing: {cmdDisplay}...";
        try
        {
            await _executor.ExecuteActionAsync(target, approved: true, _executionCts.Token);
            ProgressMessage = target.Status == PlanActionStatus.Verified ? "Verified." : $"Finished: {target.Status}";
            if (CurrentPlan is not null)
            {
                await _store.UpdateRemediationActionAsync(CurrentPlan.PlanId, target);
            }

            SelectedActionLogs.Clear();
            foreach (var l in target.Logs) SelectedActionLogs.Add(l);
            CanRetrySelectedAction = target.Status is PlanActionStatus.Failed or PlanActionStatus.Cancelled;

            if (target.Status == PlanActionStatus.Verified)
            {
                var offline = await _offlineModeProvider.IsOfflineAsync(_executionCts.Token);
                await _workstationScan.ScanAndPersistAsync(forceRefresh: true, offline: offline, _executionCts.Token);
            }

            _notifications.Notify(
                target.Status == PlanActionStatus.Verified ? "Action verified" : "Action finished",
                target.Logs.LastOrDefault() ?? target.Status.ToString(),
                target.Status == PlanActionStatus.Verified ? StatusTone.Success : StatusTone.Warning);
        }
        catch (OperationCanceledException)
        {
            target.Status = PlanActionStatus.Cancelled;
            CanRetrySelectedAction = true;
            ProgressMessage = "Cancelled.";
            _notifications.Notify("Action cancelled", $"Cancelled execution of {target.DisplayName}.", StatusTone.Warning);
        }
        finally
        {
            IsWorking = false;
            _executionCts?.Dispose();
            _executionCts = null;
        }
    }

    private void ApplyPlan(RemediationPlan plan)
    {
        CurrentPlan = plan;
        PlanActions.Clear();
        foreach (var act in plan.Actions) PlanActions.Add(act);
        SelectedAction = PlanActions.FirstOrDefault();
    }
}
