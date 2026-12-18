using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using Wpf.Ui.Tray.Controls;

namespace DevMaster.Desktop.Services;

/// <summary>
/// Manages the DevMaster Windows system tray icon and context menu (Open, Active Runs, Quit).
/// </summary>
public sealed class SystemTrayService : IDisposable
{
    private readonly IRunTracker _runTracker;
    private readonly INavigationService _navigation;
    private NotifyIcon? _notifyIcon;
    private MainWindow? _window;

    public SystemTrayService(IRunTracker runTracker, INavigationService navigation)
    {
        _runTracker = runTracker;
        _navigation = navigation;
    }

    public void Initialize(MainWindow mainWindow, Func<Task> quitRequestedAsync)
    {
        _window = mainWindow;

        var menu = new ContextMenu();
        var openItem = new MenuItem { Header = "Open DevMaster" };
        openItem.Click += (_, _) => mainWindow.ActivateFromTrayOrExternal();

        var runsItem = new MenuItem { Header = "Active Runs" };
        runsItem.Click += (_, _) =>
        {
            mainWindow.ActivateFromTrayOrExternal();
            _navigation.Navigate(NavigationPageKey.ActiveRuns);
        };

        var quitItem = new MenuItem { Header = "Quit DevMaster" };
        quitItem.Click += async (_, _) => await quitRequestedAsync();

        menu.Items.Add(openItem);
        menu.Items.Add(runsItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(quitItem);

        _notifyIcon = new NotifyIcon
        {
            TooltipText = "DevMaster",
            Icon = CreateCompassTrayIcon(),
            Menu = menu,
            MenuOnRightClick = true,
            FocusOnLeftClick = true
        };

#pragma warning disable CS8622
        _notifyIcon.LeftClick += (_, _) => mainWindow.ActivateFromTrayOrExternal();
        _notifyIcon.LeftDoubleClick += (_, _) => mainWindow.ActivateFromTrayOrExternal();
#pragma warning restore CS8622

        _runTracker.ActiveRunsChanged += OnActiveRunsChanged;
        UpdateTooltip();

        try
        {
            _notifyIcon.Register();
        }
        catch
        {
            // Tray registration may fail in headless sessions; ignore safely.
        }
    }

    private void OnActiveRunsChanged(object? sender, EventArgs e)
    {
        _window?.Dispatcher.InvokeAsync(UpdateTooltip);
    }

    private void UpdateTooltip()
    {
        if (_notifyIcon is null) return;
        var count = _runTracker.ActiveRunCount;
        _notifyIcon.TooltipText = count > 0
            ? $"DevMaster ({count} active run{(count == 1 ? string.Empty : "s")})"
            : "DevMaster";
    }

    private static DrawingImage CreateCompassTrayIcon()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(15, 118, 110)),
            new Pen(Brushes.White, 1.5),
            new EllipseGeometry(new Point(8, 8), 7, 7)));
        group.Children.Add(new GeometryDrawing(
            Brushes.White,
            null,
            Geometry.Parse("M 8,3 L 10.5,8 L 8,13 L 5.5,8 Z")));
        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }

    public void Dispose()
    {
        _runTracker.ActiveRunsChanged -= OnActiveRunsChanged;
        try
        {
            _notifyIcon?.Unregister();
        }
        catch
        {
            // Ignore tray cleanup exceptions
        }
        _notifyIcon = null;
    }
}
