using System.Text.Json;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;

namespace DevMaster.Application.Analysis;

/// <summary>
/// Unified workstation scan orchestration, metric classification, and persistence service.
/// Ensures Overview and System Doctor share identical scan, persistence, and metric rules.
/// </summary>
public sealed class WorkstationScanService : IWorkstationScanService
{
    private const string SystemScanKind = "system-scan";

    private readonly IToolScanner _scanner;
    private readonly IEnvironmentHealthService _healthService;
    private readonly IDevMasterStore _store;

    public WorkstationScanService(
        IToolScanner scanner,
        IEnvironmentHealthService healthService,
        IDevMasterStore store)
    {
        _scanner = scanner;
        _healthService = healthService;
        _store = store;
    }

    public async Task<WorkstationScanSnapshot> ScanAndPersistAsync(
        bool forceRefresh = false,
        bool offline = false,
        CancellationToken cancellationToken = default)
    {
        var bundle = await _scanner.ScanAllAsync(forceRefresh, offline, cancellationToken);
        var metrics = ComputeMetrics(bundle.Tools);

        if (!bundle.FromCache)
        {
            await _store.InsertScanHistoryAsync(new ScanHistoryEntry(
                Id: $"scan-sys-{Guid.NewGuid():N}"[..18],
                ScannedAt: bundle.ScannedAt,
                Kind: SystemScanKind,
                ProjectPath: null,
                ProjectName: Environment.MachineName,
                Ready: bundle.Health.OverallStatus == HealthState.Healthy,
                Summary: bundle.Health.Summary,
                PayloadJson: JsonSerializer.Serialize(bundle)),
                cancellationToken);
        }

        return new WorkstationScanSnapshot(bundle, metrics, IsRestoredFromHistory: false);
    }

    public async Task<WorkstationScanSnapshot?> GetLatestPersistedScanAsync(
        CancellationToken cancellationToken = default)
    {
        var history = await _store.ListScanHistoryAsync(limit: 1, kindFilter: SystemScanKind, cancellationToken);
        if (history.Count > 0 && !string.IsNullOrWhiteSpace(history[0].PayloadJson))
        {
            try
            {
                var bundle = JsonSerializer.Deserialize<SystemScanBundle>(history[0].PayloadJson!);
                if (bundle is not null)
                {
                    var restoredBundle = bundle with { FromCache = true };
                    return new WorkstationScanSnapshot(
                        restoredBundle,
                        ComputeMetrics(restoredBundle.Tools),
                        IsRestoredFromHistory: true);
                }
            }
            catch (JsonException)
            {
                // Fall back to latest tool detections if historical payload cannot be deserialized.
            }
        }

        var latestTools = await _store.GetLatestToolDetectionsAsync(cancellationToken);
        if (latestTools.Count == 0)
        {
            return null;
        }

        var pathFindings = _scanner.DiagnosePaths(latestTools);
        var health = await _healthService.EvaluateAsync(latestTools, pathFindings, cancellationToken);
        var syntheticBundle = new SystemScanBundle(
            ScannedAt: health.CheckedAt,
            Tools: latestTools,
            PathFindings: pathFindings,
            Health: health,
            Feeds: null,
            FromCache: true);

        return new WorkstationScanSnapshot(
            syntheticBundle,
            ComputeMetrics(latestTools),
            IsRestoredFromHistory: true);
    }

    public WorkstationScanMetrics ComputeMetrics(IReadOnlyList<DetectionResult> tools)
    {
        var healthy = 0;
        var missing = 0;
        var conflict = 0;
        var unhealthy = 0;
        var unknown = 0;

        foreach (var tool in tools)
        {
            switch (tool.Status)
            {
                case DetectionStatus.Installed:
                    healthy++;
                    break;
                case DetectionStatus.Missing:
                    missing++;
                    break;
                case DetectionStatus.Conflict:
                    conflict++;
                    break;
                case DetectionStatus.Unhealthy:
                    unhealthy++;
                    break;
                default:
                    unknown++;
                    break;
            }
        }

        return new WorkstationScanMetrics(
            TotalTools: tools.Count,
            DetectedCount: healthy + conflict + unhealthy,
            HealthyCount: healthy,
            MissingCount: missing,
            ConflictCount: conflict,
            UnhealthyCount: unhealthy,
            UnknownCount: unknown);
    }
}
