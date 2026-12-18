using System.Text.Json;
using DevMaster.Application.Dependencies;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;

namespace DevMaster.Infrastructure.Dependencies;

/// <summary>
/// Orchestrates read-only dependency intelligence: manifest & lockfile parsing,
/// registry metadata resolution, vulnerability auditing, compatibility, and recommendations.
/// </summary>
public sealed class ProjectDependencyAnalyzer : IProjectDependencyAnalyzer
{
    private readonly ManifestDependencyParser _parser = new();
    private readonly IPackageMetadataService _metadataService;
    private readonly SecurityAuditService _securityAudit = new();
    private readonly IDevMasterStore _store;

    public ProjectDependencyAnalyzer(
        IPackageMetadataService metadataService,
        IDevMasterStore store)
    {
        _metadataService = metadataService;
        _store = store;
    }

    public async Task<DependencyAnalysisReport> AnalyzeAsync(
        string projectPath,
        bool offline = false,
        CancellationToken cancellationToken = default)
    {
        var context = await _parser.ParseAsync(projectPath, cancellationToken).ConfigureAwait(false);
        var warnings = new List<string>(context.Warnings);

        var uniquePackages = context.ManifestDependencies
            .Select(d => (d.Ecosystem, d.Name))
            .Concat(context.LockfileEntries.Where(l => l.Classification == DependencyClassification.Direct).Select(l => (l.Ecosystem, l.Name)))
            .DistinctBy(x => $"{x.Ecosystem}:{x.Name.ToLowerInvariant()}")
            .Take(80)
            .ToList();

        var metadataByKey = new Dictionary<string, PackageMetadata>(StringComparer.OrdinalIgnoreCase);
        using var throttle = new SemaphoreSlim(4, 4);

        var metaTasks = uniquePackages.Select(async pkg =>
        {
            await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var meta = await _metadataService.GetMetadataAsync(pkg.Ecosystem, pkg.Name, offline, cancellationToken).ConfigureAwait(false);
                lock (metadataByKey)
                {
                    metadataByKey[$"{pkg.Ecosystem}:{pkg.Name.ToLowerInvariant()}"] = meta;
                }
            }
            finally
            {
                throttle.Release();
            }
        });

        await Task.WhenAll(metaTasks).ConfigureAwait(false);

        var dependencies = DependencyInventoryAndRecommendationEngine.BuildInventory(context, metadataByKey);
        var audit = await _securityAudit.AuditAsync(context, dependencies, offline, cancellationToken).ConfigureAwait(false);
        warnings.AddRange(audit.Warnings);

        var recommendations = DependencyInventoryAndRecommendationEngine.GenerateRecommendations(
            context,
            dependencies,
            audit.Findings);

        var summary = new DependencyAnalysisSummary(
            Total: dependencies.Count,
            Direct: dependencies.Count(d => d.Classification == DependencyClassification.Direct),
            Transitive: dependencies.Count(d => d.Classification == DependencyClassification.Transitive),
            Outdated: dependencies.Count(d => d.Status == DependencyStatus.Outdated),
            UpToDate: dependencies.Count(d => d.Status == DependencyStatus.UpToDate),
            MajorUpdates: dependencies.Count(d => d.UpdateKind == UpdateKind.Major),
            MinorUpdates: dependencies.Count(d => d.UpdateKind == UpdateKind.Minor),
            PatchUpdates: dependencies.Count(d => d.UpdateKind == UpdateKind.Patch),
            Deprecated: dependencies.Count(d => d.Status == DependencyStatus.Deprecated),
            CompatibleUpdates: dependencies.Count(d => d.Compatibility == CompatibilityStatus.Compatible && d.Status == DependencyStatus.Outdated),
            UnknownCompatibility: dependencies.Count(d => d.Compatibility == CompatibilityStatus.Unknown),
            VulnerabilitiesTotal: audit.Findings.Count,
            CriticalOrHighVulnerabilities: audit.Findings.Count(f => f.Severity is VulnerabilitySeverity.Critical or VulnerabilitySeverity.High));

        var nowStr = DateTimeOffset.UtcNow.ToString("O");
        var report = new DependencyAnalysisReport(
            ProjectPath: context.ProjectPath,
            ProjectName: context.ProjectName,
            AnalyzedAt: nowStr,
            Offline: offline,
            PackageManagers: context.PackageManagers,
            DetectedManifests: context.DetectedManifests,
            DetectedLockfiles: context.DetectedLockfiles,
            MissingLockfiles: context.MissingLockfiles,
            Dependencies: dependencies,
            Vulnerabilities: audit.Findings,
            AuditStatus: audit.Status,
            AuditSummary: audit.Summary,
            AuditTimestamp: nowStr,
            AuditSources: audit.Sources,
            Recommendations: recommendations,
            Warnings: warnings.Distinct(StringComparer.Ordinal).ToList(),
            Summary: summary);

        await _store.InsertScanHistoryAsync(new ScanHistoryEntry(
            Id: $"scan-deps-{Guid.NewGuid():N}"[..18],
            ScannedAt: nowStr,
            Kind: "project-deps",
            ProjectPath: report.ProjectPath,
            ProjectName: report.ProjectName,
            Ready: summary.CriticalOrHighVulnerabilities == 0,
            Summary: $"{summary.Total} deps ({summary.Outdated} outdated, {summary.VulnerabilitiesTotal} advisories)",
            PayloadJson: JsonSerializer.Serialize(report)), cancellationToken).ConfigureAwait(false);

        return report;
    }
}
