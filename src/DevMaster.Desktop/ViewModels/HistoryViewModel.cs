using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly IDevMasterStore _store;
    private readonly IScanComparisonService _comparisonService;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;

    [ObservableProperty] private string _kindFilter = "All";
    [ObservableProperty] private ScanHistoryEntry? _selectedScan;
    [ObservableProperty] private ScanHistoryEntry? _baselineScan;
    [ObservableProperty] private ScanHistoryEntry? _targetScan;
    [ObservableProperty] private ScanComparisonReport? _comparisonReport;

    public ObservableCollection<ScanHistoryEntry> ScanEntries { get; } = [];
    public ObservableCollection<InstallationHistoryEntry> InstallEntries { get; } = [];
    public ObservableCollection<ScanDiffItem> DiffChanges { get; } = [];

    public IReadOnlyList<string> KindOptions { get; } = ["All", "system-scan", "project-check", "project-deps"];

    public HistoryViewModel(
        IDevMasterStore store,
        IScanComparisonService comparisonService,
        INavigationService navigation,
        INotificationService notifications)
    {
        _store = store;
        _comparisonService = comparisonService;
        _navigation = navigation;
        _notifications = notifications;

        _navigation.Navigated += async (_, key) =>
        {
            if (key == NavigationPageKey.History)
            {
                await RefreshAsync();
            }
        };
    }

    partial void OnKindFilterChanged(string value) => _ = RefreshAsync();

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var filter = string.Equals(KindFilter, "All", StringComparison.OrdinalIgnoreCase) ? null : KindFilter;
        var scans = await _store.ListScanHistoryAsync(limit: 100, kindFilter: filter);
        var installs = await _store.ListInstallationHistoryAsync(limit: 100);

        ScanEntries.Clear();
        foreach (var s in scans) ScanEntries.Add(s);

        InstallEntries.Clear();
        foreach (var i in installs) InstallEntries.Add(i);

        SelectedScan = ScanEntries.FirstOrDefault();

        var systemScans = scans.Where(s => s.Kind == "system-scan").ToList();
        if (systemScans.Count >= 2)
        {
            TargetScan ??= systemScans[0];
            BaselineScan ??= systemScans[1];
        }
    }

    [RelayCommand]
    public void CompareSelectedScans()
    {
        if (BaselineScan is null || TargetScan is null)
        {
            _notifications.Notify("Select two scans", "Pick both a Baseline and Target system scan to compare.", StatusTone.Info);
            return;
        }

        var report = _comparisonService.Compare(BaselineScan, TargetScan);
        ComparisonReport = report;
        DiffChanges.Clear();
        foreach (var c in report.Changes) DiffChanges.Add(c);
    }
}
