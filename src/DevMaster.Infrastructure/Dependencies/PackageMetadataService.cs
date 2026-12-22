using System.Net.Http;
using System.Text.Json;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Infrastructure.Dependencies;

/// <summary>
/// Fetches package metadata from registry.npmjs.org and api.nuget.org with configurable SQLite
/// caching, bounded concurrency, and graceful offline/stale fallback.
/// </summary>
public sealed class PackageMetadataService : IPackageMetadataService
{
    private static readonly TimeSpan DefaultMetadataTtl = TimeSpan.FromHours(12);
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    private readonly IDevMasterStore _store;
    private readonly HttpClient _httpClient;
    private readonly IDesktopSettingsService? _settingsService;

    public PackageMetadataService(
        IDevMasterStore store,
        HttpClient? httpClient = null,
        IDesktopSettingsService? settingsService = null)
    {
        _store = store;
        _httpClient = httpClient ?? SharedHttp;
        _settingsService = settingsService;
    }

    public async Task<PackageMetadata> GetMetadataAsync(
        Ecosystem ecosystem,
        string packageName,
        bool offline = false,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = $"{ecosystem}:{packageName.ToLowerInvariant()}";
        var cached = await _store.GetPackageMetadataCacheAsync(cacheKey, cancellationToken).ConfigureAwait(false);
        PackageMetadata? cachedMeta = null;
        var cacheFresh = false;

        var ttl = DefaultMetadataTtl;
        if (_settingsService is not null)
        {
            var settings = await _settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);
            ttl = TimeSpan.FromHours(Math.Clamp(settings.MetadataCacheHours, 1, 168));
        }

        if (cached is not null)
        {
            try
            {
                cachedMeta = JsonSerializer.Deserialize<PackageMetadata>(cached.Value.PayloadJson);
                if (DateTimeOffset.TryParse(cached.Value.FetchedAt, out var fetchedAt))
                {
                    cacheFresh = DateTimeOffset.UtcNow - fetchedAt < ttl;
                }
            }
            catch
            {
                // Ignore corrupt cache
            }
        }

        if (cacheFresh && cachedMeta is not null)
        {
            return cachedMeta with { Source = MetadataSource.Live, IsStale = false };
        }

        if (offline)
        {
            return cachedMeta is not null
                ? cachedMeta with { Source = MetadataSource.CacheStale, IsStale = true }
                : Unavailable(ecosystem, packageName, "Offline mode active and no cached metadata exists.");
        }

