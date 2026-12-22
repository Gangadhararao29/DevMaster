using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Runs;

namespace DevMaster.Infrastructure.Feeds;

/// <summary>
/// Provides version intelligence across .NET, Node.js, npm-distributed CLIs, and WinGet-managed tools
/// with SQLite caching and explicit source/staleness attribution.
/// </summary>
public sealed class VersionCatalogService : IVersionCatalogProvider
{
    private static readonly TimeSpan CatalogTtl = TimeSpan.FromHours(24);
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    private readonly IDevMasterStore _store;
    private readonly IToolCatalogue _catalogue;
    private readonly HttpClient _httpClient;
    private readonly Func<string, IReadOnlyList<string>, TimeSpan, CancellationToken, Task<(int ExitCode, string Stdout, bool TimedOut, bool Cancelled)>> _processRunner;

    public VersionCatalogService(
        IDevMasterStore store,
        IToolCatalogue catalogue,
        HttpClient? httpClient = null)
        : this(store, catalogue, httpClient, null)
    {
    }

    internal VersionCatalogService(
        IDevMasterStore store,
        IToolCatalogue catalogue,
        HttpClient? httpClient,
        Func<string, IReadOnlyList<string>, TimeSpan, CancellationToken, Task<(int ExitCode, string Stdout, bool TimedOut, bool Cancelled)>>? processRunner)
    {
        _store = store;
        _catalogue = catalogue;
        _httpClient = httpClient ?? SharedHttp;
        _processRunner = processRunner ?? DefaultRunAsync;
    }

    private static async Task<(int ExitCode, string Stdout, bool TimedOut, bool Cancelled)> DefaultRunAsync(
        string exe, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var res = await ProcessRunner.RunAsync(exe, args, timeout: timeout, cancellationToken: ct).ConfigureAwait(false);
        return (res.ExitCode, res.Stdout, res.TimedOut, res.Cancelled);
    }

    public bool SupportsTool(string toolId)
    {
        if (string.IsNullOrWhiteSpace(toolId)) return false;
        if (toolId is "dotnet" or "node" or "npm" or "angular-cli") return true;
        var def = _catalogue.FindById(toolId);
        return def is not null &&
               def.InstallStrategy != InstallStrategy.Manual &&
               (!string.IsNullOrWhiteSpace(def.NpmPackageName) || !string.IsNullOrWhiteSpace(def.WinGetPackageId));
    }

    public async Task<VersionCatalogSnapshot> GetCatalogAsync(
        string toolId,
        bool forceRefresh = false,
        bool offline = false,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = $"catalog:{toolId.ToLowerInvariant()}";
        var cached = await _store.GetFeedCacheAsync(cacheKey, cancellationToken).ConfigureAwait(false);
        VersionCatalogSnapshot? cachedSnapshot = null;
        var cacheFresh = false;

        if (cached is not null)
        {
            try
            {
                cachedSnapshot = JsonSerializer.Deserialize<VersionCatalogSnapshot>(cached.Value.PayloadJson);
                if (DateTimeOffset.TryParse(cached.Value.FetchedAt, out var fetchedAt))
                {
                    cacheFresh = DateTimeOffset.UtcNow - fetchedAt < CatalogTtl;
                }
            }
            catch
            {
                // Ignore corrupt cache entries.
            }
        }

        if (!forceRefresh && cacheFresh && cachedSnapshot is not null)
        {
            return cachedSnapshot with { IsStale = false, Source = "Fresh Cache" };
        }

        if (offline)
        {
            return cachedSnapshot is not null
                ? cachedSnapshot with { IsStale = true, Source = "Stale Cache (Offline)" }
                : Unavailable(toolId, "Offline mode is active and no cached version catalog exists.");
        }

        try
        {
            var fresh = await FetchCatalogAsync(toolId, cancellationToken).ConfigureAwait(false);
            if (fresh.AvailableVersions.Count > 0 || fresh.LatestStableVersion is not null || fresh.LatestLtsVersion is not null)
            {
                await _store.SaveFeedCacheAsync(
                    cacheKey,
                    JsonSerializer.Serialize(fresh),
                    DateTimeOffset.UtcNow.ToString("O"),
                    cancellationToken).ConfigureAwait(false);
            }
            return fresh;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return cachedSnapshot is not null
                ? cachedSnapshot with { IsStale = true, Source = "Stale Cache", Error = ex.Message }
                : Unavailable(toolId, ex.Message);
        }
    }

