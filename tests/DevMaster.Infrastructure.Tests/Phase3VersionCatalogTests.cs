using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Text;
using DevMaster.Core.Common;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Feeds;
using DevMaster.Infrastructure.Persistence;

namespace DevMaster.Infrastructure.Tests;

public sealed class Phase3VersionCatalogTests : IDisposable
{
    private readonly string _tempDir;
    private readonly DevMasterSqliteStore _store;

    public Phase3VersionCatalogTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-p3-vc-{Guid.NewGuid():N}");
        _store = new DevMasterSqliteStore(new AppPaths(_tempDir));
    }

    [Fact]
    public async Task WinGet_ParsesRealisticOutputAndSortsVersionsDescending()
    {
        const string wingetStdout = """
            Found Git [Git.Git]
            Version
            -----------
            2.45.2
            2.47.1
            2.48.0-rc1
            2.46.0
            """;

        var sut = new VersionCatalogService(
            _store,
            new ToolCatalogue(),
            httpClient: null,
            processRunner: (_, _, _, _) => Task.FromResult((0, wingetStdout, false, false)));

        var catalog = await sut.GetCatalogAsync("git", forceRefresh: true, offline: false);

        Assert.Equal("2.47.1", catalog.LatestStableVersion);
        Assert.Equal("2.48.0-rc1", catalog.LatestPrereleaseVersion);
        Assert.Equal("2.47.1", catalog.RecommendedVersion);
        Assert.Equal(4, catalog.AvailableVersions.Count);
        Assert.False(catalog.IsStale);
    }

    [Fact]
    public async Task WinGet_EmptyOrMalformedOutput_ReturnsUnavailable()
    {
        var sut = new VersionCatalogService(
            _store,
            new ToolCatalogue(),
            httpClient: null,
            processRunner: (_, _, _, _) => Task.FromResult((0, "No packages found.\n---\n", false, false)));

        var catalog = await sut.GetCatalogAsync("git", forceRefresh: true, offline: false);

        Assert.Equal("Unavailable", catalog.Source);
        Assert.Empty(catalog.AvailableVersions);
        Assert.Null(catalog.LatestStableVersion);
    }

    [Fact]
    public async Task WinGet_TimeoutAndMissingExecutable_FallBackToStaleCacheOrUnavailable()
    {
        // 1. Seed cache
        var okSut = new VersionCatalogService(
            _store,
            new ToolCatalogue(),
            httpClient: null,
            processRunner: (_, _, _, _) => Task.FromResult((0, "2.47.1\n", false, false)));
        var initial = await okSut.GetCatalogAsync("git", forceRefresh: true, offline: false);
        Assert.Equal("2.47.1", initial.LatestStableVersion);

        // 2. Timeout -> falls back to Stale Cache
        var timeoutSut = new VersionCatalogService(
            _store,
            new ToolCatalogue(),
            httpClient: null,
            processRunner: (_, _, _, _) => Task.FromResult((1, string.Empty, true, false)));
        var stale = await timeoutSut.GetCatalogAsync("git", forceRefresh: true, offline: false);
        Assert.True(stale.IsStale);
        Assert.Equal("Stale Cache", stale.Source);
        Assert.Equal("2.47.1", stale.LatestStableVersion);

        // 3. Missing executable on uncached tool -> Unavailable
        var missingExeSut = new VersionCatalogService(
            _store,
            new ToolCatalogue(),
            httpClient: null,
            processRunner: (_, _, _, _) => throw new Win32Exception("The system cannot find the file specified."));
        var uncached = await missingExeSut.GetCatalogAsync("docker", forceRefresh: true, offline: false);
        Assert.Equal("Unavailable", uncached.Source);
        Assert.NotNull(uncached.Error);
    }

    [Fact]
    public async Task WinGet_Cancellation_ThrowsOperationCanceledException()
    {
        var sut = new VersionCatalogService(
            _store,
            new ToolCatalogue(),
            httpClient: null,
            processRunner: (_, _, _, _) => Task.FromResult((1, string.Empty, false, true)));

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            sut.GetCatalogAsync("git", forceRefresh: true, offline: false));
    }

    [Fact]
    public async Task Npm_ParsesDistTagsAndVersions()
    {
        const string npmJson = """
        {
          "dist-tags": { "latest": "10.9.0", "lts": "10.8.2", "next": "11.0.0-alpha.1" },
          "versions": {
            "10.8.2": {},
            "10.9.0": {},
            "11.0.0-alpha.1": {}
          }
        }
        """;
        using var http = new HttpClient(new StubHttpHandler(npmJson));
        var sut = new VersionCatalogService(_store, new ToolCatalogue(), http);

        var catalog = await sut.GetCatalogAsync("npm", forceRefresh: true, offline: false);
        Assert.Equal("10.9.0", catalog.LatestStableVersion);
        Assert.Equal("10.8.2", catalog.LatestLtsVersion);
        Assert.Equal("11.0.0-alpha.1", catalog.LatestPrereleaseVersion);
        Assert.Equal("10.8.2", catalog.RecommendedVersion);
        Assert.Equal("11.0.0-alpha.1", catalog.AvailableVersions[0].Version);
    }

    [Fact]
    public async Task WinGet_HandlesPrereleaseBuildMetadataDuplicatesAndOnlyPrerelease()
    {
        const string wingetStdout = """
            2.47.0
            2.47.0
            2.47.1+build.20261222
            2.48.0-rc.1+sha.abc123
            """;

        var sut = new VersionCatalogService(
            _store,
            new ToolCatalogue(),
            httpClient: null,
            processRunner: (_, _, _, _) => Task.FromResult((0, wingetStdout, false, false)));

        var catalog = await sut.GetCatalogAsync("git", forceRefresh: true, offline: false);

        Assert.Equal(3, catalog.AvailableVersions.Count);
        Assert.Equal("2.47.1+build.20261222", catalog.LatestStableVersion);
        Assert.Equal("2.48.0-rc.1+sha.abc123", catalog.LatestPrereleaseVersion);
        Assert.Equal("2.47.1+build.20261222", catalog.RecommendedVersion);

        // When only prereleases exist, RecommendedVersion stays null (never recommends prerelease)
        var preOnlySut = new VersionCatalogService(
            _store,
            new ToolCatalogue(),
            httpClient: null,
            processRunner: (_, _, _, _) => Task.FromResult((0, "3.0.0-alpha.1\n", false, false)));
        var preOnly = await preOnlySut.GetCatalogAsync("docker", forceRefresh: true, offline: false);
        Assert.Null(preOnly.LatestStableVersion);
        Assert.Null(preOnly.RecommendedVersion);
        Assert.Equal("3.0.0-alpha.1", preOnly.LatestPrereleaseVersion);
    }

    [Fact]
    public async Task WinGet_SortsNumericPrereleasesStableAndBuildMetadataAndSkipsInvalidLines()
    {
        const string wingetStdout = """
            not-a-version
            1.2.3.4.5
            1.0.0-alpha.2
            1.0.0-alpha.10
            1.0.0-rc.1
            1.0.0+build.1
            1.0.0+build.2
            ...
            """;

        var sut = new VersionCatalogService(
            _store,
            new ToolCatalogue(),
            httpClient: null,
            processRunner: (_, _, _, _) => Task.FromResult((0, wingetStdout, false, false)));

        var catalog = await sut.GetCatalogAsync("git", forceRefresh: true, offline: false);

        // Stable 1.0.0+build.* sorts ahead of prereleases; alpha.10 sorts ahead of alpha.2
        Assert.Equal(5, catalog.AvailableVersions.Count);
        Assert.StartsWith("1.0.0+build.", catalog.AvailableVersions[0].Version);
        Assert.StartsWith("1.0.0+build.", catalog.AvailableVersions[1].Version);
        Assert.Equal("1.0.0-rc.1", catalog.AvailableVersions[2].Version);
        Assert.Equal("1.0.0-alpha.10", catalog.AvailableVersions[3].Version);
        Assert.Equal("1.0.0-alpha.2", catalog.AvailableVersions[4].Version);
        Assert.StartsWith("1.0.0+build.", catalog.LatestStableVersion);
    }

    [Fact]
    public async Task Npm_IgnoresPrereleaseLatestAndInvalidLtsDistTags()
    {
        const string npmJson = """
        {
          "dist-tags": { "latest": "2.0.0-rc.1", "lts": "2.0.0-beta.1", "next": "2.0.0-rc.2" },
          "versions": {
            "1.4.0": {},
            "1.5.2": {},
            "2.0.0-beta.1": {},
            "2.0.0-rc.1": {},
            "2.0.0-rc.2": {}
          }
        }
        """;
        using var http = new HttpClient(new StubHttpHandler(npmJson));
        var sut = new VersionCatalogService(_store, new ToolCatalogue(), http);

        var catalog = await sut.GetCatalogAsync("npm", forceRefresh: true, offline: false);

        Assert.Equal("1.5.2", catalog.LatestStableVersion);
        Assert.Null(catalog.LatestLtsVersion);
        Assert.Equal("1.5.2", catalog.RecommendedVersion);
        Assert.Equal("2.0.0-rc.2", catalog.LatestPrereleaseVersion);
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
