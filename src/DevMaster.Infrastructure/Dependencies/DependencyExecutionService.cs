using System.Text.Json;
using DevMaster.Application.Dependencies;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Launch;
using DevMaster.Infrastructure.Runs;

namespace DevMaster.Infrastructure.Dependencies;

/// <summary>
/// Builds and executes user-approved dependency remediation commands via ArgumentList
/// without shell string concatenation, enforcing plan expiry, verifying installed versions,
/// and recording execution history.
/// </summary>
public sealed class DependencyExecutionService : IDependencyExecutionService
{
    private readonly IDevMasterStore? _store;
    private readonly ManifestDependencyParser _parser = new();

    public DependencyExecutionService(IDevMasterStore? store = null)
    {
        _store = store;
    }

    public DependencyExecutionPlan BuildPlan(
        DependencyAnalysisReport report,
        IReadOnlyList<string>? selectedRecommendationIds = null)
    {
        var selectedSet = selectedRecommendationIds is { Count: > 0 }
            ? new HashSet<string>(selectedRecommendationIds, StringComparer.OrdinalIgnoreCase)
            : null;

        var now = DateTimeOffset.UtcNow;
        var planId = $"depplan-{Guid.NewGuid():N}"[..16];
        var expiresAt = now.AddMinutes(15).ToString("O");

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
                PlanId = planId,
                PlanExpiresAt = expiresAt,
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

        return new DependencyExecutionPlan(
            PlanId: planId,
            ProjectPath: report.ProjectPath,
            CreatedAt: now.ToString("O"),
            ExpiresAt: expiresAt,
            Actions: actions);
    }

    public Task<DependencyExecutionAction> ExecuteActionAsync(
        DependencyExecutionPlan plan,
        DependencyExecutionAction action,
        bool approved,
        CancellationToken cancellationToken = default)
    {
        return ExecuteCoreAsync(action, plan.PlanId, plan.ExpiresAt, approved, cancellationToken);
    }

    public Task<DependencyExecutionAction> ExecuteActionAsync(
        DependencyExecutionAction action,
        bool approved,
        CancellationToken cancellationToken = default)
    {
        return ExecuteCoreAsync(action, action.PlanId, action.PlanExpiresAt, approved, cancellationToken);
    }

    private async Task<DependencyExecutionAction> ExecuteCoreAsync(
        DependencyExecutionAction action,
        string? planId,
        string? expiresAt,
        bool approved,
        CancellationToken cancellationToken)
    {
        if (IsExpired(expiresAt))
        {
            action.Status = "expired";
            action.Logs.Add("Execution blocked: remediation plan has expired. Re-analyze the project to generate a fresh plan.");
            await PersistHistoryAsync(action, planId).ConfigureAwait(false);
            return action;
        }

        if (!approved)
        {
            action.Status = "cancelled";
            action.Logs.Add("Execution cancelled: explicit user approval required.");
            await PersistHistoryAsync(action, planId).ConfigureAwait(false);
            return action;
        }

        if (!action.CanAutoExecute || string.IsNullOrWhiteSpace(action.Executable))
        {
            action.Status = "unavailable";
            action.Logs.Add(action.ReasonUnavailable ?? "Automatic execution is not available for this action.");
            await PersistHistoryAsync(action, planId).ConfigureAwait(false);
            return action;
        }

        if (!CommandSecurity.TryValidateConfiguredCommand(action.Executable!, action.Args, out var cmdErr))
        {
            action.Status = "failed";
            action.Logs.Add($"Validation blocked command: {cmdErr}");
            await PersistHistoryAsync(action, planId).ConfigureAwait(false);
            return action;
        }

        action.Status = "running";
        var resolvedExe = ResolveExe(action.Executable!);

        try
        {
            var result = await ProcessRunner.RunAsync(
                resolvedExe,
                action.Args,
                workingDirectory: action.WorkingDirectory,
                timeout: TimeSpan.FromMinutes(5),
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(result.Stdout)) action.Logs.Add(result.Stdout.Trim());
            if (!string.IsNullOrWhiteSpace(result.Stderr)) action.Logs.Add(result.Stderr.Trim());

            if (result.Cancelled)
            {
                action.Status = "cancelled";
                action.Logs.Add("Execution cancelled and process tree terminated.");
                await PersistHistoryAsync(action, planId).ConfigureAwait(false);
                return action;
            }

            if (result.TimedOut)
            {
                action.Status = "failed";
                action.Logs.Add("Execution timed out after 5 minutes and process tree was terminated.");
                await PersistHistoryAsync(action, planId).ConfigureAwait(false);
                return action;
            }

            action.Logs.Add($"Process exited with code {result.ExitCode}.");

            if (result.ExitCode != 0)
            {
                action.Status = "failed";
                await PersistHistoryAsync(action, planId).ConfigureAwait(false);
                return action;
            }

            var (verified, verifyMsg) = await VerifyInstalledVersionAsync(action, cancellationToken).ConfigureAwait(false);
            action.Logs.Add(verifyMsg);
            action.Status = verified ? "succeeded" : "failed";
        }
        catch (Exception ex)
        {
            action.Status = "failed";
            action.Logs.Add(ex.Message);
        }

        await PersistHistoryAsync(action, planId).ConfigureAwait(false);
        return action;
    }

