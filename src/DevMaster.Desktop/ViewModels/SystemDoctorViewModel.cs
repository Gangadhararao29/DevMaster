using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed record ToolCardItem(
    DetectionResult Detection,
    string StatusText,
    StatusTone Tone,
    string ActiveVersionDisplay,
    string SourceDisplay,
    string PathDisplay,
    string FeedHint,
    bool NeedsAction)
{
    public string ToolId => Detection.ToolId;
    public string DisplayName => Detection.DisplayName;
    public string Category => Detection.Category;
}

public sealed partial class SystemDoctorViewModel : ObservableObject
{
    private readonly IWorkstationScanService _workstationScan;
    private readonly IOfflineModeProvider _offlineModeProvider;
    private readonly IToolCatalogue _catalogue;
    private readonly IVersionCatalogProvider _versionCatalog;
    private readonly IDiagnosticCommandService _diagnosticCommands;
    private readonly IClipboardService _clipboard;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;
    private readonly WorkspaceSessionState _session;

    private List<ToolCardItem> _allTools = [];
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _catalogCts;
    private CancellationTokenSource? _diagCts;
    private int _scanVersion;
    private int _catalogVersion;

    [ObservableProperty] private OperationState _scanState = OperationState.Idle;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _offlineMode;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _selectedCategory = "All";
    [ObservableProperty] private string _selectedStatusFilter = "All";
    [ObservableProperty] private string _lastScannedText = "Not scanned yet";
    [ObservableProperty] private bool _isCachedScan;
    [ObservableProperty] private string _scanStatusBadgeText = "Not scanned";
    [ObservableProperty] private StatusTone _scanStatusBadgeTone = StatusTone.Neutral;
    [ObservableProperty] private string _overallHealthText = "Unknown";
    [ObservableProperty] private StatusTone _overallHealthTone = StatusTone.Neutral;
    [ObservableProperty] private int _installedCount;
    [ObservableProperty] private int _totalDetectedCount;
    [ObservableProperty] private int _missingCount;
    [ObservableProperty] private int _conflictCount;
    [ObservableProperty] private int _unhealthyCount;
    [ObservableProperty] private int _issueCount;
    [ObservableProperty] private string _dotNetFeedText = "-";
    [ObservableProperty] private string _nodeFeedText = "-";

    // Tool Details & Diagnostic Command state
    [ObservableProperty] private ToolCardItem? _selectedTool;
    [ObservableProperty] private VersionCatalogSnapshot? _selectedToolCatalog;
    [ObservableProperty] private bool _isLoadingToolCatalog;
    [ObservableProperty] private bool _isRunningDiagnostic;
    [ObservableProperty] private string _diagnosticOutputText = "Select a diagnostic command above to inspect live tool output.";
    [ObservableProperty] private string _diagnosticStatusText = "Idle";
    [ObservableProperty] private StatusTone _diagnosticStatusTone = StatusTone.Neutral;

    public ObservableCollection<ToolCardItem> FilteredTools { get; } = [];
    public ObservableCollection<HealthCheckItem> HealthChecks { get; } = [];
    public ObservableCollection<PathDiagnosticFinding> PathFindings { get; } = [];
    public ObservableCollection<DetectedVersion> SelectedToolVersions { get; } = [];
    public ObservableCollection<string> SelectedToolShadowedPaths { get; } = [];
    public ObservableCollection<DiagnosticCommandDefinition> SelectedToolCommands { get; } = [];

    public bool HasSelectedTool => SelectedTool is not null;

    public IReadOnlyList<string> Categories { get; } =
        ["All", "SDK", "Runtime", "Package Manager", "IDE", "Containers", "Cloud", "VCS", "CLI", "Shell", "Database", "Build Tool"];

    public IReadOnlyList<string> StatusFilters { get; } =
        ["All", "Healthy", "Missing", "Conflict", "Unhealthy", "Unknown"];