    private async Task<VersionCatalogSnapshot> FetchCatalogAsync(string toolId, CancellationToken ct)
    {
        var normalized = toolId.Trim().ToLowerInvariant();
        if (normalized == "dotnet")
        {
            return await FetchDotNetCatalogAsync(ct).ConfigureAwait(false);
        }
        if (normalized == "node")
        {
            return await FetchNodeCatalogAsync(ct).ConfigureAwait(false);
        }

        var def = _catalogue.FindById(toolId);
        var npmPkg = normalized switch
        {
            "npm" => "npm",
            "angular-cli" => "@angular/cli",
            _ => def?.NpmPackageName
        };

        if (!string.IsNullOrWhiteSpace(npmPkg))
        {
            return await FetchNpmCatalogAsync(toolId, npmPkg!, ct).ConfigureAwait(false);
        }

        if (def is not null && def.InstallStrategy != InstallStrategy.Manual && !string.IsNullOrWhiteSpace(def.WinGetPackageId))
        {
            return await FetchWinGetCatalogAsync(toolId, def.WinGetPackageId, ct).ConfigureAwait(false);
        }

        return Unavailable(toolId, "No version catalog provider is configured for this tool.");
    }

    private async Task<VersionCatalogSnapshot> FetchDotNetCatalogAsync(CancellationToken ct)
    {
        const string url = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json";
        using var resp = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(raw);
        var entries = new List<VersionCatalogEntry>();
        string? latestStable = null;
        string? latestLts = null;
        string? latestPreview = null;

        if (doc.RootElement.TryGetProperty("releases-index", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                var supportPhase = item.TryGetProperty("support-phase", out var sp) ? sp.GetString() : null;
                var sdkVer = item.TryGetProperty("latest-sdk", out var sEl) ? sEl.GetString() : null;
                var releaseType = item.TryGetProperty("release-type", out var rt) ? rt.GetString() : null;
                var channelVer = item.TryGetProperty("channel-version", out var ch) ? ch.GetString() : null;
                var latestDate = item.TryGetProperty("latest-release-date", out var dt) ? dt.GetString() : null;

                if (string.IsNullOrWhiteSpace(sdkVer)) continue;

                var isEol = string.Equals(supportPhase, "eol", StringComparison.OrdinalIgnoreCase);
                var isPreview = string.Equals(supportPhase, "preview", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(supportPhase, "go-live", StringComparison.OrdinalIgnoreCase);
                var isLts = string.Equals(releaseType, "lts", StringComparison.OrdinalIgnoreCase);

                var channel = isEol
                    ? VersionChannel.Deprecated
                    : isPreview
                        ? VersionChannel.Preview
                        : isLts
                            ? VersionChannel.Lts
                            : VersionChannel.Stable;

                entries.Add(new VersionCatalogEntry(
                    Version: sdkVer,
                    Channel: channel,
                    IsSupported: !isEol,
                    ReleaseDate: latestDate,
                    Notes: channelVer is not null ? $".NET {channelVer} ({supportPhase ?? releaseType})" : supportPhase));

                if (!isEol && !isPreview && latestStable is null)
                {
                    latestStable = sdkVer;
                }
                if (!isEol && isLts && latestLts is null)
                {
                    latestLts = sdkVer;
                }
                if (isPreview && latestPreview is null)
                {
                    latestPreview = sdkVer;
                }

                if (entries.Count >= 16) break;
            }
        }

        return new VersionCatalogSnapshot(
            ToolId: "dotnet",
            AvailableVersions: entries,
            LatestStableVersion: latestStable,
            LatestLtsVersion: latestLts,
            LatestPrereleaseVersion: latestPreview,
            RecommendedVersion: latestLts ?? latestStable,
            Source: "Live (dotnet/release-metadata)",
            RetrievedAt: DateTimeOffset.UtcNow.ToString("O"),
            IsStale: false);
    }

    private async Task<VersionCatalogSnapshot> FetchNodeCatalogAsync(CancellationToken ct)
    {
        const string url = "https://nodejs.org/dist/index.json";
        using var resp = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(raw);
        var entries = new List<VersionCatalogEntry>();
        string? latestStable = null;
        string? latestLts = null;
        var seenMajors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var verRaw = item.TryGetProperty("version", out var vEl) ? vEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(verRaw)) continue;
                var ver = verRaw.TrimStart('v');
                var major = ver.Split('.')[0];

                var isLts = item.TryGetProperty("lts", out var ltsEl) && ltsEl.ValueKind == JsonValueKind.String;
                var ltsName = isLts ? ltsEl.GetString() : null;
                var date = item.TryGetProperty("date", out var dEl) ? dEl.GetString() : null;

                latestStable ??= ver;
                if (isLts && latestLts is null)
                {
                    latestLts = ver;
                }

                if (seenMajors.Add(major) || entries.Count < 8)
                {
                    entries.Add(new VersionCatalogEntry(
                        Version: ver,
                        Channel: isLts ? VersionChannel.Lts : VersionChannel.Stable,
                        IsSupported: true,
                        ReleaseDate: date,
                        Notes: isLts ? $"LTS ({ltsName})" : "Current"));
                }

                if (entries.Count >= 16) break;
            }
        }

        return new VersionCatalogSnapshot(
            ToolId: "node",
            AvailableVersions: entries,
            LatestStableVersion: latestStable,
            LatestLtsVersion: latestLts,
            LatestPrereleaseVersion: null,
            RecommendedVersion: latestLts ?? latestStable,
            Source: "Live (nodejs.org)",
            RetrievedAt: DateTimeOffset.UtcNow.ToString("O"),
            IsStale: false);
    }

    private async Task<VersionCatalogSnapshot> FetchNpmCatalogAsync(string toolId, string packageName, CancellationToken ct)
    {
        var encoded = Uri.EscapeDataString(packageName);
        var url = $"https://registry.npmjs.org/{encoded}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.ParseAdd("application/vnd.npm.install-v1+json, application/json");

        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(raw);
        string? latest = null;
        string? lts = null;
        string? next = null;

        if (doc.RootElement.TryGetProperty("dist-tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
        {
            if (tags.TryGetProperty("latest", out var l)) latest = l.GetString();
            if (tags.TryGetProperty("lts", out var ltsEl)) lts = ltsEl.GetString();
            if (tags.TryGetProperty("next", out var n)) next = n.GetString();
        }

        var validLts = !string.IsNullOrWhiteSpace(lts) &&
                       SemverMatcher.ParseSemver(lts) is not null &&
                       !lts.Split('+')[0].Contains('-', StringComparison.Ordinal)
            ? lts
            : null;

        var entries = new List<VersionCatalogEntry>();
        if (doc.RootElement.TryGetProperty("versions", out var versions) && versions.ValueKind == JsonValueKind.Object)
        {
            var allVers = versions.EnumerateObject()
                .Select(p => p.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(v => SemverMatcher.ParseSemver(v))
                .ThenByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                .Take(15)
                .ToList();

            foreach (var v in allVers)
            {
                var isPre = v.Split('+')[0].Contains('-', StringComparison.Ordinal);
                var channel = v == validLts
                    ? VersionChannel.Lts
                    : isPre
                        ? VersionChannel.Preview
                        : VersionChannel.Stable;

                entries.Add(new VersionCatalogEntry(v, channel, IsSupported: true));
            }
        }

        var latestStable = (!string.IsNullOrWhiteSpace(latest) &&
                            SemverMatcher.ParseSemver(latest) is not null &&
                            !latest.Split('+')[0].Contains('-', StringComparison.Ordinal))
            ? latest
            : entries.FirstOrDefault(e => e.Channel is VersionChannel.Stable or VersionChannel.Lts)?.Version;

        return new VersionCatalogSnapshot(
            ToolId: toolId,
            AvailableVersions: entries,
            LatestStableVersion: latestStable,
            LatestLtsVersion: validLts,
            LatestPrereleaseVersion: next ?? entries.FirstOrDefault(e => e.Channel == VersionChannel.Preview)?.Version,
            RecommendedVersion: validLts ?? latestStable,
            Source: $"Live (registry.npmjs.org/{packageName})",
            RetrievedAt: DateTimeOffset.UtcNow.ToString("O"),
            IsStale: false);
    }

    private async Task<VersionCatalogSnapshot> FetchWinGetCatalogAsync(string toolId, string winGetPackageId, CancellationToken ct)
    {
        var result = await _processRunner(
            "winget",
            ["show", "--id", winGetPackageId, "--exact", "--versions", "--accept-source-agreements"],
            TimeSpan.FromSeconds(15),
            ct).ConfigureAwait(false);

        if (result.Cancelled)
        {
            throw new OperationCanceledException(ct);
        }
        if (result.TimedOut)
        {
            throw new TimeoutException($"WinGet version lookup timed out for '{winGetPackageId}'.");
        }
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Stdout))
        {
            throw new InvalidOperationException($"WinGet version lookup failed for '{winGetPackageId}' (exit code {result.ExitCode}).");
        }

        return ParseWinGetVersionsOutput(toolId, winGetPackageId, result.Stdout);
    }

    internal static VersionCatalogSnapshot ParseWinGetVersionsOutput(string toolId, string winGetPackageId, string stdout)
    {
        var parsedVersions = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var versionLineRegex = new Regex(@"^[0-9]+(\.[0-9]+){0,3}(?:-[A-Za-z0-9\.-]+)?(?:\+[A-Za-z0-9\.-]+)?$", RegexOptions.Compiled);

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (!versionLineRegex.IsMatch(trimmed)) continue;
            if (seen.Add(trimmed))
            {
                parsedVersions.Add(trimmed);
            }
        }

        if (parsedVersions.Count == 0)
        {
            return Unavailable(toolId, $"No parseable versions returned by WinGet for '{winGetPackageId}'.");
        }

        var sorted = parsedVersions
            .OrderByDescending(v => SemverMatcher.ParseSemver(v))
            .ThenByDescending(v => v, StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .Select(v =>
            {
                var isPre = v.Split('+')[0].Contains('-', StringComparison.Ordinal);
                return new VersionCatalogEntry(
                    Version: v,
                    Channel: isPre ? VersionChannel.Preview : VersionChannel.Stable,
                    IsSupported: true);
            })
            .ToList();

        var latestStable = sorted.FirstOrDefault(v => v.Channel == VersionChannel.Stable)?.Version;
        var latestPre = sorted.FirstOrDefault(v => v.Channel == VersionChannel.Preview)?.Version;

        return new VersionCatalogSnapshot(
            ToolId: toolId,
            AvailableVersions: sorted,
            LatestStableVersion: latestStable,
            LatestLtsVersion: null,
            LatestPrereleaseVersion: latestPre,
            RecommendedVersion: latestStable,
            Source: $"Live (WinGet: {winGetPackageId})",
            RetrievedAt: DateTimeOffset.UtcNow.ToString("O"),
            IsStale: false);
    }

    private static VersionCatalogSnapshot Unavailable(string toolId, string error) =>
        new(
            ToolId: toolId,
            AvailableVersions: [],
            LatestStableVersion: null,
            LatestLtsVersion: null,
            LatestPrereleaseVersion: null,
            RecommendedVersion: null,
            Source: "Unavailable",
            RetrievedAt: null,
            IsStale: true,
            Error: error);
}
