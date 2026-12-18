using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Controls;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed class RunListItemViewModel : ObservableObject
{
    public string RunId { get; }
    public RunSnapshot Snapshot { get; private set; }

    public string Label => Snapshot.Label;
    public string DisplayCommand => Snapshot.DisplayCommand;
    public string WorkingDirectory => Snapshot.WorkingDirectory;
    public RunStatus Status => Snapshot.Status;
    public string StatusText => Snapshot.Status.ToString();
    public StatusTone StatusTone => Snapshot.Status switch
    {
        RunStatus.Running or RunStatus.Starting => StatusTone.Info,
        RunStatus.Stopping => StatusTone.Warning,
        RunStatus.Exited => StatusTone.Success,
        _ => StatusTone.Danger
    };
    public bool IsActive => Snapshot.Status is RunStatus.Starting or RunStatus.Running or RunStatus.Stopping;
    public string MetaLine =>
        $"PID {Snapshot.ProcessId?.ToString() ?? "-"}  •  Exit {Snapshot.ExitCode?.ToString() ?? "-"}  •  Started {Snapshot.StartedAtUtc.LocalDateTime:HH:mm:ss}";

    public RunListItemViewModel(RunSnapshot snapshot)
    {
        RunId = snapshot.RunId;
        Snapshot = snapshot;
    }

    public void Update(RunSnapshot updated)
    {
        Snapshot = updated;
        OnPropertyChanged(nameof(Snapshot));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusTone));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(MetaLine));
    }
}

public sealed partial class ActiveRunsViewModel : ObservableObject
{
    private readonly IRunManager _runManager;
    private readonly INotificationService _notifications;
    private readonly INavigationService _navigation;
    private readonly WorkspaceSessionState _session;

    [ObservableProperty]
    private string _statusFilter = "All";

    [ObservableProperty]
    private string _outputSearchQuery = string.Empty;

    [ObservableProperty]
    private bool _autoScroll = true;

    [ObservableProperty]
    private RunListItemViewModel? _selectedRun;

    public ObservableCollection<RunListItemViewModel> FilteredRuns { get; } = [];
    public ObservableCollection<TerminalLineViewItem> SelectedOutputLines { get; } = [];

    public bool HasRuns => FilteredRuns.Count > 0;

    public ActiveRunsViewModel(
        IRunManager runManager,
        INotificationService notifications,
        INavigationService navigation,
        WorkspaceSessionState session)
    {
        _runManager = runManager;
        _notifications = notifications;
        _navigation = navigation;
        _session = session;

        _runManager.RunEventReceived += OnRunEventReceived;
        _navigation.Navigated += (_, key) =>
        {
            if (key == NavigationPageKey.ActiveRuns)
            {
                RefreshRuns();
            }
        };
    }

    partial void OnStatusFilterChanged(string value) => RefreshRuns();

    partial void OnSelectedRunChanged(RunListItemViewModel? value)
    {
        LoadSelectedOutput();
    }

    [RelayCommand]
    public void RefreshRuns()
    {
        var runs = _runManager.ListRuns();
        IEnumerable<RunSnapshot> filtered = runs;
        if (StatusFilter == "Running")
        {
            filtered = filtered.Where(r => r.Status is RunStatus.Starting or RunStatus.Running or RunStatus.Stopping);
        }
        else if (StatusFilter == "Exited")
        {
            filtered = filtered.Where(r => r.Status == RunStatus.Exited);
        }
        else if (StatusFilter == "Failed")
        {
            filtered = filtered.Where(r => r.Status == RunStatus.Failed);
        }

        var prevSelectedId = _session.SelectedRunId ?? SelectedRun?.RunId;
        FilteredRuns.Clear();
        foreach (var r in filtered)
        {
            FilteredRuns.Add(new RunListItemViewModel(r));
        }

        SelectedRun = (!string.IsNullOrWhiteSpace(prevSelectedId)
                ? FilteredRuns.FirstOrDefault(r => r.RunId == prevSelectedId)
                : null)
            ?? FilteredRuns.FirstOrDefault();

        OnPropertyChanged(nameof(HasRuns));
    }

    [RelayCommand]
    public async Task StopSelectedAsync()
    {
        if (SelectedRun is null) return;
        try
        {
            var snap = await _runManager.StopRunAsync(SelectedRun.RunId);
            SelectedRun.Update(snap);
            _notifications.Notify("Process stopped", $"Stopped '{snap.Label}'.", StatusTone.Info);
            RefreshRuns();
        }
        catch (Exception ex)
        {
            _notifications.Notify("Stop failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public void OpenWorkingDirectory()
    {
        if (SelectedRun is null || !Directory.Exists(SelectedRun.WorkingDirectory)) return;
        try
        {
            var psi = new ProcessStartInfo { FileName = "explorer.exe", UseShellExecute = false };
            psi.ArgumentList.Add(SelectedRun.WorkingDirectory);
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            _notifications.Notify("Explorer failed", ex.Message, StatusTone.Danger);
        }
    }

    [RelayCommand]
    public void SetFilter(string filter) => StatusFilter = filter;

    private void OnRunEventReceived(object? sender, RunStreamEvent ev)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.InvokeAsync(() => ApplyStreamEvent(ev));
            return;
        }
        ApplyStreamEvent(ev);
    }

    private void ApplyStreamEvent(RunStreamEvent ev)
    {
        var existing = FilteredRuns.FirstOrDefault(r => r.RunId == ev.RunId);
        var updatedSnap = _runManager.GetRun(ev.RunId);

        if (ev.EventType == "status")
        {
            if (existing is not null && updatedSnap is not null)
            {
                existing.Update(updatedSnap);
            }
            else if (_navigation.CurrentPage == NavigationPageKey.ActiveRuns)
            {
                RefreshRuns();
            }
        }
        else if (ev.EventType == "output" && ev.Line is not null && SelectedRun?.RunId == ev.RunId)
        {
            SelectedOutputLines.Add(new TerminalLineViewItem(ev.Line.IsError ? "stderr" : "stdout", ev.Line.Text));
        }
    }

    private void LoadSelectedOutput()
    {
        SelectedOutputLines.Clear();
        if (SelectedRun is null) return;

        var snap = _runManager.GetRun(SelectedRun.RunId) ?? SelectedRun.Snapshot;
        foreach (var line in snap.OutputLines)
        {
            SelectedOutputLines.Add(new TerminalLineViewItem(line.IsError ? "stderr" : "stdout", line.Text));
        }
    }
}
