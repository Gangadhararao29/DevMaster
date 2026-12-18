using System.Net.Http;
using System.Text;
using System.Text.Json;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Launch;
using DevMaster.Infrastructure.Runs;

namespace DevMaster.Infrastructure.Dependencies;

/// <summary>
/// Queries npm bulk advisory API (with npm/pnpm CLI fallbacks) + NuGet vulnerability data
/// and accurately reports partial or unavailable scan states without false-clean results.
/// </summary>
public sealed class SecurityAuditService : ISecurityAuditService
{
    private const int MaxDotnetAuditTargets = 20;
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    public async Task<SecurityAuditOutcome> AuditAsync(
        ProjectDependencyContext context,
        IReadOnlyList<NormalizedDependency> dependencies,
        bool offline,
        CancellationToken cancellationToken = default)
    {
        var findings = new List<VulnerabilityFinding>();
        var sources = new List<string>();
        var warnings = new List<string>();

        if (offline)
        {
            return new SecurityAuditOutcome(
                VulnerabilityAuditStatus.ScanUnavailable,
                "Vulnerability audit skipped in offline mode.",
                findings,
                sources,
                warnings);
        }

        var allNodeDeps = dependencies.Where(d => d.Ecosystem == Ecosystem.NodeJs).ToList();
        var auditableNodeDeps = allNodeDeps
            .Where(d => !string.IsNullOrWhiteSpace(d.ResolvedVersion) && SemverMatcher.ExtractFirstVersion(d.ResolvedVersion) is not null)
            .ToList();
        var dotnetDeps = dependencies.Where(d => d.Ecosystem == Ecosystem.DotNet).ToList();

        var incomplete = context.MissingLockfiles.Count > 0;
        var executedAny = false;

        if (allNodeDeps.Any(d => string.IsNullOrWhiteSpace(d.LockfilePath)))
        {
            incomplete = true;
            warnings.Add("One or more Node.js packages are not backed by a lockfile; vulnerability scan is based on declared ranges and is incomplete.");
        }

        if (allNodeDeps.Count > 0)
        {
            executedAny = true;
            var nodeScanned = false;

            if (auditableNodeDeps.Count < allNodeDeps.Count)
            {
                incomplete = true;
                var unresolvable = allNodeDeps.Count - auditableNodeDeps.Count;
                warnings.Add($"{unresolvable} Node.js package(s) lack concrete resolved versions (missing or incomplete lockfile).");
            }

            if (auditableNodeDeps.Count > 0)
            {
                try
                {
                    var npmFindings = await QueryNpmBulkAdvisoriesAsync(auditableNodeDeps, cancellationToken).ConfigureAwait(false);
                    findings.AddRange(npmFindings);
                    sources.Add("registry.npmjs.org bulk advisory");
                    nodeScanned = true;
                }
                catch (Exception ex)
                {
                    warnings.Add($"npm bulk advisory lookup failed: {ex.Message}");
                }
            }

            if (!nodeScanned)
            {
                var (cliOk, cliSource, cliFindings, cliWarnings) = await RunNodeAuditCliFallbackAsync(
                    context, allNodeDeps, cancellationToken).ConfigureAwait(false);
                warnings.AddRange(cliWarnings);
                if (cliOk)
                {
                    findings.AddRange(cliFindings);
                    if (!string.IsNullOrWhiteSpace(cliSource))
                    {
                        sources.Add(cliSource);
                    }
                    nodeScanned = true;
                }
                else
                {
                    incomplete = true;
                }
            }
        }

        if (dotnetDeps.Count > 0)
        {
            executedAny = true;
            if (context.DotnetAuditTargets.Count == 0)
            {
                incomplete = true;
                warnings.Add(".NET dependencies were found, but no .NET project targets were available for vulnerability auditing.");
            }
            else
            {
                if (context.DotnetAuditTargets.Count > MaxDotnetAuditTargets)
                {
                    incomplete = true;
                    warnings.Add($"Only the first {MaxDotnetAuditTargets} of {context.DotnetAuditTargets.Count} .NET project targets were audited.");
                }

                var dotnetRanAny = false;
                foreach (var target in context.DotnetAuditTargets.Take(MaxDotnetAuditTargets))
                {
                    var fullProjPath = Path.Combine(context.ProjectPath, target.Target);
                    if (!File.Exists(fullProjPath))
                    {
                        incomplete = true;
                        warnings.Add($"dotnet vulnerable check skipped missing target '{target.Target}'.");
                        continue;
                    }

                    var check = await RunDotnetVulnerableCheckAsync(fullProjPath, cancellationToken).ConfigureAwait(false);
                    warnings.AddRange(check.Warnings);

                    if (check.Succeeded)
                    {
                        dotnetRanAny = true;
                        findings.AddRange(check.Findings);
                        if (check.Incomplete)
                        {
                            incomplete = true;
                        }
                    }
                    else
                    {
                        incomplete = true;
                        if (!string.IsNullOrWhiteSpace(check.Error))
                        {
                            warnings.Add($"dotnet vulnerable check ({target.Target}): {check.Error}");
                        }
                    }
                }

                if (dotnetRanAny)
                {
                    sources.Add("dotnet list package --vulnerable");
                }
            }
        }

        if (!executedAny)
        {
            if (context.MissingLockfiles.Count > 0)
            {
                return new SecurityAuditOutcome(
                    VulnerabilityAuditStatus.IncompleteAnalysis,
                    "No auditable resolved packages found; lockfile(s) are missing.",
                    findings,
                    sources,
                    warnings);
            }

            return new SecurityAuditOutcome(
                VulnerabilityAuditStatus.Clean,
                "No auditable packages discovered.",
                findings,
                sources,
                warnings);
        }

        if (sources.Count == 0)
        {
            return new SecurityAuditOutcome(
                VulnerabilityAuditStatus.ScanUnavailable,
                "Security audit sources were unreachable or unavailable.",
                findings,
                sources,
                warnings);
        }

        var status = findings.Count > 0
            ? VulnerabilityAuditStatus.VulnerabilitiesFound
            : incomplete
                ? VulnerabilityAuditStatus.IncompleteAnalysis
                : VulnerabilityAuditStatus.Clean;

        var summary = findings.Count > 0
            ? $"Found {findings.Count} vulnerability/vulnerabilities ({findings.Count(f => f.Severity is VulnerabilitySeverity.Critical or VulnerabilitySeverity.High)} Critical/High)" +
              (incomplete ? " (partial scan: some targets or packages were incomplete)." : ".")
            : incomplete
                ? "No vulnerabilities reported for scanned ecosystems, though one or more audit checks were incomplete."
                : "No known vulnerabilities detected.";

        return new SecurityAuditOutcome(status, summary, findings, sources, warnings);
    }

