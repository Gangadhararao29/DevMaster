using System.Text.Json;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Detection;
using DevMaster.Infrastructure.Launch;
using DevMaster.Infrastructure.Runs;

namespace DevMaster.Infrastructure.WinGet;

/// <summary>
/// Checks package availability and executes approved remediation actions via
/// Microsoft.WinGet.Client (-Mode Silent) primary when available, falling back to
/// controlled winget.exe CLI execution, npm global install, registry PATH refresh, and verification.
/// </summary>
public sealed class WinGetActionExecutor : IWinGetActionExecutor
{
    private readonly IToolScanner _toolScanner;
    private readonly IDevMasterStore _store;

    public WinGetActionExecutor(IToolScanner toolScanner, IDevMasterStore store)
    {
        _toolScanner = toolScanner;
        _store = store;
    }

    public async Task<PackageAvailabilityResult> CheckAvailabilityAsync(
        string winGetPackageId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(winGetPackageId))
        {
            return new PackageAvailabilityResult(winGetPackageId, false, "None", null, "WinGet package ID is empty.");
        }

        var wingetInfo = await WinGetLocator.InspectAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        if (wingetInfo.State == WinGetState.Working && !string.IsNullOrWhiteSpace(wingetInfo.ExecutablePath))
        {
            var res = await RunCommandAsync(
                    wingetInfo.ExecutablePath,
                    ["show", "--id", winGetPackageId, "--exact", "--accept-source-agreements"],
                    cancellationToken)
                .ConfigureAwait(false);

            if (res.ExitCode == 0)
            {
                var ver = SemverMatcher.ExtractFirstVersion(res.Stdout);
                return new PackageAvailabilityResult(
                    winGetPackageId,
                    true,
                    $"winget.exe ({wingetInfo.Version ?? "detected"})",
                    ver,
                    $"Package '{winGetPackageId}' found on WinGet.");
            }

            // Fallback to explicit winget community source if default/msstore source failed
            var combined = $"{res.Stdout}\n{res.Stderr}";
            if (IsSourceError(combined))
            {
                var retry = await RunCommandAsync(
                        wingetInfo.ExecutablePath,
                        ["show", "--id", winGetPackageId, "--exact", "--source", "winget", "--accept-source-agreements"],
                        cancellationToken)
                    .ConfigureAwait(false);
                if (retry.ExitCode == 0)
                {
                    var ver = SemverMatcher.ExtractFirstVersion(retry.Stdout);
                    return new PackageAvailabilityResult(
                        winGetPackageId,
                        true,
                        "winget.exe (source: winget)",
                        ver,
                        $"Package '{winGetPackageId}' found on WinGet ('winget' source).");
                }
            }

            var detail = FirstNonEmptyLine(res.Stderr, res.Stdout);
            return new PackageAvailabilityResult(
                winGetPackageId,
                false,
                wingetInfo.ExecutablePath,
                null,
                $"WinGet lookup failed (exit code {res.ExitCode}): {(string.IsNullOrWhiteSpace(detail) ? "package or source unavailable" : detail)}");
        }

        if (wingetInfo.HasWinGetClientModule)
        {
            return new PackageAvailabilityResult(
                winGetPackageId,
                true,
                "Microsoft.WinGet.Client",
                null,
                $"Microsoft.WinGet.Client is available (winget.exe state: {wingetInfo.State}).");
        }

