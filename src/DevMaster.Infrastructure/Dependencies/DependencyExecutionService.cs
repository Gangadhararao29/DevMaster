using System.Diagnostics;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Launch;

namespace DevMaster.Infrastructure.Dependencies;

/// <summary>
/// Builds and executes user-approved dependency remediation commands via ArgumentList
/// without shell string concatenation.
/// </summary>
public sealed class DependencyExecutionService : IDependencyExecutionService
{
    public DependencyExecutionPlan BuildPlan(
        DependencyAnalysisReport report,
        IReadOnlyList<string>? selectedRecommendationIds = null)
    {
        var selectedSet = selectedRecommendationIds is { Count: > 0 }
            ? new HashSet<string>(selectedRecommendationIds, StringComparer.OrdinalIgnoreCase)
            : null;

        var actions = new List<DependencyExecutionAction>();
        var idx = 0;

        foreach (var rec in report.Recommendations)
        {
            if (selectedSet is not null && !selectedSet.Contains(rec.Id)) continue;

            var workDir = string.IsNullOrWhiteSpace(rec.WorkingDirectory) ? report.ProjectPath : rec.WorkingDirectory;
            var (exe, args, canExec, reason) = BuildCommandTuple(rec);

            actions.Add(new DependencyExecutionAction
            {
                ActionId = $"depact-{++idx}",
                RecommendationId = rec.Id,
                PackageName = rec.PackageName,
                Ecosystem = rec.Ecosystem,
                PackageManager = rec.PackageManager,
                Category = rec.Category,
                CurrentVersion = rec.CurrentVersion,
                TargetVersion = rec.RecommendedVersion,
                SourceManifest = rec.SourceManifest,
                WorkingDirectory = workDir,
                Executable = exe,
                Args = args,
                DisplayCommand = string.IsNullOrWhiteSpace(exe) ? rec.Command : CommandSecurity.BuildDisplayCommand(exe!, args),
                CanAutoExecute = canExec,
                ReasonUnavailable = reason,
                BreakingChangeWarning = rec.BreakingChangeWarning,
                RequiresUserApproval = true
            });
        }

        var now = DateTimeOffset.UtcNow;
        return new DependencyExecutionPlan(
            PlanId: $"depplan-{Guid.NewGuid():N}"[..16],
            ProjectPath: report.ProjectPath,
            CreatedAt: now.ToString("O"),
            ExpiresAt: now.AddMinutes(15).ToString("O"),
            Actions: actions);
    }

    public async Task<DependencyExecutionAction> ExecuteActionAsync(
        DependencyExecutionAction action,
        bool approved,
        CancellationToken cancellationToken = default)
    {
        if (!approved)
        {
            action.Status = "cancelled";
            action.Logs.Add("Execution cancelled: explicit user approval required.");
            return action;
        }

        if (!action.CanAutoExecute || string.IsNullOrWhiteSpace(action.Executable))
        {
            action.Status = "unavailable";
            action.Logs.Add(action.ReasonUnavailable ?? "Automatic execution is not available for this action.");
            return action;
        }

        if (!CommandSecurity.TryValidateConfiguredCommand(action.Executable!, action.Args, out var cmdErr))
        {
            action.Status = "failed";
            action.Logs.Add($"Validation blocked command: {cmdErr}");
            return action;
        }

        action.Status = "running";
        var resolvedExe = ResolveExe(action.Executable!);
        var psi = new ProcessStartInfo
        {
            FileName = resolvedExe,
            WorkingDirectory = action.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in action.Args) psi.ArgumentList.Add(a);

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                action.Status = "failed";
                action.Logs.Add($"Failed to start '{resolvedExe}'.");
                return action;
            }

            var stdout = await proc.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            var stderr = await proc.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(stdout)) action.Logs.Add(stdout.Trim());
            if (!string.IsNullOrWhiteSpace(stderr)) action.Logs.Add(stderr.Trim());

            action.Status = proc.ExitCode == 0 ? "succeeded" : "failed";
            action.Logs.Add($"Process exited with code {proc.ExitCode}.");
        }
        catch (Exception ex)
        {
            action.Status = "failed";
            action.Logs.Add(ex.Message);
        }

        return action;
    }

    private static (string? Exe, IReadOnlyList<string> Args, bool CanExec, string? Reason) BuildCommandTuple(DependencyRecommendation rec)
    {
        if (string.IsNullOrWhiteSpace(rec.RecommendedVersion))
        {
            return (null, [], false, "No safe target version resolved automatically.");
        }

        return rec.PackageManager switch
        {
            PackageManagerKind.Npm => ("npm", ["install", $"{rec.PackageName}@{rec.RecommendedVersion}"], true, null),
            PackageManagerKind.Pnpm => ("pnpm", ["add", $"{rec.PackageName}@{rec.RecommendedVersion}"], true, null),
            PackageManagerKind.Yarn => ("yarn", ["add", $"{rec.PackageName}@{rec.RecommendedVersion}"], true, null),
            PackageManagerKind.NuGet when !string.IsNullOrWhiteSpace(rec.SourceManifest) && rec.SourceManifest.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                => ("dotnet", ["add", rec.SourceManifest, "package", rec.PackageName, "--version", rec.RecommendedVersion], true, null),
            _ => (null, [], false, "Manifest updates across central/multi-target files must be reviewed manually.")
        };
    }

    private static string ResolveExe(string executable)
    {
        if (executable is "npm" or "pnpm" or "yarn")
        {
            return LaunchToolDetector.FindOnPath($"{executable}.cmd") ?? executable;
        }
        return LaunchToolDetector.FindOnPath($"{executable}.exe") ?? executable;
    }
}
