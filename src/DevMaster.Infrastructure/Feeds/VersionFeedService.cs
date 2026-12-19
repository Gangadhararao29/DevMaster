using System.Net.Http;
using System.Text.Json;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;

namespace DevMaster.Infrastructure.Feeds;

/// <summary>
/// Queries official .NET and Node.js release feeds with 24-hour SQLite caching and offline fallback.
/// </summary>
public sealed class VersionFeedService : IVersionFeedService
{
    private static readonly TimeSpan FeedTtl = TimeSpan.FromHours(24);
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(8) };

    private readonly IDevMasterStore _store;
    private readonly HttpClient _httpClient;

    public VersionFeedService(IDevMasterStore store, HttpClient? httpClient = null)
    {
        _store = store;
        _httpClient = httpClient ?? SharedHttp;
    }

    public async Task<VersionFeedSnapshot> GetFeedsAsync(
        bool forceRefresh = false,
        bool offline = false,
        CancellationToken cancellationToken = default)
    {
        var dotnetTask = GetSingleFeedAsync("dotnet", forceRefresh, offline, FetchDotNetFeedAsync, cancellationToken);
        var nodeTask = GetSingleFeedAsync("node", forceRefresh, offline, FetchNodeFeedAsync, cancellationToken);
        await Task.WhenAll(dotnetTask, nodeTask).ConfigureAwait(false);
        return new VersionFeedSnapshot(await dotnetTask.ConfigureAwait(false), await nodeTask.ConfigureAwait(false));
    }

    private async Task<ToolReleaseInfo> GetSingleFeedAsync(
        string toolId,
        bool forceRefresh,
        bool offline,
        Func<CancellationToken, Task<ToolReleaseInfo>> fetcher,
        CancellationToken ct)
    {
        var cached = await _store.GetFeedCacheAsync(toolId, ct).ConfigureAwait(false);
        ToolReleaseInfo? cachedInfo = null;
        var cacheFresh = false;

        if (cached is not null)
        {
            try
            {
                cachedInfo = JsonSerializer.Deserialize<ToolReleaseInfo>(cached.Value.PayloadJson);
                if (DateTimeOffset.TryParse(cached.Value.FetchedAt, out var fetchedAt))
                {
                    cacheFresh = DateTimeOffset.UtcNow - fetchedAt < FeedTtl;
                }
            }
            catch
            {
                // Ignore corrupt cache row
            }
        }

        if (!forceRefresh && cacheFresh && cachedInfo is not null)
        {
            return cachedInfo with { IsStale = false, Source = "SQLite Cache" };
        }

        if (offline)
        {
            return cachedInfo is not null
                ? cachedInfo with { IsStale = true, Source = "Offline Cache" }
                : new ToolReleaseInfo(toolId, null, null, null, "Offline", true, null, "Offline mode enabled and no cached feed exists.");
        }

        try
        {
            var fresh = await fetcher(ct).ConfigureAwait(false);
            var json = JsonSerializer.Serialize(fresh);
            await _store.SaveFeedCacheAsync(toolId, json, DateTimeOffset.UtcNow.ToString("O"), ct).ConfigureAwait(false);
            return fresh;
        }
        catch (Exception ex)
        {
            return cachedInfo is not null
                ? cachedInfo with { IsStale = true, Source = "Stale Cache", Error = ex.Message }
                : new ToolReleaseInfo(toolId, null, null, null, "Unavailable", true, null, ex.Message);
        }
    }

    private async Task<ToolReleaseInfo> FetchDotNetFeedAsync(CancellationToken ct)
    {
        const string url = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json";
        using var resp = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(raw);
        string? latestSdk = null;
        string? ltsSdk = null;
        string? ltsLabel = null;

        if (doc.RootElement.TryGetProperty("releases-index", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                var supportPhase = item.TryGetProperty("support-phase", out var sp) ? sp.GetString() : null;
                if (string.Equals(supportPhase, "eol", StringComparison.OrdinalIgnoreCase)) continue;

                var sdkVer = item.TryGetProperty("latest-sdk", out var sEl) ? sEl.GetString() : null;
                var releaseType = item.TryGetProperty("release-type", out var rt) ? rt.GetString() : null;
                var channel = item.TryGetProperty("channel-version", out var ch) ? ch.GetString() : null;

                latestSdk ??= sdkVer;
                if (ltsSdk is null && string.Equals(releaseType, "lts", StringComparison.OrdinalIgnoreCase))
                {
                    ltsSdk = sdkVer;
                    ltsLabel = channel is not null ? $".NET {channel} LTS" : "LTS";
                }
            }
        }

        return new ToolReleaseInfo("dotnet", latestSdk, ltsSdk, ltsLabel, "dotnet.microsoft.com", false, DateTimeOffset.UtcNow.ToString("O"));
    }

    private async Task<ToolReleaseInfo> FetchNodeFeedAsync(CancellationToken ct)
    {
        const string url = "https://nodejs.org/dist/index.json";
        using var resp = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(raw);
        string? latest = null;
        string? lts = null;
        string? ltsLabel = null;

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var ver = item.TryGetProperty("version", out var vEl) ? vEl.GetString()?.TrimStart('v') : null;
                latest ??= ver;

                if (item.TryGetProperty("lts", out var ltsEl) && ltsEl.ValueKind == JsonValueKind.String)
                {
                    lts = ver;
                    ltsLabel = ltsEl.GetString();
                    break;
                }
            }
        }

        return new ToolReleaseInfo("node", latest, lts, ltsLabel, "nodejs.org", false, DateTimeOffset.UtcNow.ToString("O"));
    }
}