        return new PackageAvailabilityResult(
            winGetPackageId,
            false,
            wingetInfo.State.ToString(),
            null,
            wingetInfo.Summary);
    }

    public async Task<PlanAction> ExecuteActionAsync(
        PlanAction action,
        bool approved,
        CancellationToken cancellationToken = default)
    {
        if (!approved)
        {
            action.Status = PlanActionStatus.Cancelled;
            action.Logs.Add("Execution aborted: user approval is mandatory.");
            return action;
        }

        if (action.ActionKind == "investigate" || action.Command.Runner == "diagnostic")
        {
            action.Status = PlanActionStatus.InvestigationRequired;
            action.Logs.Add("Manual or PATH investigation required for this action.");
            return action;
        }

        action.Status = PlanActionStatus.Running;
        var executed = false;
        var succeeded = false;

        if (action.Command.Runner == "npm")
        {
            var npmExe = LaunchToolDetector.FindOnPath("npm.cmd") ?? "npm.cmd";
            action.Logs.Add($"Running {npmExe} {string.Join(' ', action.Command.Args)}");
            var res = await RunCommandAsync(npmExe, action.Command.Args, cancellationToken).ConfigureAwait(false);
            AppendOutputLogs(action.Logs, res.Stdout, res.Stderr);
            executed = true;
            succeeded = res.ExitCode == 0;
        }
        else if (action.Command.Runner == "winget")
        {
            var wingetInfo = await WinGetLocator.InspectAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            if (wingetInfo.HasWinGetClientModule)
            {
                var cmdlet = action.ActionKind == "update" ? "Update-WinGetPackage" : "Install-WinGetPackage";
                var psArgs = BuildSafeWinGetModuleScript(cmdlet, action.WinGetPackageId, action.TargetVersion);
                action.Logs.Add($"Executing via Microsoft.WinGet.Client ({cmdlet} -Mode Silent)...");
                var pwshExe = LaunchToolDetector.FindOnPath("pwsh.exe")
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
                var res = await RunCommandAsync(pwshExe, psArgs, cancellationToken).ConfigureAwait(false);
                AppendOutputLogs(action.Logs, res.Stdout, res.Stderr);
                action.Logs.Add($"Microsoft.WinGet.Client exit code: {res.ExitCode}");
                executed = true;
                succeeded = res.ExitCode == 0;
            }
            else if (wingetInfo.State == WinGetState.Working && !string.IsNullOrWhiteSpace(wingetInfo.ExecutablePath))
            {
                action.Logs.Add($"Using winget.exe ({wingetInfo.Version ?? "detected"}) at '{wingetInfo.ExecutablePath}': winget {string.Join(' ', action.Command.Args)}");
                var res = await RunCommandAsync(wingetInfo.ExecutablePath, action.Command.Args, cancellationToken).ConfigureAwait(false);
                AppendOutputLogs(action.Logs, res.Stdout, res.Stderr);
                action.Logs.Add($"winget.exe exit code: {res.ExitCode}");

                // Retry with explicit --source winget if default/msstore source failed
                if (res.ExitCode != 0 && IsSourceError($"{res.Stdout}\n{res.Stderr}") &&
                    !action.Command.Args.Contains("--source", StringComparer.OrdinalIgnoreCase))
                {
                    var retryArgs = action.Command.Args.Concat(["--source", "winget"]).ToList();
                    action.Logs.Add($"Default source failed; retrying with explicit '--source winget'...");
                    res = await RunCommandAsync(wingetInfo.ExecutablePath, retryArgs, cancellationToken).ConfigureAwait(false);
                    AppendOutputLogs(action.Logs, res.Stdout, res.Stderr);
                    action.Logs.Add($"winget.exe retry exit code: {res.ExitCode}");
                }

                executed = true;
                succeeded = res.ExitCode == 0;
            }
            else
            {
                action.Logs.Add($"WinGet unavailable ({wingetInfo.State}): {wingetInfo.Summary}");
                action.Status = PlanActionStatus.Failed;
                return action;
            }
        }

        if (executed && succeeded)
        {
            WindowsRegistryReader.RefreshProcessPathFromRegistry();
            var verified = await _toolScanner.ScanToolAsync(action.ToolId, cancellationToken).ConfigureAwait(false);
            if (verified is { Status: DetectionStatus.Installed or DetectionStatus.Conflict })
            {
                action.Status = PlanActionStatus.Verified;
                action.Logs.Add($"Verification succeeded: {verified.DisplayName} version {verified.ActiveVersion ?? "installed"} at '{verified.ActivePath}'.");
            }
            else
            {
                action.Status = PlanActionStatus.Failed;
                action.Logs.Add($"Command succeeded, but post-install verification did not detect healthy '{action.ToolId}'.");
            }
        }
        else if (executed)
        {
            action.Status = PlanActionStatus.Failed;
        }

        await _store.InsertInstallationHistoryAsync(new InstallationHistoryEntry(
            Id: $"inst-{Guid.NewGuid():N}"[..16],
            ExecutedAt: DateTimeOffset.UtcNow.ToString("O"),
            PlanId: "remediation",
            ActionId: action.ActionId,
            ToolId: action.ToolId,
            PackageId: action.WinGetPackageId,
            TargetVersion: action.TargetVersion,
            Status: action.Status.ToString(),
            Summary: action.Logs.LastOrDefault() ?? action.Status.ToString(),
            LogsJson: JsonSerializer.Serialize(action.Logs)), cancellationToken).ConfigureAwait(false);

        return action;
    }

    private static IReadOnlyList<string> BuildSafeWinGetModuleScript(string cmdlet, string packageId, string targetVersion)
    {
        // Strictly quote validated package ID and exact version if provided
        var cleanId = packageId.Replace("'", "''");
        var versionClause = !string.IsNullOrWhiteSpace(targetVersion) &&
                            !targetVersion.Equals("latest", StringComparison.OrdinalIgnoreCase)
            ? $" -Version '{targetVersion.Replace("'", "''")}'"
            : string.Empty;

        var script = $"Import-Module Microsoft.WinGet.Client -ErrorAction Stop; {cmdlet} -Id '{cleanId}' -MatchOption Equals -Mode Silent{versionClause}";
        return ["-NoProfile", "-NonInteractive", "-Command", script];
    }

    private static void AppendOutputLogs(List<string> logs, string stdout, string stderr)
    {
        if (!string.IsNullOrWhiteSpace(stdout))
        {
            logs.AddRange(stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).TakeLast(30));
        }
        if (!string.IsNullOrWhiteSpace(stderr))
        {
            logs.AddRange(stderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).TakeLast(20));
        }
    }

    private static bool IsSourceError(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;
        return output.Contains("Failed when searching source", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("msstore", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("0x8a15000f", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("source", StringComparison.OrdinalIgnoreCase) && output.Contains("error", StringComparison.OrdinalIgnoreCase);
    }

    private static string FirstNonEmptyLine(params string?[] texts)
    {
        foreach (var text in texts)
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            var line = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
            if (line is not null) return line;
        }
        return string.Empty;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCommandAsync(
        string executable,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        try
        {
            var result = await ProcessRunner.RunAsync(
                executable,
                args,
                timeout: TimeSpan.FromMinutes(10),
                cancellationToken: ct).ConfigureAwait(false);

            if (result.TimedOut)
            {
                return (-1, result.Stdout, "Process timed out and was terminated.");
            }
            if (result.Cancelled)
            {
                return (-1, result.Stdout, "Process was cancelled and terminated.");
            }
            return (result.ExitCode, result.Stdout, result.Stderr);
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.Message);
        }
    }
}
