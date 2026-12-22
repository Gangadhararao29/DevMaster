using System.Net;
using System.Net.Http;
using System.Text;
using DevMaster.Core.Common;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Diagnostics;
using DevMaster.Infrastructure.Feeds;
using DevMaster.Infrastructure.Persistence;

namespace DevMaster.Infrastructure.Tests;

public sealed class Sprint2IntelligenceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly DevMasterSqliteStore _store;

    public Sprint2IntelligenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-sprint2-{Guid.NewGuid():N}");
        _store = new DevMasterSqliteStore(new AppPaths(_tempDir));
    }

    [Fact]
    public async Task VersionCatalogService_ParsesDotNetAndUsesCacheOffline()
    {
        const string json = """
        {
          "releases-index": [
            { "channel-version": "10.0", "latest-sdk": "10.0.100", "release-type": "lts", "support-phase": "active", "latest-release-date": "2026-11-10" },
            { "channel-version": "11.0", "latest-sdk": "11.0.100-preview.1", "release-type": "sts", "support-phase": "preview", "latest-release-date": "2026-12-01" }
          ]
        }
        """;

        using var http = new HttpClient(new StubHttpHandler(json));
        var sut = new VersionCatalogService(_store, new ToolCatalogue(), http);

        Assert.True(sut.SupportsTool("dotnet"));
        var live = await sut.GetCatalogAsync("dotnet", forceRefresh: true, offline: false);
        Assert.Equal("10.0.100", live.LatestStableVersion);
        Assert.Equal("10.0.100", live.LatestLtsVersion);
        Assert.Equal("11.0.100-preview.1", live.LatestPrereleaseVersion);
        Assert.Equal(2, live.AvailableVersions.Count);
        Assert.False(live.IsStale);

        var offlineCached = await sut.GetCatalogAsync("dotnet", forceRefresh: false, offline: true);
        Assert.Equal("10.0.100", offlineCached.LatestLtsVersion);
        Assert.False(offlineCached.IsStale);
    }

    [Fact]
    public async Task VersionCatalogService_ParsesNodeLtsAndCurrent()
    {
        const string json = """
        [
          { "version": "v23.2.0", "date": "2026-11-01", "lts": false },
          { "version": "v22.11.0", "date": "2026-10-29", "lts": "Jod" }
        ]
        """;

        using var http = new HttpClient(new StubHttpHandler(json));
        var sut = new VersionCatalogService(_store, new ToolCatalogue(), http);

        var live = await sut.GetCatalogAsync("node", forceRefresh: true, offline: false);
        Assert.Equal("23.2.0", live.LatestStableVersion);
        Assert.Equal("22.11.0", live.LatestLtsVersion);
        Assert.Equal("22.11.0", live.RecommendedVersion);
    }

    [Fact]
    public async Task DiagnosticCommandService_ReturnsCuratedCommandsAndExecutesSafely()
    {
        var sut = new DiagnosticCommandService();
        var dotnetCmds = sut.GetCommandsForTool("dotnet");
        Assert.Contains(dotnetCmds, c => c.CommandPreview == "dotnet --info");
        Assert.Contains(dotnetCmds, c => c.CommandPreview == "where.exe dotnet");

        var gitCmds = sut.GetCommandsForTool("git");
        Assert.Contains(gitCmds, c => c.Risk == DiagnosticCommandRisk.ConfigDisclosure);

        var badCmd = new DiagnosticCommandDefinition(
            "bad", "git", "Bad", "Should reject shell metacharacters",
            "git", ["status && calc.exe"],
            DiagnosticCommandCategory.BasicInformation, DiagnosticCommandRisk.ReadOnly, "None");
        var rejected = await sut.ExecuteAsync(badCmd);
        Assert.False(rejected.Succeeded);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private sealed class StubHttpHandler(string payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
    }
}
