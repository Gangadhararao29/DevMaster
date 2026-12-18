using DevMaster.Core.Common;

namespace DevMaster.Core.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void ProductInfoIsConfigured()
    {
        Assert.Equal("DevMaster", DevMasterInfo.ProductName);
    }
}
