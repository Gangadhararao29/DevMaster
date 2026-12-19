using System.Text.RegularExpressions;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;

namespace DevMaster.Application.Planning;

/// <summary>
/// Generates 15-minute expiring remediation plans mapping missing/mismatched/unhealthy
/// requirements and tools to WinGet, npm global, or diagnostic verification actions.
/// </summary>
public sealed partial class PlanGenerator : IPlanGenerator
{
    private readonly IToolCatalogue _catalogue;

    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.]+)?$")]
    private static partial Regex ValidExactVersionRegex();

    public PlanGenerator(IToolCatalogue catalogue)
    {
        _catalogue = catalogue;
    }

    public RemediationPlan CreatePlan(ProjectAnalysisReport report, string? planId = null)
    {
        var now = DateTimeOffset.UtcNow;
        var id = string.IsNullOrWhiteSpace(planId) ? $"plan-{Guid.NewGuid():N}"[..16] : planId;
        var actions = new List<PlanAction>();
        var seenTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var check in report.Checks)
        {
            if (check.Status == RequirementStatus.Satisfied) continue;
            if (!seenTools.Add(check.Requirement.ToolId)) continue;

            var def = _catalogue.FindById(check.Requirement.ToolId);
            if (def is null) continue;

            actions.Add(BuildActionFromCheck(def, check, actions.Count + 1));
        }

        return new RemediationPlan(
            PlanId: id,
            ProjectPath: report.ProjectPath,
            CreatedAt: now.ToString("O"),
            ExpiresAt: now.AddMinutes(15).ToString("O"),
            Actions: actions);
    }

    public RemediationPlan CreateToolInstallPlan(
        string toolId,
        string reason,
        string? targetVersion = null,
        string actionKind = "install")
    {
        var def = _catalogue.FindById(toolId)
            ?? throw new DomainNotFoundException($"Tool '{toolId}' was not found in the built-in catalogue.");

        var now = DateTimeOffset.UtcNow;
        var planId = $"plan-{Guid.NewGuid():N}"[..16];
        var safeVersion = !string.IsNullOrWhiteSpace(targetVersion) && ValidExactVersionRegex().IsMatch(targetVersion.Trim())
            ? targetVersion.Trim()
            : null;

        var action = BuildAction(def, actionKind, safeVersion, reason, 1);
        return new RemediationPlan(
            PlanId: planId,
            ProjectPath: string.Empty,
            CreatedAt: now.ToString("O"),
            ExpiresAt: now.AddMinutes(15).ToString("O"),
            Actions: [action]);
    }

    private static PlanAction BuildActionFromCheck(ToolDefinition def, RequirementCheckRow check, int index)
    {
        var actionKind = check.ToolStatus switch
        {
            DetectionStatus.Missing => "install",
            DetectionStatus.Unhealthy or DetectionStatus.Unknown => "investigate",
            _ => "update"
        };

        var reason = $"{check.Summary} ({check.Requirement.SourceFile}: {check.Requirement.RequiredExpression})";
        return BuildAction(def, actionKind, null, reason, index);
    }

    private static PlanAction BuildAction(ToolDefinition def, string actionKind, string? exactVersion, string reason, int index)
    {
        var wingetId = string.IsNullOrWhiteSpace(def.WinGetPackageId) ? def.Id : def.WinGetPackageId;
        var targetDesc = exactVersion is null ? $"{def.DisplayName} (latest)" : $"{def.DisplayName} {exactVersion}";

        if (actionKind == "investigate" || def.InstallStrategy == InstallStrategy.Manual)
        {
            return new PlanAction
            {
                ActionId = $"act-{index}-{def.Id}",
                ToolId = def.Id,
                DisplayName = def.DisplayName,
                ActionKind = "investigate",
                WinGetPackageId = wingetId,
                TargetVersion = exactVersion ?? "manual",
                InstallSource = "Manual",
                RequiresAdmin = false,
                ExpectedChanges = [$"Inspect {def.DisplayName} installation paths and PATH entries"],
                VerificationProcedure = $"Run tool scan for '{def.Id}' and verify healthy executable resolution",
                TargetDescription = targetDesc,
                Reason = reason,
                Command = new PlanCommand("diagnostic", def.Executables.FirstOrDefault() ?? def.Id, ["--version"]),
                Status = PlanActionStatus.InvestigationRequired
            };
        }

        if (def.InstallStrategy == InstallStrategy.NpmGlobal)
        {
            var packageName = string.IsNullOrWhiteSpace(def.NpmPackageName) ? def.Id : def.NpmPackageName;
            var pkgSpec = exactVersion is null ? $"{packageName}@latest" : $"{packageName}@{exactVersion}";
            return new PlanAction
            {
                ActionId = $"act-{index}-{def.Id}",
                ToolId = def.Id,
                DisplayName = def.DisplayName,
                ActionKind = actionKind,
                WinGetPackageId = packageName,
                TargetVersion = exactVersion ?? "latest",
                InstallSource = "npm",
                RequiresAdmin = false,
                ExpectedChanges = [$"Install/update global npm package '{pkgSpec}'"],
                VerificationProcedure = $"Re-scan '{def.Id}' version after npm global install",
                TargetDescription = targetDesc,
                Reason = reason,
                Command = new PlanCommand("npm", "npm", ["install", "-g", pkgSpec])
            };
        }

        var args = new List<string> { actionKind == "update" ? "upgrade" : "install", "--id", wingetId, "--exact", "--silent", "--accept-source-agreements", "--accept-package-agreements" };
        if (exactVersion is not null)
        {
            args.Add("--version");
            args.Add(exactVersion);
        }

        return new PlanAction
        {
            ActionId = $"act-{index}-{def.Id}",
            ToolId = def.Id,
            DisplayName = def.DisplayName,
            ActionKind = actionKind,
            WinGetPackageId = wingetId,
            TargetVersion = exactVersion ?? "latest",
            InstallSource = "winget",
            RequiresAdmin = false,
            ExpectedChanges = [$"Install/upgrade {def.DisplayName} ({wingetId}) via WinGet", "Refresh user/machine PATH environment variables"],
            VerificationProcedure = $"Wait and re-scan '{def.Id}' executable and version after installation",
            TargetDescription = targetDesc,
            Reason = reason,
            Command = new PlanCommand("winget", "winget", args)
        };
    }
}
