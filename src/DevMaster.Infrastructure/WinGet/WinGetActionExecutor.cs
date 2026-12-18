using System.Diagnostics;
using System.Text.Json;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Detection;
using DevMaster.Infrastructure.Launch;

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

        // Try winget.exe show (safe ArgumentList)
        var wingetExe = LaunchToolDetector.FindOnPath("winget.exe");
        if (!string.IsNullOrWhiteSpace(wingetExe))
        {
            var res = await RunCommandAsync(wingetExe, ["show", "--id", winGetPackageId, "--exact", "--accept-source-agreements"], cancellationToken)
                .ConfigureAwait(false);
            if (res.ExitCode == 0)
            {
                var ver = SemverMatcher.ExtractFirstVersion(res.Stdout);
                return new PackageAvailabilityResult(winGetPackageId, true, "winget.exe", ver, $"Package '{winGetPackageId}' found on WinGet.");
            }
            return new PackageAvailabilityResult(winGetPackageId, false, "winget.exe", null, $"Package '{winGetPackageId}' lookup returned exit code {res.ExitCode}.");
        }

        return new PackageAvailabilityResult(winGetPackageId, false, "Unavailable", null, "winget.exe was not found on this machine.");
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
            // Decision #3: Prefer Microsoft.WinGet.Client -Mode Silent if installed, else controlled winget.exe CLI fallback
            var hasWinGetModule = await IsWinGetClientModuleInstalledAsync(cancellationToken).ConfigureAwait(false);
            if (hasWinGetModule)
            {
                var cmdlet = action.ActionKind == "update" ? "Update-WinGetPackage" : "Install-WinGetPackage";
                var psArgs = BuildSafeWinGetModuleScript(cmdlet, action.WinGetPackageId, action.TargetVersion);
                action.Logs.Add($"Executing via Microsoft.WinGet.Client ({cmdlet} -Mode Silent)...");
                var pwshExe = LaunchToolDetector.FindOnPath("pwsh.exe")
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
                var res = await RunCommandAsync(pwshExe, psArgs, cancellationToken).ConfigureAwait(false);
                AppendOutputLogs(action.Logs, res.Stdout, res.Stderr);
                executed = true;
                succeeded = res.ExitCode == 0;
            }
            else
            {
                var wingetExe = LaunchToolDetector.FindOnPath("winget.exe");
                if (string.IsNullOrWhiteSpace(wingetExe))
                {
                    action.Logs.Add("Neither Microsoft.WinGet.Client nor winget.exe was found on this workstation.");
                    action.Status = PlanActionStatus.Failed;
                    return action;
                }

                action.Logs.Add($"Microsoft.WinGet.Client module not detected; using winget.exe CLI fallback: winget {string.Join(' ', action.Command.Args)}");
                var res = await RunCommandAsync(wingetExe, action.Command.Args, cancellationToken).ConfigureAwait(false);
                AppendOutputLogs(action.Logs, res.Stdout, res.Stderr);
                executed = true;
                succeeded = res.ExitCode == 0;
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

    private static async Task<bool> IsWinGetClientModuleInstalledAsync(CancellationToken ct)
    {
        try
        {
            var pwsh = LaunchToolDetector.FindOnPath("pwsh.exe")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(pwsh)) return false;

            var res = await RunCommandAsync(
                pwsh,
                ["-NoProfile", "-NonInteractive", "-Command", "if (Get-Module -ListAvailable -Name Microsoft.WinGet.Client) { exit 0 } else { exit 1 }"],
                ct).ConfigureAwait(false);
            return res.ExitCode == 0;
        }
        catch
        {
            return false;
        }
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

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCommandAsync(
        string executable,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null) return (-1, string.Empty, "Process failed to launch.");

            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return (proc.ExitCode, await outTask.ConfigureAwait(false), await errTask.ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.Message);
        }
    }
}