    private static async Task<List<VulnerabilityFinding>> QueryNpmBulkAdvisoriesAsync(
        IReadOnlyList<NormalizedDependency> nodeDeps,
        CancellationToken ct)
    {
        var payloadMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var dep in nodeDeps)
        {
            var clean = SemverMatcher.ExtractFirstVersion(dep.ResolvedVersion);
            if (clean is null) continue;
            if (!payloadMap.TryGetValue(dep.Name, out var list))
            {
                list = [];
                payloadMap[dep.Name] = list;
            }
            if (!list.Contains(clean, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(clean);
            }
        }

        if (payloadMap.Count == 0) return [];

        var jsonBody = JsonSerializer.Serialize(payloadMap);
        using var content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        using var resp = await SharedHttp.PostAsync("https://registry.npmjs.org/-/npm/v1/security/advisories/bulk", content, ct)
            .ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(raw);
        var findings = new List<VulnerabilityFinding>();
        var nowStr = DateTimeOffset.UtcNow.ToString("O");

        if (doc.RootElement.ValueKind != JsonValueKind.Object) return findings;

        foreach (var pkgProp in doc.RootElement.EnumerateObject())
        {
            if (pkgProp.Value.ValueKind != JsonValueKind.Array) continue;
            var dep = nodeDeps.FirstOrDefault(d => d.Name.Equals(pkgProp.Name, StringComparison.OrdinalIgnoreCase));

            foreach (var adv in pkgProp.Value.EnumerateArray())
            {
                var id = adv.TryGetProperty("id", out var idEl) ? idEl.ToString() : Guid.NewGuid().ToString("N")[..8];
                var title = adv.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "Security Advisory" : "Security Advisory";
                var sevStr = adv.TryGetProperty("severity", out var sEl) ? sEl.GetString() : "moderate";
                var range = adv.TryGetProperty("vulnerable_versions", out var vEl) ? vEl.GetString() ?? "*" : "*";
                var url = adv.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;

                findings.Add(new VulnerabilityFinding(
                    Id: $"npm-{id}-{pkgProp.Name}",
                    AdvisoryIds: [$"NPM-{id}"],
                    Title: title,
                    Severity: ParseSeverity(sevStr),
                    Ecosystem: Ecosystem.NodeJs,
                    PackageName: pkgProp.Name,
                    AffectedVersion: dep?.ResolvedVersion,
                    VulnerableRange: range,
                    PatchedVersion: null,
                    Classification: dep?.Classification ?? DependencyClassification.Direct,
                    Source: "npm Bulk Advisory API",
                    AdvisoryUrl: url,
                    ScannedAt: nowStr,
                    DependencyId: dep?.Id,
                    SourceManifest: dep?.SourceManifest,
                    PackageManager: dep?.PackageManager));
            }
        }

        return findings;
    }

