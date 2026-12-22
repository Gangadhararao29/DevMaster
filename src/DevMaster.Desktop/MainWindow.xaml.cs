using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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
    private bool _wasMaximizedBeforeMinimize;
    private HwndSource? _hwndSource;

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
        SizeChanged += OnWindowSizeChanged;
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0 && e.NewSize.Width < 960 && !_viewModel.IsNavigationCollapsed)
        {
            _viewModel.IsNavigationCollapsed = true;
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwndSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _hwndSource?.AddHook(WndProc);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Maximized)
        {
            _wasMaximizedBeforeMinimize = true;
        }
        else if (WindowState == WindowState.Normal)
        {
            _wasMaximizedBeforeMinimize = false;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        base.OnClosed(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmNcHitTest = 0x0084;
        const int htCaption = 2;

        if (msg == wmNcHitTest && TitleBarRegion.IsVisible)
        {
            var screenX = (short)(lParam.ToInt64() & 0xFFFF);
            var screenY = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
            var clientPoint = PointFromScreen(new Point(screenX, screenY));

            if (IsInDraggableTitleBarArea(clientPoint))
            {
                handled = true;
                return new IntPtr(htCaption);
            }
        }

        return IntPtr.Zero;
    }

    private bool IsInDraggableTitleBarArea(Point windowPoint)
    {
        // Preserve top resize border when window is not maximized.
        if (WindowState == WindowState.Normal && windowPoint.Y < 5)
        {
            return false;
        }

        var topLeft = TitleBarRegion.TranslatePoint(new Point(0, 0), this);
        var titleBounds = new Rect(topLeft, new Size(TitleBarRegion.ActualWidth, TitleBarRegion.ActualHeight));
        if (!titleBounds.Contains(windowPoint))
        {
            return false;
        }

        // Let the WPF-UI TitleBar control handle its own min/max/close buttons and Snap Layouts.
        var titleBarLeft = WindowTitleBar.TranslatePoint(new Point(0, 0), this);
        var titleBarBounds = new Rect(titleBarLeft, new Size(WindowTitleBar.ActualWidth, WindowTitleBar.ActualHeight));
        if (titleBarBounds.Contains(windowPoint))
        {
            return false;
        }

        // Do not capture clicks on interactive controls inside the custom title bar.
        var hit = InputHitTest(windowPoint) as DependencyObject;
        return !IsInteractiveChromeElement(hit);
    }

    private static bool IsInteractiveChromeElement(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ButtonBase or TextBoxBase or ComboBox or System.Windows.Controls.MenuItem)
            {
                return true;
            }
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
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
        NavColumn.Width = _viewModel.IsNavigationCollapsed ? new GridLength(60) : new GridLength(230);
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
        var isMaximized = WindowState == WindowState.Maximized
            || (WindowState == WindowState.Minimized && _wasMaximizedBeforeMinimize);
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : (RestoreBounds != Rect.Empty ? RestoreBounds : new Rect(Left, Top, Width, Height));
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
