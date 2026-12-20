using System.Text;
using System.Text.Json;
using DevMaster.Core.Common;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;

namespace DevMaster.Application.Export;

/// <summary>
/// Exports machine diagnostics, project health, dependency audits, WinGet DSC YAML,
/// and reusable Team Environment Manifests.
/// </summary>
public sealed class ManifestExporter : IManifestExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public string Export(
        ExportFormat format,
        IReadOnlyList<DetectionResult> detections,
        EnvironmentHealthReport? health = null,
        ProjectAnalysisReport? project = null,
        DependencyAnalysisReport? dependencies = null,
        DevelopmentProfile? profile = null)
    {
        return format switch
        {
            ExportFormat.Json => ExportJson(detections, health, project, dependencies),
            ExportFormat.Markdown => ExportMarkdown(detections, health, project, dependencies),
            ExportFormat.WingetDsc => ExportWingetDsc(detections, project, profile),
            ExportFormat.TeamManifest => ExportTeamManifest(detections, project, profile),
            _ => ExportJson(detections, health, project, dependencies)
        };
    }

    private static string ExportJson(
        IReadOnlyList<DetectionResult> detections,
        EnvironmentHealthReport? health,
        ProjectAnalysisReport? project,
        DependencyAnalysisReport? dependencies)
    {
        var payload = new
        {
            schema = "devmaster-diagnostic-report/v1",
            generatedAt = DateTimeOffset.UtcNow.ToString("O"),
            appVersion = DevMasterInfo.Version,
            health,
            tools = detections,
            project,
            dependencies
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static string ExportMarkdown(
        IReadOnlyList<DetectionResult> detections,
        EnvironmentHealthReport? health,
        ProjectAnalysisReport? project,
        DependencyAnalysisReport? dependencies)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# DevMaster Environment Diagnostic Report");
        sb.AppendLine();
        sb.AppendLine($"Generated: `{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC`  •  DevMaster `{DevMasterInfo.Version}`");
        sb.AppendLine();

        if (health is not null)
        {
            sb.AppendLine($"## Environment Health: **{health.OverallStatus}**");
            sb.AppendLine(EscapeMarkdown(health.Summary));
            sb.AppendLine();
            foreach (var c in health.Checks)
            {
                sb.AppendLine($"- **{EscapeMarkdown(c.Title)}** (`{c.Status}`): {EscapeMarkdown(c.Summary)}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## Installed Toolchain");
        sb.AppendLine("| Tool | Status | Active Version | Source | Path |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var d in detections)
        {
            sb.AppendLine($"| {EscapeTable(d.DisplayName)} | {d.Status} | {EscapeTable(d.ActiveVersion ?? "-")} | {EscapeTable(d.InstallSource ?? d.DetectionMethod)} | `{EscapeTable(d.ActivePath ?? "-")}` |");
        }
        sb.AppendLine();

        if (project is not null)
        {
            sb.AppendLine($"## Project Check: {project.ProjectName} ({(project.Ready ? "Ready" : "Action Needed")})");
            sb.AppendLine($"Technologies: {string.Join(", ", project.Technologies)}");
            sb.AppendLine();
            foreach (var chk in project.Checks)
            {
                sb.AppendLine($"- **{EscapeMarkdown(chk.Requirement.DisplayName)}** (`{chk.Status}` — requires `{EscapeMarkdown(chk.Requirement.RequiredExpression)}`): {EscapeMarkdown(chk.Summary)}");
            }
            sb.AppendLine();
        }

        if (dependencies is not null)
        {
            sb.AppendLine($"## Dependency Intelligence ({dependencies.ProjectName})");
            sb.AppendLine($"Total: {dependencies.Summary.Total} (Direct: {dependencies.Summary.Direct}, Transitive: {dependencies.Summary.Transitive}, Outdated: {dependencies.Summary.Outdated}, Vulnerabilities: {dependencies.Summary.VulnerabilitiesTotal})");
            sb.AppendLine($"Audit Status: `{dependencies.AuditStatus}` — {dependencies.AuditSummary}");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string ExportWingetDsc(
        IReadOnlyList<DetectionResult> detections,
        ProjectAnalysisReport? project,
        DevelopmentProfile? profile)
    {
        var catalogue = new Core.Validation.ToolCatalogue();
        var sb = new StringBuilder();
        sb.AppendLine("# yaml-language-server: $schema=https://aka.ms/configuration-dsc-schema/0.2");
        sb.AppendLine("properties:");
        sb.AppendLine("  assertions:");
        sb.AppendLine("    - resource: Microsoft.Windows.Developer/OsVersion");
        sb.AppendLine("      directives:");
        sb.AppendLine("        description: Verify Windows 10/11 target");
        sb.AppendLine("      settings:");
        sb.AppendLine("        MinVersion: '10.0.19041'");
        sb.AppendLine("  resources:");

        var toolIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (profile is not null)
        {
            foreach (var r in profile.Rules) toolIds.Add(r.ToolId);
        }
        else if (project is not null)
        {
            foreach (var req in project.Requirements) toolIds.Add(req.ToolId);
        }
        else
        {
            foreach (var d in detections.Where(d => d.Status == DetectionStatus.Installed)) toolIds.Add(d.ToolId);
        }

        foreach (var id in toolIds)
        {
            var def = catalogue.FindById(id);
            if (def is null || string.IsNullOrWhiteSpace(def.WinGetPackageId)) continue;

            sb.AppendLine("    - resource: Microsoft.WinGet.DSC/WinGetPackage");
            sb.AppendLine("      directives:");
            sb.AppendLine($"        description: \"Install {EscapeYaml(def.DisplayName)}\"");
            sb.AppendLine("      settings:");
            sb.AppendLine($"        id: \"{EscapeYaml(def.WinGetPackageId)}\"");
            sb.AppendLine("        source: winget");
        }

        sb.AppendLine("  configurationVersion: 0.2.0");
        return sb.ToString();
    }

    private static string ExportTeamManifest(
        IReadOnlyList<DetectionResult> detections,
        ProjectAnalysisReport? project,
        DevelopmentProfile? profile)
    {
        var manifest = new
        {
            schema = "devmaster-team-manifest/v1",
            generatedAt = DateTimeOffset.UtcNow.ToString("O"),
            projectName = project?.ProjectName ?? profile?.Name ?? "Workstation Baseline",
            technologies = project?.Technologies ?? [],
            requirements = profile is not null
                ? profile.Rules.Select(r => new
                {
                    toolId = r.ToolId,
                    required = r.Required,
                    range = r.CompatibleRange,
                    recommended = r.RecommendedVersion
                }).Cast<object>().ToList()
                : project is not null
                    ? project.Requirements.Select(r => new
                    {
                        toolId = r.ToolId,
                        required = true,
                        range = r.RequiredExpression,
                        recommended = (string?)null
                    }).Cast<object>().ToList()
                : detections
                    .Where(d => d.Status == DetectionStatus.Installed && !string.IsNullOrWhiteSpace(d.ActiveVersion))
                    .Select(d => new
                    {
                        toolId = d.ToolId,
                        required = true,
                        range = $">={d.ActiveVersion}",
                        recommended = d.ActiveVersion
                    }).Cast<object>().ToList()
        };

        return JsonSerializer.Serialize(manifest, JsonOptions);
    }

    private static string EscapeMarkdown(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "-";
        return value.Replace("\r", " ").Replace("\n", " ").Trim();
    }

    private static string EscapeTable(string? value)
    {
        return EscapeMarkdown(value).Replace("|", "\\|");
    }

    private static string EscapeYaml(string? value)
    {
        return (value ?? string.Empty)
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\r", " ")
            .Replace("\n", " ");
    }
}