    public SystemDoctorViewModel(
        IWorkstationScanService workstationScan,
        IOfflineModeProvider offlineModeProvider,
        IToolCatalogue catalogue,
        IVersionCatalogProvider versionCatalog,
        IDiagnosticCommandService diagnosticCommands,
        IClipboardService clipboard,
        INavigationService navigation,
        INotificationService notifications,
        WorkspaceSessionState session)
    {
        _workstationScan = workstationScan;
        _offlineModeProvider = offlineModeProvider;
        _catalogue = catalogue;
        _versionCatalog = versionCatalog;
        _diagnosticCommands = diagnosticCommands;
        _clipboard = clipboard;
        _navigation = navigation;
        _notifications = notifications;
        _session = session;
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();
    partial void OnSelectedCategoryChanged(string value) => ApplyFilter();
    partial void OnSelectedStatusFilterChanged(string value) => ApplyFilter();
    partial void OnSelectedToolChanged(ToolCardItem? value)
    {
        OnPropertyChanged(nameof(HasSelectedTool));
        LoadSelectedToolDetails(value);
    }

    [RelayCommand]
    public async Task ScanAsync() => await RunScanInternalAsync(forceRefresh: false);

    [RelayCommand]
    public async Task ForceScanAsync() => await RunScanInternalAsync(forceRefresh: true);

    [RelayCommand]
    public void OpenInSetupAssistant(ToolCardItem? item)
    {
        if (item is null) return;
        _session.SetupTargetToolId = item.ToolId;
        _navigation.Navigate(NavigationPageKey.SetupAssistant);
    }

    [RelayCommand]
    public void OpenSetupForToolId(string? toolId)
    {
        if (string.IsNullOrWhiteSpace(toolId)) return;
        _session.SetupTargetToolId = toolId;
        _navigation.Navigate(NavigationPageKey.SetupAssistant);
    }

    [RelayCommand]
    public void OpenEnvironmentVariables()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "rundll32.exe",
                Arguments = "sysdm.cpl,EditEnvironmentVariables",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _notifications.Notify("Could not open Environment Variables", ex.Message, StatusTone.Warning);
        }
    }

    [RelayCommand]
    public void OpenToolOverridesSettings() => _navigation.Navigate(NavigationPageKey.Settings);

    [RelayCommand]
    public void CancelScan() => _scanCts?.Cancel();

    [RelayCommand]
    public void SelectTool(ToolCardItem? item) => SelectedTool = item;

    [RelayCommand]
    public async Task RunDiagnosticCommandAsync(DiagnosticCommandDefinition? command)
    {
        if (command is null) return;

        _diagCts?.Cancel();
        _diagCts?.Dispose();
        _diagCts = new CancellationTokenSource();
        var ct = _diagCts.Token;

        IsRunningDiagnostic = true;
        DiagnosticStatusText = $"Running {command.CommandPreview}...";
        DiagnosticStatusTone = StatusTone.Info;
        DiagnosticOutputText = $"$ {command.CommandPreview}\nRunning...";
        try
        {
            var result = await _diagnosticCommands.ExecuteAsync(command, cancellationToken: ct);
            DiagnosticOutputText = $"$ {result.CommandPreview}\n\n{result.Output}";
            if (result.Cancelled)
            {
                DiagnosticStatusText = "Cancelled";
                DiagnosticStatusTone = StatusTone.Warning;
            }
            else if (result.TimedOut)
            {
                DiagnosticStatusText = $"Timed out ({result.DurationMs} ms)";
                DiagnosticStatusTone = StatusTone.Warning;
            }
            else if (result.Succeeded)
            {
                DiagnosticStatusText = $"Exit 0 ({result.DurationMs} ms)";
                DiagnosticStatusTone = StatusTone.Success;
            }
            else
            {
                DiagnosticStatusText = $"Exit {result.ExitCode} ({result.DurationMs} ms)";
                DiagnosticStatusTone = StatusTone.Danger;
            }
        }
        catch (OperationCanceledException)
        {
            DiagnosticStatusText = "Cancelled";
            DiagnosticStatusTone = StatusTone.Warning;
        }
        catch (Exception ex)
        {
            DiagnosticStatusText = "Failed";
            DiagnosticStatusTone = StatusTone.Danger;
            DiagnosticOutputText = $"$ {command.CommandPreview}\n\nError: {ex.Message}";
        }
        finally
        {
            IsRunningDiagnostic = false;
        }
    }

    [RelayCommand]
    public void CancelDiagnosticCommand() => _diagCts?.Cancel();

    [RelayCommand]
    public void CopyDiagnosticOutput()
    {
        if (string.IsNullOrWhiteSpace(DiagnosticOutputText)) return;
        if (_clipboard.TrySetText(DiagnosticOutputText))
        {
            _notifications.Notify("Copied", "Diagnostic output copied to clipboard.", StatusTone.Info);
        }
    }

    [RelayCommand]
    public void CopyDiagnosticCommandText(DiagnosticCommandDefinition? command)
    {
        if (command is null) return;
        if (_clipboard.TrySetText(command.CommandPreview))
        {
            _notifications.Notify("Copied", $"Copied '{command.CommandPreview}'.", StatusTone.Info);
        }
    }

    private async Task RunScanInternalAsync(bool forceRefresh)
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;
        var version = Interlocked.Increment(ref _scanVersion);

        IsScanning = true;
        ScanState = OperationState.Running;
        try
        {
            var offline = OfflineMode || await _offlineModeProvider.IsOfflineAsync(ct);
            var snapshot = await _workstationScan.ScanAndPersistAsync(forceRefresh, offline, ct);
            if (version != _scanVersion) return;

            var bundle = snapshot.Bundle;
            var metrics = snapshot.Metrics;

            IsCachedScan = bundle.FromCache;
            var localTime = DateTimeOffset.Parse(bundle.ScannedAt).LocalDateTime;
            LastScannedText = bundle.FromCache
                ? $"Cached • {localTime:HH:mm:ss}"
                : $"Fresh scan • {localTime:HH:mm:ss}";
            ScanStatusBadgeText = bundle.FromCache ? "Cached" : offline ? "Offline" : "Fresh";
            ScanStatusBadgeTone = bundle.FromCache ? StatusTone.Info : offline ? StatusTone.Warning : StatusTone.Success;

            OverallHealthText = bundle.Health.OverallStatus.ToString();
            OverallHealthTone = bundle.Health.OverallStatus switch
            {
                HealthState.Healthy => StatusTone.Success,
                HealthState.Degraded => StatusTone.Warning,
                HealthState.Unhealthy => StatusTone.Danger,
                _ => StatusTone.Neutral
            };

            InstalledCount = metrics.HealthyCount;
            TotalDetectedCount = metrics.DetectedCount;
            MissingCount = metrics.MissingCount;
            ConflictCount = metrics.ConflictCount;
            UnhealthyCount = metrics.UnhealthyCount;
            IssueCount = metrics.IssueCount;

            if (bundle.Feeds is not null)
            {
                DotNetFeedText = bundle.Feeds.DotNet.LatestVersion ?? bundle.Feeds.DotNet.LtsVersion ?? "Unavailable";
                NodeFeedText = bundle.Feeds.NodeJs.LtsVersion ?? bundle.Feeds.NodeJs.LatestVersion ?? "Unavailable";
            }

            HealthChecks.Clear();
            foreach (var h in bundle.Health.Checks) HealthChecks.Add(h);

            PathFindings.Clear();
            foreach (var f in bundle.PathFindings) PathFindings.Add(f);

            _allTools = bundle.Tools.Select(t => BuildToolCard(t, bundle.Feeds)).ToList();
            ApplyFilter();

            if (SelectedTool is not null)
            {
                SelectedTool = _allTools.FirstOrDefault(t => t.ToolId == SelectedTool.ToolId);
            }
            else if (FilteredTools.Count > 0)
            {
                SelectedTool = FilteredTools[0];
            }

            ScanState = bundle.FromCache
                ? OperationState.Cached
                : offline
                    ? OperationState.Offline
                    : bundle.Health.OverallStatus == HealthState.Healthy
                        ? OperationState.Completed
                        : OperationState.CompletedWithWarnings;
        }
        catch (OperationCanceledException)
        {
            if (version == _scanVersion)
            {
                LastScannedText = "Cancelled";
                ScanStatusBadgeText = "Cancelled";
                ScanStatusBadgeTone = StatusTone.Warning;
                ScanState = OperationState.Cancelled;
            }
        }
        catch (Exception ex)
        {
            if (version == _scanVersion)
            {
                ScanState = OperationState.Failed;
                _notifications.Notify("System scan failed", ex.Message, StatusTone.Danger);
            }
        }
        finally
        {
            if (version == _scanVersion)
            {
                IsScanning = false;
            }
        }
    }

    private void LoadSelectedToolDetails(ToolCardItem? item)
    {
        _catalogCts?.Cancel();
        _catalogCts?.Dispose();
        _catalogCts = null;
        var catalogVersion = Interlocked.Increment(ref _catalogVersion);
        IsLoadingToolCatalog = false;

        SelectedToolVersions.Clear();
        SelectedToolShadowedPaths.Clear();
        SelectedToolCommands.Clear();
        SelectedToolCatalog = null;
        DiagnosticOutputText = "Select a diagnostic command above to inspect live tool output.";
        DiagnosticStatusText = "Idle";
        DiagnosticStatusTone = StatusTone.Neutral;

        if (item is null) return;

        foreach (var v in item.Detection.Versions)
        {
            SelectedToolVersions.Add(v);
        }

        if (item.Detection.PathResolution?.ShadowedPaths is { Count: > 0 } shadowed)
        {
            foreach (var p in shadowed)
            {
                SelectedToolShadowedPaths.Add(p);
            }
        }

        var def = _catalogue.FindById(item.ToolId);
        foreach (var cmd in _diagnosticCommands.GetCommandsForTool(item.ToolId, def))
        {
            SelectedToolCommands.Add(cmd);
        }

        if (_versionCatalog.SupportsTool(item.ToolId))
        {
            _ = LoadSelectedToolCatalogAsync(item.ToolId, catalogVersion);
        }
    }

    private async Task LoadSelectedToolCatalogAsync(string toolId, int catalogVersion)
    {
        _catalogCts = new CancellationTokenSource();
        var ct = _catalogCts.Token;
        IsLoadingToolCatalog = true;
        try
        {
            var offline = OfflineMode || await _offlineModeProvider.IsOfflineAsync(ct);
            var catalog = await _versionCatalog.GetCatalogAsync(toolId, forceRefresh: false, offline: offline, ct);
            if (catalogVersion == _catalogVersion && !ct.IsCancellationRequested && SelectedTool?.ToolId == toolId)
            {
                SelectedToolCatalog = catalog;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            if (catalogVersion == _catalogVersion)
            {
                SelectedToolCatalog = null;
            }
        }
        finally
        {
            if (catalogVersion == _catalogVersion)
            {
                IsLoadingToolCatalog = false;
            }
        }
    }

    private void ApplyFilter()
    {
        IEnumerable<ToolCardItem> query = _allTools;
        if (!string.Equals(SelectedCategory, "All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(t => t.Category.Equals(SelectedCategory, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.Equals(SelectedStatusFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(t => SelectedStatusFilter switch
            {
                "Healthy" => t.Detection.Status == DetectionStatus.Installed,
                "Missing" => t.Detection.Status == DetectionStatus.Missing,
                "Conflict" => t.Detection.Status == DetectionStatus.Conflict,
                "Unhealthy" => t.Detection.Status == DetectionStatus.Unhealthy,
                "Unknown" => t.Detection.Status == DetectionStatus.Unknown,
                _ => true
            });
        }
        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            var q = SearchQuery.Trim();
            query = query.Where(t =>
                t.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.ToolId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.PathDisplay.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        FilteredTools.Clear();
        foreach (var item in query) FilteredTools.Add(item);
    }

    private static ToolCardItem BuildToolCard(DetectionResult d, VersionFeedSnapshot? feeds)
    {
        var tone = d.Status switch
        {
            DetectionStatus.Installed => StatusTone.Success,
            DetectionStatus.Conflict => StatusTone.Warning,
            DetectionStatus.Missing or DetectionStatus.Unhealthy => StatusTone.Danger,
            _ => StatusTone.Neutral
        };

        var feedHint = d.ToolId switch
        {
            "dotnet" when feeds?.DotNet.LatestVersion is not null => $"Latest: {feeds.DotNet.LatestVersion}",
            "node" when feeds?.NodeJs.LtsVersion is not null => $"LTS: {feeds.NodeJs.LtsVersion}",
            _ => string.Empty
        };

        return new ToolCardItem(
            Detection: d,
            StatusText: d.Status.ToString(),
            Tone: tone,
            ActiveVersionDisplay: d.ActiveVersion ?? "Not installed",
            SourceDisplay: d.VersionManager ?? d.InstallSource ?? d.DetectionMethod,
            PathDisplay: d.ActivePath ?? (d.Warnings.FirstOrDefault() ?? "No executable found on PATH"),
            FeedHint: feedHint,
            NeedsAction: d.Status is DetectionStatus.Missing or DetectionStatus.Unhealthy or DetectionStatus.Conflict);
    }
}
