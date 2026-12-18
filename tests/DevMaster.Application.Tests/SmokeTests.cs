namespace DevMaster.Application.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void MarkerIsAccessible()
    {
        Assert.NotNull(typeof(ApplicationAssemblyMarker).Assembly);
    }
}