    internal static bool IsExpired(string? expiresAt)
    {
        if (string.IsNullOrWhiteSpace(expiresAt)) return false;
        return DateTimeOffset.TryParse(expiresAt, out var parsed) && DateTimeOffset.UtcNow > parsed;
    }

    internal async Task<(bool Verified, string Message)> VerifyInstalledVersionAsync(
        DependencyExecutionAction action,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(action.TargetVersion))
        {
            return (true, "No target version specified; skipped version verification.");
        }

        if (string.IsNullOrWhiteSpace(action.WorkingDirectory) || !Directory.Exists(action.WorkingDirectory))
        {
            return (false, $"Verification failed: working directory '{action.WorkingDirectory}' does not exist.");
        }

        var targetClean = SemverMatcher.ExtractFirstVersion(action.TargetVersion) ?? action.TargetVersion.Trim();
        var context = await _parser.ParseAsync(action.WorkingDirectory, cancellationToken).ConfigureAwait(false);

        var lockMatch = context.LockfileEntries.FirstOrDefault(l =>
            l.Ecosystem == action.Ecosystem &&
            l.Name.Equals(action.PackageName, StringComparison.OrdinalIgnoreCase));

        if (lockMatch is not null && !string.IsNullOrWhiteSpace(lockMatch.ResolvedVersion))
        {
            var resolvedClean = SemverMatcher.ExtractFirstVersion(lockMatch.ResolvedVersion) ?? lockMatch.ResolvedVersion.Trim();
            if (resolvedClean.Equals(targetClean, StringComparison.OrdinalIgnoreCase))
            {
                return (true, $"Verified '{action.PackageName}' resolved to '{lockMatch.ResolvedVersion}' in lockfile.");
            }

            return (false, $"Verification failed: expected '{action.PackageName}' version '{targetClean}', but lockfile resolved '{lockMatch.ResolvedVersion}'.");
        }

        var manifestMatch = context.ManifestDependencies.FirstOrDefault(m =>
            m.Ecosystem == action.Ecosystem &&
            m.Name.Equals(action.PackageName, StringComparison.OrdinalIgnoreCase));

        if (manifestMatch is not null && !string.IsNullOrWhiteSpace(manifestMatch.DeclaredVersion))
        {
            var declaredClean = SemverMatcher.ExtractFirstVersion(manifestMatch.DeclaredVersion) ?? manifestMatch.DeclaredVersion.Trim();
            if (declaredClean.Equals(targetClean, StringComparison.OrdinalIgnoreCase) ||
                manifestMatch.DeclaredVersion.Contains(targetClean, StringComparison.OrdinalIgnoreCase))
            {
                return (true, $"Verified '{action.PackageName}' declared as '{manifestMatch.DeclaredVersion}' in '{manifestMatch.SourceManifest}'.");
            }

            return (false, $"Verification failed: expected '{action.PackageName}' version '{targetClean}', but manifest '{manifestMatch.SourceManifest}' declares '{manifestMatch.DeclaredVersion}'.");
        }

        return (false, $"Verification failed: '{action.PackageName}' was not found in project manifests or lockfiles after update.");
    }

    private async Task PersistHistoryAsync(DependencyExecutionAction action, string? planId)
    {
        if (_store is null) return;
        try
        {
            await _store.InsertInstallationHistoryAsync(new InstallationHistoryEntry(
                Id: $"depinst-{Guid.NewGuid():N}"[..18],
                ExecutedAt: DateTimeOffset.UtcNow.ToString("O"),
                PlanId: planId ?? "dependency-remediation",
                ActionId: action.ActionId,
                ToolId: $"{action.Ecosystem}:{action.PackageManager}",
                PackageId: action.PackageName,
                TargetVersion: action.TargetVersion ?? string.Empty,
                Status: action.Status,
                Summary: action.Logs.LastOrDefault() ?? action.Status,
                LogsJson: JsonSerializer.Serialize(action.Logs)), CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // History persistence should not mask the execution result itself.
        }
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
