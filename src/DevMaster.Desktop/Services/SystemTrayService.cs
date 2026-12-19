using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
            Icon = LoadAppTrayIcon(),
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

    private static ImageSource LoadAppTrayIcon()
    {
        try
        {
            var frame = BitmapFrame.Create(
                new Uri("pack://application:,,,/Assets/DevMaster.ico", UriKind.Absolute),
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch
        {
            return CreateFallbackTrayIcon();
        }
    }

    private static DrawingImage CreateFallbackTrayIcon()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(15, 118, 110)),
            new Pen(Brushes.White, 1.2),
            new RectangleGeometry(new Rect(1, 1, 14, 14), 3, 3)));
        group.Children.Add(new GeometryDrawing(
            null,
            new Pen(Brushes.White, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
            Geometry.Parse("M 4.5,5.5 L 7.5,8 L 4.5,10.5 M 8.5,10.5 L 11.5,10.5")));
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
