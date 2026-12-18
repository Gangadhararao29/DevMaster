namespace DevMaster.Desktop.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void DesktopAssemblyIsAccessible()
    {
        Assert.NotNull(typeof(DevMaster.Desktop.App).Assembly);
    }
}