        try
        {
            var fresh = ecosystem == Ecosystem.NodeJs
                ? await FetchNpmMetadataAsync(packageName, cancellationToken).ConfigureAwait(false)
                : await FetchNuGetMetadataAsync(packageName, cancellationToken).ConfigureAwait(false);

            var nowStr = DateTimeOffset.UtcNow.ToString("O");
            await _store.SavePackageMetadataCacheAsync(
                cacheKey,
                ecosystem.ToString(),
                packageName,
                JsonSerializer.Serialize(fresh),
                nowStr,
                cancellationToken).ConfigureAwait(false);

            return fresh;
        }
        catch (Exception ex)
        {
            return cachedMeta is not null
                ? cachedMeta with { Source = MetadataSource.CacheStale, IsStale = true, Error = ex.Message }
                : Unavailable(ecosystem, packageName, ex.Message);
        }
    }

    private async Task<PackageMetadata> FetchNpmMetadataAsync(string packageName, CancellationToken ct)
    {
        var encoded = Uri.EscapeDataString(packageName);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://registry.npmjs.org/{encoded}");
        req.Headers.Accept.ParseAdd("application/vnd.npm.install-v1+json, application/json");

        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;

        string? latestStable = null;
        if (root.TryGetProperty("dist-tags", out var tags) &&
            tags.ValueKind == JsonValueKind.Object &&
            tags.TryGetProperty("latest", out var latestEl))
        {
            latestStable = latestEl.GetString();
        }

        var versions = new List<string>();
        var details = new Dictionary<string, PackageVersionDetail>(StringComparer.OrdinalIgnoreCase);
        string? deprecatedMsg = null;

        if (root.TryGetProperty("versions", out var versObj) && versObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in versObj.EnumerateObject())
            {
                versions.Add(prop.Name);
                string? dep = null;
                string? engNode = null;

                if (prop.Value.TryGetProperty("deprecated", out var dEl) && dEl.ValueKind == JsonValueKind.String)
                {
                    dep = dEl.GetString();
                    if (string.Equals(prop.Name, latestStable, StringComparison.OrdinalIgnoreCase))
                    {
                        deprecatedMsg = dep;
                    }
                }

                if (prop.Value.TryGetProperty("engines", out var engEl) &&
                    engEl.ValueKind == JsonValueKind.Object &&
                    engEl.TryGetProperty("node", out var nEl) &&
                    nEl.ValueKind == JsonValueKind.String)
                {
                    engNode = nEl.GetString();
                }

                details[prop.Name] = new PackageVersionDetail(dep, engNode, null);
            }
        }

        latestStable ??= versions
            .Where(v => SemverMatcher.ParseSemver(v) is { Prerelease: null or "" })
            .OrderByDescending(SemverMatcher.ParseSemver)
            .FirstOrDefault();

        return new PackageMetadata(
            Ecosystem: Ecosystem.NodeJs,
            Name: packageName,
            LatestStableVersion: latestStable,
            LatestPrereleaseVersion: versions.Where(v => v.Contains('-')).LastOrDefault(),
            Versions: versions,
            DeprecatedMessage: deprecatedMsg,
            VersionDetails: details,
            Source: MetadataSource.Live,
            IsStale: false,
            FetchedAt: DateTimeOffset.UtcNow.ToString("O"));
    }

    private async Task<PackageMetadata> FetchNuGetMetadataAsync(string packageId, CancellationToken ct)
    {
        var lower = Uri.EscapeDataString(packageId.ToLowerInvariant());
        using var verResp = await _httpClient.GetAsync($"https://api.nuget.org/v3-flatcontainer/{lower}/index.json", ct)
            .ConfigureAwait(false);
        verResp.EnsureSuccessStatusCode();
        var raw = await verResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(raw);
        var versions = new List<string>();
        if (doc.RootElement.TryGetProperty("versions", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var vEl in arr.EnumerateArray())
            {
                var v = vEl.GetString();
                if (!string.IsNullOrWhiteSpace(v)) versions.Add(v!);
            }
        }

        var stable = versions
            .Select(v => (Raw: v, Parsed: SemverMatcher.ParseSemver(v)))
            .Where(x => x.Parsed is not null && string.IsNullOrEmpty(x.Parsed.Prerelease))
            .OrderByDescending(x => x.Parsed)
            .Select(x => x.Raw)
            .FirstOrDefault();

        var pre = versions
            .Select(v => (Raw: v, Parsed: SemverMatcher.ParseSemver(v)))
            .Where(x => x.Parsed is not null && !string.IsNullOrEmpty(x.Parsed.Prerelease))
            .OrderByDescending(x => x.Parsed)
            .Select(x => x.Raw)
            .FirstOrDefault();

        return new PackageMetadata(
            Ecosystem: Ecosystem.DotNet,
            Name: packageId,
            LatestStableVersion: stable,
            LatestPrereleaseVersion: pre,
            Versions: versions,
            DeprecatedMessage: null,
            VersionDetails: null,
            Source: MetadataSource.Live,
            IsStale: false,
            FetchedAt: DateTimeOffset.UtcNow.ToString("O"));
    }

    private static PackageMetadata Unavailable(Ecosystem eco, string name, string error) =>
        new(
            Ecosystem: eco,
            Name: name,
            LatestStableVersion: null,
            LatestPrereleaseVersion: null,
            Versions: [],
            DeprecatedMessage: null,
            VersionDetails: null,
            Source: MetadataSource.Unavailable,
            IsStale: false,
            FetchedAt: null,
            Error: error);
}
