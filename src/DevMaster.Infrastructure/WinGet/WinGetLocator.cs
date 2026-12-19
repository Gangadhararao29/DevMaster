using System.ComponentModel;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Detection;
using DevMaster.Infrastructure.Launch;
using DevMaster.Infrastructure.Runs;

namespace DevMaster.Infrastructure.WinGet;

public enum WinGetState
{
    Working,
    Missing,
    Inaccessible,
    Broken
}

public sealed record WinGetDiagnosticInfo(
    WinGetState State,
    string? ExecutablePath,
    string? Version,
    string Stdout,
    string Stderr,
    int ExitCode,
    bool HasWinGetClientModule,
    string? AppInstallerPackageInfo,
    string Summary);

/// <summary>
/// Locates and validates WinGet across PATH, App Execution Aliases, registered App Installer
/// packages, known user/system locations, and the Microsoft.WinGet.Client PowerShell module.
/// </summary>
public static class WinGetLocator
{
    public static async Task<WinGetDiagnosticInfo> InspectAsync(
        string? overridePath = null,
        CancellationToken cancellationToken = default)
    {
        WindowsRegistryReader.RefreshProcessPathFromRegistry();

        var hasClientModuleTask = IsWinGetClientModuleInstalledAsync(cancellationToken);
        var appInstallerLocationTask = GetAppInstallerInstallLocationAsync(cancellationToken);

        var candidates = CollectCandidatePaths(overridePath);

        var appInstallerLocation = await appInstallerLocationTask.ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(appInstallerLocation))
        {
            var appxExe = Path.Combine(appInstallerLocation, "winget.exe");
            if (!candidates.Contains(appxExe, StringComparer.OrdinalIgnoreCase))
            {
                candidates.Add(appxExe);
            }
        }

