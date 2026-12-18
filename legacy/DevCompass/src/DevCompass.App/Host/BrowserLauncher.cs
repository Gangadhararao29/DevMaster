using System.Diagnostics;

namespace DevCompass.App.Host;

public static class BrowserLauncher
{
    public static Uri BuildLaunchUri(int port, string token)
    {
        if (port <= 0 || port > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException("Session token must not be empty.", nameof(token));
        }

        return new Uri($"http://127.0.0.1:{port}/#token={Uri.EscapeDataString(token)}");
    }

    public static void OpenInDefaultBrowser(Uri uri)
    {
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Refusing to launch non-loopback URI.");
        }

        Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
        {
            UseShellExecute = true
        });
    }
}
