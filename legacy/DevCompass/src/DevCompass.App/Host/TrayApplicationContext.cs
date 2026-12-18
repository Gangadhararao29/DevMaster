using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DevCompass.App.Host;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private readonly Func<Task> _stopHostAsync;
    private readonly IRunTracker _runTracker;
    private readonly Action _openBrowser;
    private bool _isExiting;

    public TrayApplicationContext(
        Action openBrowser,
        IRunTracker runTracker,
        Func<Task> stopHostAsync)
    {
        _openBrowser = openBrowser;
        _runTracker = runTracker;
        _stopHostAsync = stopHostAsync;
        _trayIcon = CreateCompassIcon();

        var menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("Open DevCompass", null, (_, _) => SafeOpen());
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        var quitItem = new ToolStripMenuItem("Quit", null, async (_, _) => await QuitAsync());

        menu.Items.Add(openItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(quitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "DevCompass",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.DoubleClick += (_, _) => SafeOpen();
    }

    private void SafeOpen()
    {
        try
        {
            _openBrowser();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Could not open browser: {ex.Message}",
                "DevCompass",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private async Task QuitAsync()
    {
        if (_isExiting)
        {
            return;
        }

        var activeRuns = _runTracker.ActiveRunCount;
        if (activeRuns > 0)
        {
            var confirm = MessageBox.Show(
                $"There {(activeRuns == 1 ? "is 1 running process" : $"are {activeRuns} running processes")}. Stop {(activeRuns == 1 ? "it" : "them")} and quit DevCompass?",
                "Quit DevCompass",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);

            if (confirm != DialogResult.Yes)
            {
                return;
            }
        }

        _isExiting = true;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await _runTracker.StopAllAsync(cts.Token).ConfigureAwait(true);
            await _stopHostAsync().ConfigureAwait(true);
        }
        catch
        {
            // Continue shutting down tray icon cleanly.
        }
        finally
        {
            _notifyIcon.Visible = false;
            ExitThread();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _trayIcon.Dispose();
        }

        base.Dispose(disposing);
    }

    private static Icon CreateCompassIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(15, 23, 42));
            g.FillEllipse(bgBrush, 1, 1, 30, 30);

            using var ringPen = new Pen(Color.FromArgb(56, 189, 248), 2f);
            g.DrawEllipse(ringPen, 3, 3, 26, 26);

            using var northBrush = new SolidBrush(Color.FromArgb(244, 63, 94));
            g.FillPolygon(northBrush, new[]
            {
                new PointF(16, 6),
                new PointF(20, 16),
                new PointF(12, 16)
            });

            using var southBrush = new SolidBrush(Color.FromArgb(226, 232, 240));
            g.FillPolygon(southBrush, new[]
            {
                new PointF(16, 26),
                new PointF(20, 16),
                new PointF(12, 16)
            });
        }

        var hIcon = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);
}
