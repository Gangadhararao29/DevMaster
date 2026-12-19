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
    private readonly IToolScanner _scanner;
    private readonly IOfflineModeProvider _offlineModeProvider;
    private readonly IDevMasterStore _store;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;
    private readonly WorkspaceSessionState _session;

    private List<ToolCardItem> _allTools = [];
    private CancellationTokenSource? _scanCts;
    private int _scanVersion;

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _offlineMode;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _selectedCategory = "All";
    [ObservableProperty] private string _lastScannedText = "Not scanned yet";
    [ObservableProperty] private bool _isCachedScan;
    [ObservableProperty] private string _scanStatusBadgeText = "Not scanned";
    [ObservableProperty] private StatusTone _scanStatusBadgeTone = StatusTone.Neutral;
    [ObservableProperty] private string _overallHealthText = "Unknown";
    [ObservableProperty] private StatusTone _overallHealthTone = StatusTone.Neutral;
    [ObservableProperty] private int _installedCount;
    [ObservableProperty] private int _issueCount;
    [ObservableProperty] private string _dotNetFeedText = "-";
    [ObservableProperty] private string _nodeFeedText = "-";

    public ObservableCollection<ToolCardItem> FilteredTools { get; } = [];
    public ObservableCollection<HealthCheckItem> HealthChecks { get; } = [];
    public ObservableCollection<PathDiagnosticFinding> PathFindings { get; } = [];

    public IReadOnlyList<string> Categories { get; } =
        ["All", "SDK", "Runtime", "Package Manager", "IDE", "Containers", "Cloud", "VCS", "CLI", "Shell", "Database", "Build Tool"];

    public SystemDoctorViewModel(
        IToolScanner scanner,
        IOfflineModeProvider offlineModeProvider,
        IDevMasterStore store,
        INavigationService navigation,
        INotificationService notifications,
        WorkspaceSessionState session)
    {
        _scanner = scanner;
        _offlineModeProvider = offlineModeProvider;
        _store = store;
        _navigation = navigation;
        _notifications = notifications;
        _session = session;
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();
    partial void OnSelectedCategoryChanged(string value) => ApplyFilter();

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

    private async Task RunScanInternalAsync(bool forceRefresh)
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;
        var version = Interlocked.Increment(ref _scanVersion);

        IsScanning = true;
        try
        {
            var offline = OfflineMode || await _offlineModeProvider.IsOfflineAsync(ct);
            var bundle = await _scanner.ScanAllAsync(forceRefresh, offline, ct);
            if (version != _scanVersion) return;
            IsCachedScan = bundle.FromCache;
            var localTime = DateTimeOffset.Parse(bundle.ScannedAt).LocalDateTime;
            LastScannedText = bundle.FromCache
                ? $"Cached • {localTime:HH:mm:ss}"
                : $"Fresh scan • {localTime:HH:mm:ss}";
            ScanStatusBadgeText = bundle.FromCache ? "Cached" : "Fresh";
            ScanStatusBadgeTone = bundle.FromCache ? StatusTone.Info : StatusTone.Success;

            OverallHealthText = bundle.Health.OverallStatus.ToString();
            OverallHealthTone = bundle.Health.OverallStatus switch
            {
                HealthState.Healthy => StatusTone.Success,
                HealthState.Degraded => StatusTone.Warning,
                HealthState.Unhealthy => StatusTone.Danger,
                _ => StatusTone.Neutral
            };

            InstalledCount = bundle.Tools.Count(t => t.Status is DetectionStatus.Installed or DetectionStatus.Conflict);
            IssueCount = bundle.Tools.Count(t => t.Status is DetectionStatus.Missing or DetectionStatus.Unhealthy or DetectionStatus.Conflict);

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

            if (!bundle.FromCache)
            {
                await _store.InsertScanHistoryAsync(new ScanHistoryEntry(
                    Id: $"scan-sys-{Guid.NewGuid():N}"[..18],
                    ScannedAt: bundle.ScannedAt,
                    Kind: "system-scan",
                    ProjectPath: null,
                    ProjectName: Environment.MachineName,
                    Ready: bundle.Health.OverallStatus == HealthState.Healthy,
                    Summary: bundle.Health.Summary,
                    PayloadJson: JsonSerializer.Serialize(bundle)));
            }
        }
        catch (OperationCanceledException)
        {
            LastScannedText = "Cancelled";
        }
        catch (Exception ex)
        {
            _notifications.Notify("System scan failed", ex.Message, StatusTone.Danger);
        }
        finally
        {
            IsScanning = false;
        }
    }

    private void ApplyFilter()
    {
        IEnumerable<ToolCardItem> query = _allTools;
        if (!string.Equals(SelectedCategory, "All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(t => t.Category.Equals(SelectedCategory, StringComparison.OrdinalIgnoreCase));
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
