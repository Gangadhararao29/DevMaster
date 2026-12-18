using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Desktop.Controls;
using DevMaster.Desktop.Services;
using DevMaster.Desktop.ViewModels;
using Wpf.Ui.Controls;

namespace DevMaster.Desktop;

public partial class MainWindow : FluentWindow
{
    private readonly MainWindowViewModel _viewModel;
    private readonly ICommandPaletteService _paletteService;
    private readonly INavigationService _navigationService;
    private readonly IRunTracker _runTracker;
    private bool _forceExit;
    private bool _isSavingBeforeClose;
    private bool _shellStateSaved;

    public MainWindow(
        MainWindowViewModel viewModel,
        ICommandPaletteService paletteService,
        INavigationService navigationService,
        IRunTracker runTracker)
    {
        _viewModel = viewModel;
        _paletteService = paletteService;
        _navigationService = navigationService;
        _runTracker = runTracker;
        DataContext = viewModel;

        InitializeComponent();

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.CommandPaletteRequested += (_, _) => OpenCommandPaletteDialog();
        _navigationService.Navigated += (_, key) => SyncNavigationChecked(key);

        UpdateNavColumnWidth();
        SyncNavigationChecked(_navigationService.CurrentPage);
    }

    public void RestoreBoundsFromSettings(DesktopSettings settings)
    {
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;

        if (settings.WindowLeft.HasValue && settings.WindowTop.HasValue)
        {
            var left = settings.WindowLeft.Value;
            var top = settings.WindowTop.Value;
            var virtualLeft = SystemParameters.VirtualScreenLeft;
            var virtualTop = SystemParameters.VirtualScreenTop;
            var virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
            var virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;

            if (left >= virtualLeft - 40 && left < virtualRight - 100 &&
                top >= virtualTop - 40 && top < virtualBottom - 100)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
            }
        }

        if (settings.IsMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    public void ActivateFromTrayOrExternal()
    {
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsNavigationCollapsed))
        {
            UpdateNavColumnWidth();
        }
    }

    private void UpdateNavColumnWidth()
    {
        NavColumn.Width = _viewModel.IsNavigationCollapsed ? new GridLength(0) : new GridLength(216);
    }

    private void SyncNavigationChecked(NavigationPageKey key)
    {
        RadioButton? target = key switch
        {
            NavigationPageKey.Overview => NavOverview,
            NavigationPageKey.Workspaces or NavigationPageKey.ProjectWorkspace or NavigationPageKey.ProjectEditor => NavWorkspaces,
            NavigationPageKey.ActiveRuns => NavActiveRuns,
            NavigationPageKey.SystemDoctor => NavSystemDoctor,
            NavigationPageKey.ProjectDoctor => NavProjectDoctor,
            NavigationPageKey.SetupAssistant => NavSetupAssistant,
            NavigationPageKey.Profiles => NavProfiles,
            NavigationPageKey.History => NavHistory,
            NavigationPageKey.Reports => NavReports,
            NavigationPageKey.Settings => NavSettings,
            _ => NavOverview
        };

        if (target is not null)
        {
            target.IsChecked = true;
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            OpenCommandPaletteDialog();
        }
    }

    private void OpenCommandPaletteDialog()
    {
        var dialog = new CommandPaletteDialog(_paletteService)
        {
            Owner = this
        };
        if (dialog.ShowDialog() == true && dialog.SelectedCommand is not null)
        {
            dialog.SelectedCommand.Execute();
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_shellStateSaved)
        {
            return;
        }

        if (!_forceExit && _runTracker.ActiveRunCount > 0)
        {
            var count = _runTracker.ActiveRunCount;
            var confirm = new ConfirmDialog(
                "Quit DevMaster",
                $"There {(count == 1 ? "is 1 running process" : $"are {count} running processes")}. Stop {(count == 1 ? "it" : "them")} and quit DevMaster?",
                "Stop & Quit",
                isDangerous: true)
            {
                Owner = this
            };

            if (confirm.ShowDialog() != true)
            {
                e.Cancel = true;
                return;
            }
            _forceExit = true;
        }

        e.Cancel = true;
        if (_isSavingBeforeClose)
        {
            return;
        }

        _isSavingBeforeClose = true;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        var isMaximized = WindowState == WindowState.Maximized;
        _ = CompleteAsyncShutdownAsync(bounds, isMaximized);
    }

    private async Task CompleteAsyncShutdownAsync(Rect bounds, bool isMaximized)
    {
        try
        {
            if (_forceExit && _runTracker.ActiveRunCount > 0)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await _runTracker.StopAllAsync(cts.Token);
            }

            await _viewModel.SaveShellStateAsync(
                bounds.Width,
                bounds.Height,
                bounds.Left,
                bounds.Top,
                isMaximized);
        }
        catch
        {
            // Best-effort persistence on shutdown; never block window close.
        }
        finally
        {
            _shellStateSaved = true;
            _isSavingBeforeClose = false;
            Close();
        }
    }
}
