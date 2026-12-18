using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Infrastructure.Dependencies;

public sealed record SecurityAuditOutcome(
    VulnerabilityAuditStatus Status,
    string Summary,
    IReadOnlyList<VulnerabilityFinding> Findings,
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Queries npm bulk advisory API + NuGet vulnerability data (with CLI fallbacks)
/// and accurately reports partial or unavailable scan states.
/// </summary>
public sealed class SecurityAuditService
{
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

        var nodeDeps = dependencies.Where(d => d.Ecosystem == Ecosystem.NodeJs && !string.IsNullOrWhiteSpace(d.ResolvedVersion)).ToList();
        var dotnetDeps = dependencies.Where(d => d.Ecosystem == Ecosystem.DotNet).ToList();

        var incomplete = false;
        var executedAny = false;

        if (nodeDeps.Count > 0)
        {
            executedAny = true;
            try
            {
                var npmFindings = await QueryNpmBulkAdvisoriesAsync(nodeDeps, cancellationToken).ConfigureAwait(false);
                findings.AddRange(npmFindings);
                sources.Add("registry.npmjs.org bulk advisory");
            }
            catch (Exception ex)
            {
                incomplete = true;
                warnings.Add($"npm bulk advisory lookup failed: {ex.Message}");
            }
        }

        if (dotnetDeps.Count > 0)
        {
            executedAny = true;
            var dotnetRan = false;
            foreach (var target in context.DotnetAuditTargets.Take(6))
            {
                var fullProjPath = Path.Combine(context.ProjectPath, target.Target);
                if (!File.Exists(fullProjPath)) continue;

                var (ok, cliFindings, err) = await RunDotnetVulnerableCheckAsync(fullProjPath, cancellationToken).ConfigureAwait(false);
                if (ok)
                {
                    dotnetRan = true;
                    findings.AddRange(cliFindings);
                }
                else if (!string.IsNullOrWhiteSpace(err))
                {
                    warnings.Add($"dotnet vulnerable check ({target.Target}): {err}");
                }
            }

            if (dotnetRan)
            {
                sources.Add("dotnet list package --vulnerable");
            }
            else
            {
                incomplete = true;
            }
        }

        if (!executedAny)
        {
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
            ? $"Found {findings.Count} vulnerability/vulnerabilities ({findings.Count(f => f.Severity is VulnerabilitySeverity.Critical or VulnerabilitySeverity.High)} Critical/High)."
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

    private static async Task<(bool Succeeded, List<VulnerabilityFinding> Findings, string? Error)> RunDotnetVulnerableCheckAsync(
        string projectFilePath,
        CancellationToken ct)
    {
        var findings = new List<VulnerabilityFinding>();
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("list");
            psi.ArgumentList.Add(projectFilePath);
            psi.ArgumentList.Add("package");
            psi.ArgumentList.Add("--vulnerable");
            psi.ArgumentList.Add("--include-transitive");
            psi.ArgumentList.Add("--format");
            psi.ArgumentList.Add("json");

            using var proc = Process.Start(psi);
            if (proc is null) return (false, findings, "Could not spawn dotnet CLI.");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

            var stdout = await proc.StandardOutput.ReadToEndAsync(timeoutCts.Token).ConfigureAwait(false);
            var stderr = await proc.StandardError.ReadToEndAsync(timeoutCts.Token).ConfigureAwait(false);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                return (false, findings, string.IsNullOrWhiteSpace(stderr) ? $"Exit code {proc.ExitCode}" : stderr.Trim());
            }

            using var doc = JsonDocument.Parse(stdout);
            var nowStr = DateTimeOffset.UtcNow.ToString("O");
            if (doc.RootElement.TryGetProperty("projects", out var projectsEl) && projectsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var proj in projectsEl.EnumerateArray())
                {
                    if (!proj.TryGetProperty("frameworks", out var frameworksEl) || frameworksEl.ValueKind != JsonValueKind.Array) continue;
                    foreach (var fw in frameworksEl.EnumerateArray())
                    {
                        ExtractNuGetVulnArray(fw, "topLevelPackages", DependencyClassification.Direct, projectFilePath, nowStr, findings);
                        ExtractNuGetVulnArray(fw, "transitivePackages", DependencyClassification.Transitive, projectFilePath, nowStr, findings);
                    }
                }
            }

            return (true, findings, null);
        }
        catch (Exception ex)
        {
            return (false, findings, ex.Message);
        }
    }

    private static void ExtractNuGetVulnArray(
        JsonElement fw,
        string propName,
        DependencyClassification classification,
        string manifest,
        string nowStr,
        List<VulnerabilityFinding> findings)
    {
        if (!fw.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        foreach (var pkg in arr.EnumerateArray())
        {
            if (!pkg.TryGetProperty("vulnerabilities", out var vulns) || vulns.ValueKind != JsonValueKind.Array) continue;
            var pkgId = pkg.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
            var resolved = pkg.TryGetProperty("resolvedVersion", out var rvEl) ? rvEl.GetString() : null;

            foreach (var v in vulns.EnumerateArray())
            {
                var sev = v.TryGetProperty("severity", out var sEl) ? sEl.GetString() : "moderate";
                var url = v.TryGetProperty("advisoryurl", out var uEl) ? uEl.GetString() : null;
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
                    SourceManifest: Path.GetFileName(manifest),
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