    private static async Task<(bool Succeeded, string? Source, List<VulnerabilityFinding> Findings, List<string> Warnings)> RunNodeAuditCliFallbackAsync(
        ProjectDependencyContext context,
        IReadOnlyList<NormalizedDependency> nodeDeps,
        CancellationToken ct)
    {
        var findings = new List<VulnerabilityFinding>();
        var warnings = new List<string>();

        var preferPnpm = context.PackageManagers.Contains(PackageManagerKind.Pnpm)
            || context.DetectedLockfiles.Any(l => l.EndsWith("pnpm-lock.yaml", StringComparison.OrdinalIgnoreCase));

        var candidates = preferPnpm
            ? new[] { ("pnpm", "pnpm.cmd", PackageManagerKind.Pnpm), ("npm", "npm.cmd", PackageManagerKind.Npm) }
            : new[] { ("npm", "npm.cmd", PackageManagerKind.Npm), ("pnpm", "pnpm.cmd", PackageManagerKind.Pnpm) };

        foreach (var (toolName, exeName, pmKind) in candidates)
        {
            var exePath = LaunchToolDetector.FindOnPath(exeName);
            if (string.IsNullOrWhiteSpace(exePath)) continue;

            var result = await ProcessRunner.RunAsync(
                exePath,
                ["audit", "--json"],
                workingDirectory: context.ProjectPath,
                timeout: TimeSpan.FromSeconds(30),
                cancellationToken: ct).ConfigureAwait(false);

            if (result.Cancelled || result.TimedOut)
            {
                warnings.Add($"{toolName} audit {(result.TimedOut ? "timed out" : "was cancelled")}.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(result.Stdout))
            {
                if (!string.IsNullOrWhiteSpace(result.Stderr))
                {
                    warnings.Add($"{toolName} audit failed: {result.Stderr.Trim()}");
                }
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(result.Stdout);
                var root = doc.RootElement;

                if (root.TryGetProperty("error", out var errEl))
                {
                    var msg = errEl.TryGetProperty("summary", out var sumEl)
                        ? sumEl.GetString()
                        : errEl.ToString();
                    warnings.Add($"{toolName} audit returned error: {msg}");
                    continue;
                }

                var nowStr = DateTimeOffset.UtcNow.ToString("O");
                ParseNodeAuditJson(root, nodeDeps, pmKind, $"{toolName} audit --json", nowStr, findings);
                return (true, $"{toolName} audit --json", findings, warnings);
            }
            catch (JsonException ex)
            {
                warnings.Add($"{toolName} audit produced invalid JSON: {ex.Message}");
            }
        }

        return (false, null, findings, warnings);
    }

    internal static void ParseNodeAuditJson(
        JsonElement root,
        IReadOnlyList<NormalizedDependency> nodeDeps,
        PackageManagerKind pmKind,
        string sourceLabel,
        string nowStr,
        List<VulnerabilityFinding> findings)
    {
        // npm v7+ format: { "vulnerabilities": { "<pkg>": { "severity": "...", "range": "...", "via": [ ... ], "fixAvailable": ... } } }
        if (root.TryGetProperty("vulnerabilities", out var vulnsEl) && vulnsEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var pkgProp in vulnsEl.EnumerateObject())
            {
                var pkgName = pkgProp.Name;
                var vObj = pkgProp.Value;
                if (vObj.ValueKind != JsonValueKind.Object) continue;

                var dep = nodeDeps.FirstOrDefault(d => d.Name.Equals(pkgName, StringComparison.OrdinalIgnoreCase));
                var sevStr = vObj.TryGetProperty("severity", out var sEl) ? sEl.GetString() : "moderate";
                var range = vObj.TryGetProperty("range", out var rEl) ? rEl.GetString() ?? "*" : "*";

                var viaTitles = new List<string>();
                string? advisoryUrl = null;
                if (vObj.TryGetProperty("via", out var viaEl) && viaEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var viaItem in viaEl.EnumerateArray())
                    {
                        if (viaItem.ValueKind == JsonValueKind.Object)
                        {
                            if (viaItem.TryGetProperty("title", out var tEl) && tEl.GetString() is { } t)
                                viaTitles.Add(t);
                            if (advisoryUrl is null && viaItem.TryGetProperty("url", out var uEl))
                                advisoryUrl = uEl.GetString();
                        }
                    }
                }

                var title = viaTitles.Count > 0 ? viaTitles[0] : $"{pkgName} vulnerability";
                findings.Add(new VulnerabilityFinding(
                    Id: $"{pmKind.ToString().ToLowerInvariant()}-audit-{pkgName}-{findings.Count}",
                    AdvisoryIds: [advisoryUrl ?? $"{pmKind} Advisory"],
                    Title: title,
                    Severity: ParseSeverity(sevStr),
                    Ecosystem: Ecosystem.NodeJs,
                    PackageName: pkgName,
                    AffectedVersion: dep?.ResolvedVersion,
                    VulnerableRange: range,
                    PatchedVersion: null,
                    Classification: dep?.Classification ?? DependencyClassification.Direct,
                    Source: sourceLabel,
                    AdvisoryUrl: advisoryUrl,
                    ScannedAt: nowStr,
                    DependencyId: dep?.Id,
                    SourceManifest: dep?.SourceManifest,
                    PackageManager: dep?.PackageManager ?? pmKind));
            }
            return;
        }

        // pnpm / npm v6 format: { "advisories": { "<id>": { "module_name": "...", "severity": "...", "title": "...", "url": "...", "vulnerable_versions": "...", "patched_versions": "..." } } }
        if (root.TryGetProperty("advisories", out var advsEl) && advsEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var advProp in advsEl.EnumerateObject())
            {
                var adv = advProp.Value;
                if (adv.ValueKind != JsonValueKind.Object) continue;

                var pkgName = adv.TryGetProperty("module_name", out var mEl) ? mEl.GetString() ?? string.Empty : string.Empty;
                if (string.IsNullOrWhiteSpace(pkgName)) continue;

                var dep = nodeDeps.FirstOrDefault(d => d.Name.Equals(pkgName, StringComparison.OrdinalIgnoreCase));
                var title = adv.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "Security Advisory" : "Security Advisory";
                var sevStr = adv.TryGetProperty("severity", out var sEl) ? sEl.GetString() : "moderate";
                var range = adv.TryGetProperty("vulnerable_versions", out var vEl) ? vEl.GetString() ?? "*" : "*";
                var patched = adv.TryGetProperty("patched_versions", out var pEl) ? pEl.GetString() : null;
                var url = adv.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;

                findings.Add(new VulnerabilityFinding(
                    Id: $"{pmKind.ToString().ToLowerInvariant()}-{advProp.Name}-{pkgName}",
                    AdvisoryIds: [$"ADV-{advProp.Name}"],
                    Title: title,
                    Severity: ParseSeverity(sevStr),
                    Ecosystem: Ecosystem.NodeJs,
                    PackageName: pkgName,
                    AffectedVersion: dep?.ResolvedVersion,
                    VulnerableRange: range,
                    PatchedVersion: patched,
                    Classification: dep?.Classification ?? DependencyClassification.Direct,
                    Source: sourceLabel,
                    AdvisoryUrl: url,
                    ScannedAt: nowStr,
                    DependencyId: dep?.Id,
                    SourceManifest: dep?.SourceManifest,
                    PackageManager: dep?.PackageManager ?? pmKind));
            }
        }
    }

    internal sealed record DotnetVulnCheckResult(
        bool Succeeded,
        bool Incomplete,
        List<VulnerabilityFinding> Findings,
        List<string> Warnings,
        string? Error);

    private static async Task<DotnetVulnCheckResult> RunDotnetVulnerableCheckAsync(
        string projectFilePath,
        CancellationToken ct)
    {
        var findings = new List<VulnerabilityFinding>();
        var warnings = new List<string>();
        try
        {
            var dotnetExe = LaunchToolDetector.FindOnPath("dotnet.exe") ?? "dotnet";
            var result = await ProcessRunner.RunAsync(
                dotnetExe,
                ["list", projectFilePath, "package", "--vulnerable", "--include-transitive", "--format", "json"],
                workingDirectory: Path.GetDirectoryName(projectFilePath),
                timeout: TimeSpan.FromSeconds(30),
                cancellationToken: ct).ConfigureAwait(false);

            if (result.TimedOut)
            {
                return new DotnetVulnCheckResult(false, true, findings, warnings, "Timed out after 30s.");
            }

            if (result.Cancelled)
            {
                return new DotnetVulnCheckResult(false, true, findings, warnings, "Cancelled.");
            }

            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Stdout))
            {
                var err = string.IsNullOrWhiteSpace(result.Stderr) ? $"Exit code {result.ExitCode}" : result.Stderr.Trim();
                return new DotnetVulnCheckResult(false, true, findings, warnings, err);
            }

            return ParseDotnetVulnerableJson(result.Stdout, projectFilePath);
        }
        catch (Exception ex)
        {
            return new DotnetVulnCheckResult(false, true, findings, warnings, ex.Message);
        }
    }

    internal static DotnetVulnCheckResult ParseDotnetVulnerableJson(string json, string projectFilePath)
    {
        var findings = new List<VulnerabilityFinding>();
        var warnings = new List<string>();
        var incomplete = false;
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var nowStr = DateTimeOffset.UtcNow.ToString("O");

        if (root.TryGetProperty("problems", out var rootProblems) && rootProblems.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in rootProblems.EnumerateArray())
            {
                var text = p.TryGetProperty("text", out var tEl) ? tEl.GetString() : p.ToString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    incomplete = true;
                    warnings.Add($"dotnet vulnerable check ({Path.GetFileName(projectFilePath)}): {text}");
                }
            }
        }

        if (root.TryGetProperty("projects", out var projectsEl) && projectsEl.ValueKind == JsonValueKind.Array)
        {
            var projectCount = 0;
            foreach (var proj in projectsEl.EnumerateArray())
            {
                projectCount++;
                if (proj.TryGetProperty("problems", out var projProblems) && projProblems.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in projProblems.EnumerateArray())
                    {
                        var text = p.TryGetProperty("text", out var tEl) ? tEl.GetString() : p.ToString();
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            incomplete = true;
                            warnings.Add($"dotnet vulnerable check ({Path.GetFileName(projectFilePath)}): {text}");
                        }
                    }
                }

                if (!proj.TryGetProperty("frameworks", out var frameworksEl) || frameworksEl.ValueKind != JsonValueKind.Array || frameworksEl.GetArrayLength() == 0)
                {
                    incomplete = true;
                    warnings.Add($"Project '{Path.GetFileName(projectFilePath)}' has no restored frameworks; run 'dotnet restore' for complete NuGet vulnerability results.");
                    continue;
                }

                foreach (var fw in frameworksEl.EnumerateArray())
                {
                    ExtractNuGetVulnArray(fw, "topLevelPackages", DependencyClassification.Direct, projectFilePath, nowStr, findings, seenKeys);
                    ExtractNuGetVulnArray(fw, "transitivePackages", DependencyClassification.Transitive, projectFilePath, nowStr, findings, seenKeys);
                }
            }

            if (projectCount == 0)
            {
                incomplete = true;
                warnings.Add($"No project entries returned by dotnet list package for '{Path.GetFileName(projectFilePath)}'.");
            }
        }
        else
        {
            incomplete = true;
            warnings.Add($"Unexpected JSON output from dotnet list package for '{Path.GetFileName(projectFilePath)}'.");
        }

        return new DotnetVulnCheckResult(true, incomplete, findings, warnings, null);
    }

    private static void ExtractNuGetVulnArray(
        JsonElement fw,
        string propName,
        DependencyClassification classification,
        string manifest,
        string nowStr,
        List<VulnerabilityFinding> findings,
        HashSet<string> seenKeys)
    {
        if (!fw.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        var manifestName = Path.GetFileName(manifest);

        foreach (var pkg in arr.EnumerateArray())
        {
            if (!pkg.TryGetProperty("vulnerabilities", out var vulns) || vulns.ValueKind != JsonValueKind.Array) continue;
            var pkgId = pkg.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
            var resolved = pkg.TryGetProperty("resolvedVersion", out var rvEl) ? rvEl.GetString() : null;

            foreach (var v in vulns.EnumerateArray())
            {
                var sev = v.TryGetProperty("severity", out var sEl) ? sEl.GetString() : "moderate";
                string? url = null;
                if (v.TryGetProperty("advisoryurl", out var uEl)) url = uEl.GetString();
                else if (v.TryGetProperty("advisoryUrl", out var uEl2)) url = uEl2.GetString();

                var dedupKey = $"{manifestName}|{pkgId}|{resolved}|{url}|{sev}";
                if (!seenKeys.Add(dedupKey)) continue;

                findings.Add(new VulnerabilityFinding(
                    Id: $"nuget-{pkgId}-{findings.Count}",
                    AdvisoryIds: [url ?? "NuGet Advisory"],
                    Title: $"{pkgId} vulnerable package advisory",
                    Severity: ParseSeverity(sev),
                    Ecosystem: Ecosystem.DotNet,
                    PackageName: pkgId,
                    AffectedVersion: resolved,
                    VulnerableRange: resolved ?? "*",
                    PatchedVersion: null,
                    Classification: classification,
                    Source: "dotnet list package --vulnerable",
                    AdvisoryUrl: url,
                    ScannedAt: nowStr,
                    SourceManifest: manifestName,
                    PackageManager: PackageManagerKind.NuGet));
            }
        }
    }

    private static VulnerabilitySeverity ParseSeverity(string? raw) =>
        raw?.Trim().ToLowerInvariant() switch
        {
            "critical" => VulnerabilitySeverity.Critical,
            "high" => VulnerabilitySeverity.High,
            "moderate" or "medium" => VulnerabilitySeverity.Moderate,
            "low" => VulnerabilitySeverity.Low,
            _ => VulnerabilitySeverity.Unknown
        };
}
