using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Application.Dependencies;

/// <summary>
/// Combines parsed manifests, lockfile resolutions, and package metadata into normalized dependency
/// inventory entries, compatibility judgments, and prioritized recommendations.
/// </summary>
public static class DependencyInventoryAndRecommendationEngine
{
    public static List<NormalizedDependency> BuildInventory(
        ProjectDependencyContext context,
        IReadOnlyDictionary<string, PackageMetadata> metadataByKey)
    {
        var results = new List<NormalizedDependency>();
        var lockLookup = context.LockfileEntries
            .GroupBy(l => $"{l.Ecosystem}:{l.Name.ToLowerInvariant()}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var matchedLockKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Direct dependencies from manifests
        foreach (var dep in context.ManifestDependencies)
        {
            var key = $"{dep.Ecosystem}:{dep.Name.ToLowerInvariant()}";
            matchedLockKeys.Add(key);

            lockLookup.TryGetValue(key, out var locks);
            var resolvedEntry = locks?.FirstOrDefault();
            var resolvedVer = resolvedEntry?.ResolvedVersion ?? ExtractDeclaredBaseline(dep.DeclaredVersion);

            var hasEcosystemLockfile = context.LockfileEntries.Any(l => l.Ecosystem == dep.Ecosystem);
            var lockfileInconsistent = false;
            if (hasEcosystemLockfile)
            {
                if (resolvedEntry is null)
                {
                    lockfileInconsistent = true;
                }
                else if (dep.Ecosystem == Ecosystem.NodeJs &&
                         !string.IsNullOrWhiteSpace(dep.DeclaredVersion) &&
                         !SemverMatcher.SatisfiesRange(resolvedEntry.ResolvedVersion, dep.DeclaredVersion))
                {
                    lockfileInconsistent = true;
                }
            }

            metadataByKey.TryGetValue(key, out var meta);
            var (compat, latestCompat, reason) = EvaluateCompatibility(dep.Ecosystem, dep.DeclaredVersion, resolvedVer, meta, context, dep.TargetFrameworks);
            if (lockfileInconsistent)
            {
                reason = resolvedEntry is null
                    ? $"Lockfile is missing '{dep.Name}' declared in '{dep.SourceManifest}'. {reason}"
                    : $"Lockfile resolved '{resolvedEntry.ResolvedVersion}' does not satisfy declared range '{dep.DeclaredVersion}'. {reason}";
            }

            var updateKind = resolvedVer is not null && meta?.LatestStableVersion is not null
                ? SemverMatcher.ClassifyUpdate(resolvedVer, meta.LatestStableVersion)
                : UpdateKind.Unknown;

            var status = !string.IsNullOrWhiteSpace(meta?.DeprecatedMessage)
                ? DependencyStatus.Deprecated
                : resolvedEntry is null && !hasEcosystemLockfile
                    ? DependencyStatus.MissingLockfile
                    : updateKind switch
                    {
                        UpdateKind.UpToDate => DependencyStatus.UpToDate,
                        UpdateKind.Patch or UpdateKind.Minor or UpdateKind.Major => DependencyStatus.Outdated,
                        _ => DependencyStatus.Unknown
                    };

            results.Add(new NormalizedDependency(
                Id: $"dep-{dep.Ecosystem.ToString().ToLowerInvariant()}-{dep.Name}-{results.Count}",
                Name: dep.Name,
                Ecosystem: dep.Ecosystem,
                PackageManager: dep.PackageManager,
                DeclaredVersion: dep.DeclaredVersion,
                ResolvedVersion: resolvedVer,
                LatestStableVersion: meta?.LatestStableVersion,
                LatestPrereleaseVersion: meta?.LatestPrereleaseVersion,
                LatestCompatibleVersion: latestCompat,
                Classification: DependencyClassification.Direct,
                Scope: dep.Scope,
                SourceManifest: dep.SourceManifest,
                LockfilePath: resolvedEntry?.LockfilePath,
                CentrallyManaged: dep.CentrallyManaged,
                UpdateKind: updateKind,
                Compatibility: compat,
                CompatibilityReason: reason,
                DeprecatedMessage: meta?.DeprecatedMessage,
                Status: status,
                MetadataSource: meta?.Source ?? MetadataSource.Unavailable,
                IsStale: (meta?.IsStale ?? false) || lockfileInconsistent,
                ParentPackages: []));
        }

        // 2. Remaining transitive lockfile entries
        foreach (var kv in lockLookup)
        {
            if (matchedLockKeys.Contains(kv.Key)) continue;
            var first = kv.Value[0];
            metadataByKey.TryGetValue(kv.Key, out var meta);
            var updateKind = SemverMatcher.ClassifyUpdate(first.ResolvedVersion, meta?.LatestStableVersion);
            var status = !string.IsNullOrWhiteSpace(meta?.DeprecatedMessage)
                ? DependencyStatus.Deprecated
                : updateKind switch
                {
                    UpdateKind.UpToDate => DependencyStatus.UpToDate,
                    UpdateKind.Patch or UpdateKind.Minor or UpdateKind.Major => DependencyStatus.Outdated,
                    _ => DependencyStatus.Unknown
                };

            results.Add(new NormalizedDependency(
                Id: $"dep-tr-{first.Ecosystem.ToString().ToLowerInvariant()}-{first.Name}-{results.Count}",
                Name: first.Name,
                Ecosystem: first.Ecosystem,
                PackageManager: first.PackageManager ?? (first.Ecosystem == Ecosystem.DotNet ? PackageManagerKind.NuGet : PackageManagerKind.Npm),
                DeclaredVersion: null,
                ResolvedVersion: first.ResolvedVersion,
                LatestStableVersion: meta?.LatestStableVersion,
                LatestPrereleaseVersion: meta?.LatestPrereleaseVersion,
                LatestCompatibleVersion: meta?.LatestStableVersion,
                Classification: DependencyClassification.Transitive,
                Scope: first.Scope,
                SourceManifest: first.LockfilePath,
                LockfilePath: first.LockfilePath,
                CentrallyManaged: false,
                UpdateKind: updateKind,
                Compatibility: CompatibilityStatus.Unknown,
                CompatibilityReason: "Transitive dependency resolved via lockfile.",
                DeprecatedMessage: meta?.DeprecatedMessage,
                Status: status,
                MetadataSource: meta?.Source ?? MetadataSource.Unavailable,
                IsStale: meta?.IsStale ?? false,
                ParentPackages: first.ParentPackages ?? []));
        }

        return results;
    }

    public static List<DependencyRecommendation> GenerateRecommendations(
        ProjectDependencyContext context,
        IReadOnlyList<NormalizedDependency> dependencies,
        IReadOnlyList<VulnerabilityFinding> vulnerabilities)
    {
        var list = new List<DependencyRecommendation>();

        foreach (var vuln in vulnerabilities)
        {
            var dep = dependencies.FirstOrDefault(d => d.Name.Equals(vuln.PackageName, StringComparison.OrdinalIgnoreCase));
            var cmd = BuildUpdateCommand(vuln.PackageManager ?? dep?.PackageManager ?? PackageManagerKind.Npm, vuln.PackageName, vuln.PatchedVersion);
            list.Add(new DependencyRecommendation(
                Id: $"rec-sec-{vuln.Id}",
                PackageName: vuln.PackageName,
                Ecosystem: vuln.Ecosystem,
                Category: "security",
                Severity: vuln.Severity.ToString().ToLowerInvariant(),
                CurrentVersion: vuln.AffectedVersion ?? dep?.ResolvedVersion,
                RecommendedVersion: vuln.PatchedVersion ?? dep?.LatestCompatibleVersion,
                Explanation: $"Advisory {string.Join(", ", vuln.AdvisoryIds)}: {vuln.Title}",
                Command: cmd,
                PackageManager: vuln.PackageManager ?? dep?.PackageManager ?? PackageManagerKind.Npm,
                ExpectedImpact: $"Addresses {vuln.Severity} security vulnerability.",
                BreakingChangeWarning: null,
                Source: vuln.Source,
                RequiresUserApproval: true,
                DependencyId: dep?.Id,
                SourceManifest: dep?.SourceManifest ?? vuln.SourceManifest,
                WorkingDirectory: context.ProjectPath));
        }

        foreach (var dep in dependencies.Where(d => d.Classification == DependencyClassification.Direct && d.Status == DependencyStatus.Outdated))
        {
            var currentVer = dep.ResolvedVersion ?? dep.DeclaredVersion;
            var targetVer = dep.Compatibility == CompatibilityStatus.Compatible
                ? dep.LatestCompatibleVersion
                : dep.LatestCompatibleVersion ?? dep.LatestStableVersion;

            if (string.IsNullOrWhiteSpace(targetVer) ||
                (!string.IsNullOrWhiteSpace(currentVer) &&
                 string.Equals(targetVer.Trim(), currentVer.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var isMajor = dep.UpdateKind == UpdateKind.Major;
            var cmd = BuildUpdateCommand(dep.PackageManager, dep.Name, targetVer);

            list.Add(new DependencyRecommendation(
                Id: $"rec-upd-{dep.Id}",
                PackageName: dep.Name,
                Ecosystem: dep.Ecosystem,
                Category: !string.IsNullOrWhiteSpace(dep.DeprecatedMessage) ? "deprecated" : "outdated",
                Severity: isMajor ? "high" : dep.UpdateKind == UpdateKind.Minor ? "medium" : "low",
                CurrentVersion: dep.ResolvedVersion ?? dep.DeclaredVersion,
                RecommendedVersion: targetVer,
                Explanation: dep.CompatibilityReason,
                Command: cmd,
                PackageManager: dep.PackageManager,
                ExpectedImpact: $"Updates {dep.Name} from {dep.ResolvedVersion ?? dep.DeclaredVersion} toward {targetVer ?? "latest"}.",
                BreakingChangeWarning: isMajor ? "Major version bump — review changelog before applying." : null,
                Source: "DevMaster RecommendationEngine",
                RequiresUserApproval: true,
                DependencyId: dep.Id,
                SourceManifest: dep.SourceManifest,
                WorkingDirectory: context.ProjectPath));
        }

        return list;
    }

    private static (CompatibilityStatus Status, string? LatestCompatible, string Reason) EvaluateCompatibility(
        Ecosystem ecosystem,
        string? declaredRange,
        string? currentBaseline,
        PackageMetadata? meta,
        ProjectDependencyContext context,
        IReadOnlyList<string>? itemTfms)
    {
        if (meta is null || meta.Source == MetadataSource.Unavailable || string.IsNullOrWhiteSpace(meta.LatestStableVersion))
        {
            return (CompatibilityStatus.Unknown, null, "Package registry metadata unavailable (offline or uncached).");
        }

        var latestStable = meta.LatestStableVersion!;

        if (ecosystem == Ecosystem.NodeJs)
        {
            var range = string.IsNullOrWhiteSpace(declaredRange) ? "*" : declaredRange!;
            var matchesDeclared = SemverMatcher.SatisfiesRange(latestStable, range);
            var engineConstraint = context.NodeEngineConstraint;
            if (!string.IsNullOrWhiteSpace(engineConstraint) &&
                meta.VersionDetails is not null &&
                meta.VersionDetails.TryGetValue(latestStable, out var detail) &&
                !string.IsNullOrWhiteSpace(detail.EnginesNode))
            {
                // Keep engine check advisory if constraint formats differ cleanly
            }

            if (matchesDeclared)
            {
                return (CompatibilityStatus.Compatible, latestStable, $"Latest stable {latestStable} satisfies declared range '{range}'.");
            }

            var highestCompat = meta.Versions
                .Where(v => SemverMatcher.SatisfiesRange(v, range))
                .OrderByDescending(v => SemverMatcher.ParseSemver(v))
                .FirstOrDefault();

            return highestCompat is not null
                ? (CompatibilityStatus.Incompatible, highestCompat, $"Latest {latestStable} exceeds declared range '{range}'; highest compatible is {highestCompat}.")
                : (CompatibilityStatus.Unknown, null, $"No version matched range '{range}'.");
        }

        // .NET / NuGet rules
        var tfms = itemTfms is { Count: > 0 } ? itemTfms : context.DotnetTargetFrameworks;
        IReadOnlyList<string> pkgTfms = meta.VersionDetails is not null && meta.VersionDetails.TryGetValue(latestStable, out var vd) && vd.TargetFrameworks is not null
            ? vd.TargetFrameworks
            : [];

        var trimmedDeclared = declaredRange?.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedDeclared) &&
            (trimmedDeclared.StartsWith('[') || trimmedDeclared.StartsWith('(') || trimmedDeclared.Contains('*')))
        {
            if (SemverMatcher.SatisfiesNuGetRange(latestStable, trimmedDeclared))
            {
                var (tfmStatus, tfmReason) = SemverMatcher.EvaluateNuGetTfmCompatibility(tfms, pkgTfms);
                return tfmStatus == CompatibilityStatus.Incompatible
                    ? (CompatibilityStatus.Incompatible, null, tfmReason)
                    : tfmStatus == CompatibilityStatus.Compatible
                        ? (CompatibilityStatus.Compatible, latestStable, $"Latest {latestStable} matches '{trimmedDeclared}' and {tfmReason}")
                        : (CompatibilityStatus.Unknown, null, $"Latest {latestStable} matches '{trimmedDeclared}', {tfmReason}");
            }

            var bestInRange = meta.Versions
                .Where(v => SemverMatcher.SatisfiesNuGetRange(v, trimmedDeclared))
                .OrderByDescending(v => SemverMatcher.ParseSemver(v))
                .FirstOrDefault();

            return (CompatibilityStatus.Incompatible, bestInRange, $"Latest {latestStable} falls outside NuGet range '{trimmedDeclared}'.");
        }

        var bump = SemverMatcher.ClassifyUpdate(currentBaseline, latestStable);
        if (bump is UpdateKind.UpToDate or UpdateKind.Patch or UpdateKind.Minor)
        {
            var (tfmStatus, tfmReason) = SemverMatcher.EvaluateNuGetTfmCompatibility(tfms, pkgTfms);
            return tfmStatus == CompatibilityStatus.Incompatible
                ? (CompatibilityStatus.Incompatible, null, tfmReason)
                : (CompatibilityStatus.Compatible, latestStable, $"{bump} update {latestStable} stays within major version. {tfmReason}");
        }

        var curParsed = SemverMatcher.ParseSemver(currentBaseline);
        var sameMajor = curParsed is not null
            ? meta.Versions
                .Select(v => (Raw: v, Parsed: SemverMatcher.ParseSemver(v)))
                .Where(x => x.Parsed is not null && x.Parsed.Major == curParsed.Major)
                .OrderByDescending(x => x.Parsed)
                .Select(x => x.Raw)
                .FirstOrDefault()
            : null;

        return (CompatibilityStatus.Unknown, sameMajor, $"Latest {latestStable} is a major upgrade requiring explicit compatibility review.");
    }

    private static string BuildUpdateCommand(PackageManagerKind pm, string packageName, string? version) =>
        pm switch
        {
            PackageManagerKind.Pnpm => version is not null ? $"pnpm update {packageName}@{version}" : $"pnpm update {packageName}",
            PackageManagerKind.Yarn => version is not null ? $"yarn upgrade {packageName}@{version}" : $"yarn upgrade {packageName}",
            PackageManagerKind.NuGet => version is not null ? $"dotnet add package {packageName} --version {version}" : $"dotnet add package {packageName}",
            _ => version is not null ? $"npm install {packageName}@{version}" : $"npm update {packageName}"
        };

    private static string? ExtractDeclaredBaseline(string? raw) =>
        SemverMatcher.ExtractFirstVersion(raw);
}
