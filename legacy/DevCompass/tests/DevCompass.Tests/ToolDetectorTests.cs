using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Storage;
using Xunit;

namespace DevCompass.Tests;

public sealed class ToolDetectorTests
{
    [Theory]
    [InlineData("10.0.100", "latestPatch", new[] { "10.0.105" }, true)]
    [InlineData("10.0.105", "latestPatch", new[] { "10.0.102" }, false)]
    [InlineData("10.0.100", "latestPatch", new[] { "10.0.200" }, false)]
    [InlineData("10.0.100", "latestFeature", new[] { "10.0.200" }, true)]
    [InlineData("10.0.100", "latestMinor", new[] { "10.1.100" }, true)]
    [InlineData("10.0.100", "latestMajor", new[] { "11.0.101" }, true)]
    [InlineData("10.0.100", "disable", new[] { "10.0.101" }, false)]
    [InlineData("10.0.100", "disable", new[] { "10.0.100" }, true)]
    public void IsSdkRequirementSatisfied_HonorsRollForwardPolicy(
        string required,
        string rollForward,
        string[] installed,
        bool expected)
    {
        var result = ToolDetector.IsSdkRequirementSatisfied(required, rollForward, installed);
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task DetectAll_WithMissingOverrides_ReportsMissingWithoutThrowing()
    {
        var detector = new ToolDetector();
        var state = new UserState
        {
            ToolPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dotnet"] = @"C:\nonexistent-tools\dotnet.exe",
                ["node"] = @"C:\nonexistent-tools\node.exe",
                ["ssms"] = @"C:\nonexistent-tools\Ssms.exe"
            }
        };

        var tools = await detector.DetectAllAsync(state);
        var dotnet = Assert.Single(tools, t => t.Id == "dotnet");
        var node = Assert.Single(tools, t => t.Id == "node");
        var ssms = Assert.Single(tools, t => t.Id == "ssms");

        Assert.False(dotnet.Available);
        Assert.False(node.Available);
        Assert.False(ssms.Available);
    }
}
