using System.Text.Json;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;

namespace DevMaster.Application.History;

public sealed class ScanComparisonService : IScanComparisonService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public ScanComparisonReport Compare(ScanHistoryEntry baseline, ScanHistoryEntry target)
    {
        var baselineTools = ExtractDetections(baseline.PayloadJson);
        var targetTools = ExtractDetections(target.PayloadJson);

        var baseMap = baselineTools.ToDictionary(d => d.ToolId, StringComparer.OrdinalIgnoreCase);
        var targetMap = targetTools.ToDictionary(d => d.ToolId, StringComparer.OrdinalIgnoreCase);

        var allIds = baseMap.Keys.Union(targetMap.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase);

        var changes = new List<ScanDiffItem>();
        var added = 0;
        var removed = 0;
        var changed = 0;

        foreach (var id in allIds)
        {
            baseMap.TryGetValue(id, out var b);
            targetMap.TryGetValue(id, out var t);

            if (b is null && t is not null)
            {
                added++;
                changes.Add(new ScanDiffItem(id, t.DisplayName, "Added", null, t.ActiveVersion, DetectionStatus.Missing, t.Status, $"Added ({t.Status} {t.ActiveVersion ?? ""})"));
                continue;
            }

            if (b is not null && t is null)
            {
                removed++;
                changes.Add(new ScanDiffItem(id, b.DisplayName, "Removed", b.ActiveVersion, null, b.Status, DetectionStatus.Missing, $"Removed (was {b.Status} {b.ActiveVersion ?? ""})"));
                continue;
            }

            if (b is not null && t is not null &&
                (b.Status != t.Status || !string.Equals(b.ActiveVersion, t.ActiveVersion, StringComparison.OrdinalIgnoreCase)))
            {
                changed++;
                changes.Add(new ScanDiffItem(id, t.DisplayName, "Changed", b.ActiveVersion, t.ActiveVersion, b.Status, t.Status,
                    $"{b.Status} ({b.ActiveVersion ?? "-"}) -> {t.Status} ({t.ActiveVersion ?? "-"})"));
            }
        }

        return new ScanComparisonReport(
            BaselineScanId: baseline.Id,
            TargetScanId: target.Id,
            BaselineScannedAt: baseline.ScannedAt,
            TargetScannedAt: target.ScannedAt,
            Changes: changes,
            AddedCount: added,
            RemovedCount: removed,
            ChangedCount: changed);
    }

    private static IReadOnlyList<DetectionResult> ExtractDetections(string payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson)) return [];

        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                return JsonSerializer.Deserialize<List<DetectionResult>>(payloadJson, JsonOptions) ?? [];
            }

            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (doc.RootElement.TryGetProperty("tools", out var toolsEl))
                {
                    return JsonSerializer.Deserialize<List<DetectionResult>>(toolsEl.GetRawText(), JsonOptions) ?? [];
                }
                if (doc.RootElement.TryGetProperty("Tools", out var toolsUpper))
                {
                    return JsonSerializer.Deserialize<List<DetectionResult>>(toolsUpper.GetRawText(), JsonOptions) ?? [];
                }
            }
        }
        catch
        {
            // Ignore malformed JSON payloads
        }

        return [];
    }
}
