using System.Windows.Forms;
using DevCompass.App.Host;
using Serilog;

namespace DevCompass.App;

public partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);

        using var singleInstance = new SingleInstanceManager();
        if (!singleInstance.TryAcquireOrNotifyExisting())
        {
            return 0;
        }

        WebApplication? webApp = null;

        try
        {
            webApp = AppHostBuilder.BuildWebApplication(new DevCompassServerOptions(), args);
            webApp.StartAsync().GetAwaiter().GetResult();

            var port = AppHostBuilder.GetRequiredBoundPort(webApp);
            var token = webApp.Services.GetRequiredService<SessionTokenProvider>().Token;
            var launchUri = BrowserLauncher.BuildLaunchUri(port, token);

            void OpenBrowser() => BrowserLauncher.OpenInDefaultBrowser(launchUri);

            singleInstance.StartPipeServer(OpenBrowser);

            try
            {
                OpenBrowser();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not launch default browser automatically on startup.");
            }

            var runTracker = webApp.Services.GetRequiredService<IRunTracker>();
            using var trayContext = new TrayApplicationContext(
                OpenBrowser,
                runTracker,
                () => webApp.StopAsync());

            Application.Run(trayContext);
            return 0;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "DevCompass terminated unexpectedly.");
            MessageBox.Show(
                $"DevCompass could not start: {ex.Message}",
                "DevCompass",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return 1;
        }
        finally
        {
            if (webApp is not null)
            {
                try
                {
                    webApp.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch
                {
                    // Best effort cleanup.
                }
            }

            Log.CloseAndFlush();
        }
    }
}
