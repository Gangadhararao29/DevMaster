using DevCompass.App.Host;
using Xunit;

namespace DevCompass.Tests;

public sealed class BrowserLauncherTests
{
    [Fact]
    public void BuildLaunchUri_FormatsLoopbackFragment()
    {
        var uri = BrowserLauncher.BuildLaunchUri(51234, "abc_123-XYZ");

        Assert.Equal("http://127.0.0.1:51234/#token=abc_123-XYZ", uri.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://example.com/#token=abc")]
    [InlineData("http://localhost:5000/#token=abc")]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    public void OpenInDefaultBrowser_RejectsNonLoopbackOrNonHttp(string url)
    {
        var uri = new Uri(url);
        Assert.Throws<InvalidOperationException>(() => BrowserLauncher.OpenInDefaultBrowser(uri));
    }
}
