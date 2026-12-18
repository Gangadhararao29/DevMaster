namespace DevMaster.Infrastructure.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void MarkerIsAccessible()
    {
        Assert.NotNull(typeof(InfrastructureAssemblyMarker).Assembly);
    }
}