        WinGetDiagnosticInfo? firstInaccessible = null;
        WinGetDiagnosticInfo? firstBroken = null;

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!FileExistsSafe(candidate, out var accessError))
            {
                if (accessError is not null && firstInaccessible is null)
                {
                    firstInaccessible = new WinGetDiagnosticInfo(
                        WinGetState.Inaccessible,
                        candidate,
                        null,
                        string.Empty,
                        accessError,
                        -1,
                        false,
                        appInstallerLocation,
                        $"WinGet at '{candidate}' is inaccessible: {accessError}");
                }
                continue;
            }

            var probe = await ProbeWinGetVersionAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (probe.ExitCode == 0)
            {
                var version = SemverMatcher.ExtractFirstVersion($"{probe.Stdout}\n{probe.Stderr}");
                var hasModule = await hasClientModuleTask.ConfigureAwait(false);
                return new WinGetDiagnosticInfo(
                    WinGetState.Working,
                    candidate,
                    version,
                    probe.Stdout,
                    probe.Stderr,
                    probe.ExitCode,
                    hasModule,
                    appInstallerLocation,
                    $"WinGet {(version is not null ? $"v{version} " : string.Empty)}working at '{candidate}'.");
            }

            if (probe.IsAccessDenied)
            {
                firstInaccessible ??= new WinGetDiagnosticInfo(
                    WinGetState.Inaccessible,
                    candidate,
                    null,
                    probe.Stdout,
                    probe.Stderr,
                    probe.ExitCode,
                    false,
                    appInstallerLocation,
                    $"WinGet at '{candidate}' cannot be executed due to permissions: {probe.Stderr}");
            }
            else
            {
                firstBroken ??= new WinGetDiagnosticInfo(
                    WinGetState.Broken,
                    candidate,
                    null,
                    probe.Stdout,
                    probe.Stderr,
                    probe.ExitCode,
                    false,
                    appInstallerLocation,
                    $"WinGet at '{candidate}' failed validation (exit code {probe.ExitCode}): {FirstNonEmpty(probe.Stderr, probe.Stdout, "no output")}");
            }
        }

        var clientModuleInstalled = await hasClientModuleTask.ConfigureAwait(false);

        if (firstBroken is not null)
        {
            return firstBroken with { HasWinGetClientModule = clientModuleInstalled };
        }

        if (firstInaccessible is not null)
        {
            return firstInaccessible with { HasWinGetClientModule = clientModuleInstalled };
        }

        return new WinGetDiagnosticInfo(
            WinGetState.Missing,
            null,
            null,
            string.Empty,
            string.Empty,
            -1,
            clientModuleInstalled,
            appInstallerLocation,
            clientModuleInstalled
                ? "winget.exe was not found on PATH or App Execution Aliases, though Microsoft.WinGet.Client module is installed."
                : "WinGet (App Installer / winget.exe) was not found in PATH, WindowsApps App Execution Aliases, or registered AppX packages.");
    }

    public static List<string> CollectCandidatePaths(string? overridePath = null)
    {
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path);
                if (seen.Add(full))
                {
                    candidates.Add(full);
                }
            }
            catch
            {
                if (seen.Add(path))
                {
                    candidates.Add(path);
                }
            }
        }

        AddCandidate(overridePath);

        // 1. Current process PATH
        foreach (var dir in PathResolver.GetProcessPathEntries())
        {
            try
            {
                AddCandidate(Path.Combine(dir, "winget.exe"));
            }
            catch
            {
                // Skip malformed PATH entry
            }
        }

        // 2. Windows App Execution Alias locations
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            AddCandidate(Path.Combine(localAppData, "Microsoft", "WindowsApps", "winget.exe"));
            AddCandidate(Path.Combine(localAppData, "Microsoft", "WindowsApps", "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe", "winget.exe"));

            var wingetPackagesDir = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wingetPackagesDir))
            {
                try
                {
                    foreach (var pkgDir in Directory.EnumerateDirectories(wingetPackagesDir, "*AppInstaller*"))
                    {
                        AddCandidate(Path.Combine(pkgDir, "winget.exe"));
                    }
                }
                catch
                {
                    // Ignore inaccessible package folders
                }
            }
        }

        // 3. Known system / ProgramFiles locations
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            AddCandidate(Path.Combine(programFiles, "WinGet", "winget.exe"));
            var windowsApps = Path.Combine(programFiles, "WindowsApps");
            if (Directory.Exists(windowsApps))
            {
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(windowsApps, "Microsoft.DesktopAppInstaller_*"))
                    {
                        AddCandidate(Path.Combine(dir, "winget.exe"));
                    }
                }
                catch
                {
                    // ProgramFiles\WindowsApps often requires elevated/TrustedInstaller read access
                }
            }
        }

        return candidates;
    }

    public static async Task<bool> IsWinGetClientModuleInstalledAsync(CancellationToken ct = default)
    {
        try
        {
            var pwsh = GetPowerShellExecutable();
            if (pwsh is null) return false;

            var res = await ProcessRunner.RunAsync(
                pwsh,
                ["-NoProfile", "-NonInteractive", "-Command", "if (Get-Module -ListAvailable -Name Microsoft.WinGet.Client) { exit 0 } else { exit 1 }"],
                timeout: TimeSpan.FromSeconds(10),
                cancellationToken: ct).ConfigureAwait(false);
            return !res.TimedOut && !res.Cancelled && res.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string?> GetAppInstallerInstallLocationAsync(CancellationToken ct)
    {
        try
        {
            var pwsh = GetPowerShellExecutable();
            if (pwsh is null) return null;

            var res = await ProcessRunner.RunAsync(
                pwsh,
                ["-NoProfile", "-NonInteractive", "-Command", "(Get-AppxPackage -Name 'Microsoft.DesktopAppInstaller' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty InstallLocation)"],
                timeout: TimeSpan.FromSeconds(10),
                cancellationToken: ct).ConfigureAwait(false);

            if (!res.TimedOut && !res.Cancelled && res.ExitCode == 0)
            {
                var loc = res.Stdout.Trim();
                return string.IsNullOrWhiteSpace(loc) ? null : loc;
            }
        }
        catch
        {
            // Ignore Appx query failure
        }
        return null;
    }

    private static string? GetPowerShellExecutable()
    {
        var pwsh = LaunchToolDetector.FindOnPath("pwsh.exe");
        if (!string.IsNullOrWhiteSpace(pwsh) && File.Exists(pwsh))
        {
            return pwsh;
        }

        var winPs = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        return File.Exists(winPs) ? winPs : null;
    }

    private static bool FileExistsSafe(string path, out string? accessError)
    {
        accessError = null;
        try
        {
            return File.Exists(path);
        }
        catch (UnauthorizedAccessException ex)
        {
            accessError = ex.Message;
            return false;
        }
        catch (Exception ex) when (ex is IOException or System.Security.SecurityException)
        {
            accessError = ex.Message;
            return false;
        }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr, bool IsAccessDenied)> ProbeWinGetVersionAsync(
        string executablePath,
        CancellationToken ct)
    {
        try
        {
            var result = await ProcessRunner.RunAsync(
                executablePath,
                ["--version"],
                timeout: TimeSpan.FromSeconds(10),
                cancellationToken: ct).ConfigureAwait(false);

            if (result.TimedOut)
            {
                return (-1, result.Stdout, "winget --version timed out.", false);
            }
            if (result.Cancelled)
            {
                return (-1, result.Stdout, "winget --version was cancelled.", false);
            }

            return (result.ExitCode, result.Stdout, result.Stderr, false);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5) // ERROR_ACCESS_DENIED
        {
            return (-1, string.Empty, ex.Message, true);
        }
        catch (UnauthorizedAccessException ex)
        {
            return (-1, string.Empty, ex.Message, true);
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.Message, false);
        }
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? string.Empty;
}
