using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevCompass.App.Features.Storage;

namespace DevCompass.App.Features.Launch;

public sealed record ToolInfo(
    string Id,
    string DisplayName,
    bool Available,
    string? ResolvedPath,
    string? Version,
    string? OverridePath,
    string? Note);

public sealed record GlobalJsonCheckResult(
    bool HasGlobalJson,
    string? GlobalJsonPath,
    string? RequiredSdkVersion,
    bool DotNetAvailable,
    bool IsSatisfied,
    IReadOnlyList<string> InstalledSdks,
    string? Message);

public sealed partial class ToolDetector
{
    public async Task<IReadOnlyList<ToolInfo>> DetectAllAsync(
        UserState state,
        CancellationToken cancellationToken = default)
    {
        var overrides = state.ToolPaths;

        var dotnetTask = DetectDotNetAsync(GetOverride(overrides, "dotnet"), cancellationToken);
        var nodeTask = DetectNodeAsync(GetOverride(overrides, "node"), cancellationToken);
        var vsTask = DetectVisualStudioAsync(GetOverride(overrides, "visualStudio"), cancellationToken);
        var codeTask = DetectVsCodeAsync(GetOverride(overrides, "vsCode"), cancellationToken);
        var ssmsTask = DetectSsmsAsync(GetOverride(overrides, "ssms"), cancellationToken);
        var terminal = DetectTerminal(GetOverride(overrides, "terminal"));
        var rdp = DetectSystemTool("remoteDesktop", "Remote Desktop", GetOverride(overrides, "remoteDesktop"), "mstsc.exe");
        var iis = DetectIisManager(GetOverride(overrides, "iisManager"));

        await Task.WhenAll(dotnetTask, nodeTask, vsTask, codeTask, ssmsTask).ConfigureAwait(false);

        return
        [
            await dotnetTask.ConfigureAwait(false),
            await nodeTask.ConfigureAwait(false),
            await vsTask.ConfigureAwait(false),
            await codeTask.ConfigureAwait(false),
            terminal,
            await ssmsTask.ConfigureAwait(false),
            rdp,
            iis
        ];
    }

    public async Task<ToolInfo> DetectSingleAsync(
        string toolId,
        UserState state,
        CancellationToken cancellationToken = default)
    {
        var ov = GetOverride(state.ToolPaths, toolId);
        return toolId.ToLowerInvariant() switch
        {
            "dotnet" => await DetectDotNetAsync(ov, cancellationToken).ConfigureAwait(false),
            "node" => await DetectNodeAsync(ov, cancellationToken).ConfigureAwait(false),
            "visualstudio" => await DetectVisualStudioAsync(ov, cancellationToken).ConfigureAwait(false),
            "vscode" => await DetectVsCodeAsync(ov, cancellationToken).ConfigureAwait(false),
            "terminal" => DetectTerminal(ov),
            "ssms" => await DetectSsmsAsync(ov, cancellationToken).ConfigureAwait(false),
            "remotedesktop" => DetectSystemTool("remoteDesktop", "Remote Desktop", ov, "mstsc.exe"),
            "iismanager" => DetectIisManager(ov),
            _ => new ToolInfo(toolId, toolId, false, null, null, ov, "Unknown tool identifier.")
        };
    }

    public async Task<GlobalJsonCheckResult> CheckGlobalJsonAndDotNetAsync(
        string workingDirectory,
        string? repoRoot,
        UserState state,
        CancellationToken cancellationToken = default)
    {
        var dotnet = await DetectDotNetAsync(GetOverride(state.ToolPaths, "dotnet"), cancellationToken).ConfigureAwait(false);
        var globalJsonPath = FindGlobalJson(workingDirectory, repoRoot);

        if (!dotnet.Available || string.IsNullOrEmpty(dotnet.ResolvedPath))
        {
            return new GlobalJsonCheckResult(
                HasGlobalJson: globalJsonPath is not null,
                GlobalJsonPath: globalJsonPath,
                RequiredSdkVersion: null,
                DotNetAvailable: false,
                IsSatisfied: false,
                InstalledSdks: [],
                Message: "The .NET SDK ('dotnet') is not installed or could not be found. Install the .NET SDK or set its path in Settings.");
        }

        var sdksOutput = await RunVersionCommandAsync(dotnet.ResolvedPath, ["--list-sdks"], cancellationToken).ConfigureAwait(false);
        var installedSdks = ParseSdkList(sdksOutput);

        if (installedSdks.Count == 0)
        {
            return new GlobalJsonCheckResult(
                HasGlobalJson: globalJsonPath is not null,
                GlobalJsonPath: globalJsonPath,
                RequiredSdkVersion: null,
                DotNetAvailable: false,
                IsSatisfied: false,
                InstalledSdks: [],
                Message: "dotnet.exe was found, but no .NET SDKs are installed. Install the .NET SDK to run .NET projects.");
        }

        if (globalJsonPath is null)
        {
            return new GlobalJsonCheckResult(false, null, null, true, true, installedSdks, null);
        }

        string? requiredVersion = null;
        string? rollForward = null;
        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(globalJsonPath, cancellationToken).ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("sdk", out var sdkElem))
            {
                if (sdkElem.TryGetProperty("version", out var verElem))
                {
                    requiredVersion = verElem.GetString()?.Trim();
                }
                if (sdkElem.TryGetProperty("rollForward", out var rfElem))
                {
                    rollForward = rfElem.GetString()?.Trim();
                }
            }
        }
        catch (JsonException ex)
        {
            return new GlobalJsonCheckResult(
                true,
                globalJsonPath,
                null,
                true,
                false,
                installedSdks,
                $"Could not parse global.json at '{globalJsonPath}': {ex.Message}");
        }

        if (string.IsNullOrWhiteSpace(requiredVersion))
        {
            return new GlobalJsonCheckResult(true, globalJsonPath, null, true, true, installedSdks, null);
        }

        var satisfied = IsSdkRequirementSatisfied(requiredVersion, rollForward, installedSdks);
        var message = satisfied
            ? null
            : $"global.json requires .NET SDK '{requiredVersion}' (rollForward: {rollForward ?? "latestPatch"}), but installed SDKs are: {string.Join(", ", installedSdks)}.";

        return new GlobalJsonCheckResult(true, globalJsonPath, requiredVersion, true, satisfied, installedSdks, message);
    }

    internal static bool IsSdkRequirementSatisfied(
        string requiredVersion,
        string? rollForward,
        IReadOnlyList<string> installedSdks)
    {
        if (!TryParseSdkVersion(requiredVersion, out var req))
        {
            return installedSdks.Any(s => string.Equals(s, requiredVersion, StringComparison.OrdinalIgnoreCase));
        }

        var rf = string.IsNullOrWhiteSpace(rollForward) ? "latestPatch" : rollForward.Trim();
        foreach (var candidateText in installedSdks)
        {
            if (!TryParseSdkVersion(candidateText, out var cand))
            {
                continue;
            }

            if (string.Equals(rf, "disable", StringComparison.OrdinalIgnoreCase))
            {
                if (cand == req) return true;
            }
            else if (string.Equals(rf, "patch", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(rf, "latestPatch", StringComparison.OrdinalIgnoreCase))
            {
                if (cand.Major == req.Major && cand.Minor == req.Minor &&
                    cand.FeatureBand == req.FeatureBand && cand.Patch >= req.Patch)
                {
                    return true;
                }
            }
            else if (string.Equals(rf, "feature", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(rf, "latestFeature", StringComparison.OrdinalIgnoreCase))
            {
                if (cand.Major == req.Major && cand.Minor == req.Minor &&
                    (cand.FeatureBand > req.FeatureBand || (cand.FeatureBand == req.FeatureBand && cand.Patch >= req.Patch)))
                {
                    return true;
                }
            }
            else if (string.Equals(rf, "minor", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(rf, "latestMinor", StringComparison.OrdinalIgnoreCase))
            {
                if (cand.Major == req.Major && cand.CompareTo(req) >= 0)
                {
                    return true;
                }
            }
            else if (string.Equals(rf, "major", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(rf, "latestMajor", StringComparison.OrdinalIgnoreCase))
            {
                if (cand.CompareTo(req) >= 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private readonly record struct SdkVersion(int Major, int Minor, int FeatureBand, int Patch) : IComparable<SdkVersion>
    {
        public int CompareTo(SdkVersion other)
        {
            var c = Major.CompareTo(other.Major);
            if (c != 0) return c;
            c = Minor.CompareTo(other.Minor);
            if (c != 0) return c;
            c = FeatureBand.CompareTo(other.FeatureBand);
            if (c != 0) return c;
            return Patch.CompareTo(other.Patch);
        }
    }

    private static bool TryParseSdkVersion(string text, out SdkVersion version)
    {
        version = default;
        var core = text.Split('-', '+')[0];
        var parts = core.Split('.');
        if (parts.Length < 3 ||
            !int.TryParse(parts[0], out var major) ||
            !int.TryParse(parts[1], out var minor) ||
            !int.TryParse(parts[2], out var patchCombined))
        {
            return false;
        }

        var featureBand = patchCombined / 100;
        var patch = patchCombined % 100;
        version = new SdkVersion(major, minor, featureBand, patch);
        return true;
    }

    private static IReadOnlyList<string> ParseSdkList(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return [];
        var list = new List<string>();
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var match = SdkLineRegex().Match(line.Trim());
            if (match.Success)
            {
                list.Add(match.Groups[1].Value);
            }
        }
        return list;
    }

    private static string? FindGlobalJson(string workingDirectory, string? repoRoot)
    {
        var current = Path.GetFullPath(workingDirectory);
        var limit = string.IsNullOrWhiteSpace(repoRoot) ? null : Path.GetFullPath(repoRoot);

        while (!string.IsNullOrEmpty(current))
        {
            var candidate = Path.Combine(current, "global.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            if (limit is not null && string.Equals(current, limit, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            var parent = Directory.GetParent(current)?.FullName;
            if (parent is null || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            current = parent;
        }

        return null;
    }

    private static async Task<ToolInfo> DetectDotNetAsync(string? overridePath, CancellationToken ct)
    {
        var path = ResolveExecutable(overridePath, "dotnet.exe", [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe")
        ]);

        if (path is null)
        {
            return new ToolInfo("dotnet", ".NET SDK", false, null, null, overridePath,
                overridePath is not null ? "Configured override path was not found." : "dotnet.exe not found.");
        }

        var sdksOutput = await RunVersionCommandAsync(path, ["--list-sdks"], ct).ConfigureAwait(false);
        var sdks = ParseSdkList(sdksOutput);
        if (sdks.Count == 0)
        {
            return new ToolInfo("dotnet", ".NET SDK", false, path, null, overridePath,
                "dotnet.exe found, but no .NET SDKs are installed.");
        }

        return new ToolInfo("dotnet", ".NET SDK", true, path, sdks[^1], overridePath,
            sdks.Count > 1 ? $"{sdks.Count} SDKs installed" : null);
    }

    private static async Task<ToolInfo> DetectNodeAsync(string? overridePath, CancellationToken ct)
    {
        var path = ResolveExecutable(overridePath, "node.exe", [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "nodejs", "node.exe")
        ]);

        if (path is null)
        {
            return new ToolInfo("node", "Node.js", false, null, null, overridePath,
                overridePath is not null ? "Configured override path was not found." : "node.exe not found.");
        }

        var version = (await RunVersionCommandAsync(path, ["--version"], ct).ConfigureAwait(false))?.Trim();
        return new ToolInfo("node", "Node.js", true, path, version, overridePath, null);
    }

    private static async Task<ToolInfo> DetectVisualStudioAsync(string? overridePath, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            var exists = File.Exists(overridePath);
            return new ToolInfo("visualStudio", "Visual Studio", exists, exists ? overridePath : null, null, overridePath,
                exists ? "Manual override" : "Configured override path was not found.");
        }

        var vswhere = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");

        if (!File.Exists(vswhere))
        {
            return new ToolInfo("visualStudio", "Visual Studio", false, null, null, null, "vswhere.exe not found.");
        }

        var productPath = (await RunVersionCommandAsync(vswhere, ["-latest", "-property", "productPath"], ct).ConfigureAwait(false))?
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim();
        var version = (await RunVersionCommandAsync(vswhere, ["-latest", "-property", "catalog_productDisplayVersion"], ct).ConfigureAwait(false))?
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim();

        var available = !string.IsNullOrWhiteSpace(productPath) && File.Exists(productPath);
        return new ToolInfo("visualStudio", "Visual Studio", available, available ? productPath : null, version, null,
            available ? null : "Visual Studio installation not found.");
    }

    private static async Task<ToolInfo> DetectVsCodeAsync(string? overridePath, CancellationToken ct)
    {
        var path = ResolveExecutable(overridePath, "Code.exe", [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft VS Code", "Code.exe")
        ]);

        if (path is null)
        {
            return new ToolInfo("vsCode", "VS Code", false, null, null, overridePath,
                overridePath is not null ? "Configured override path was not found." : "Code.exe not found.");
        }

        string? version = null;
        try
        {
            version = FileVersionInfo.GetVersionInfo(path).ProductVersion;
        }
        catch
        {
            // Optional metadata.
        }

        await Task.CompletedTask;
        return new ToolInfo("vsCode", "VS Code", true, path, version, overridePath, null);
    }

    private static ToolInfo DetectTerminal(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            var exists = File.Exists(overridePath);
            return new ToolInfo("terminal", "Terminal", exists, exists ? overridePath : null, null, overridePath,
                exists ? "Manual override" : "Configured override path was not found.");
        }

        var wt = ResolveExecutable(null, "wt.exe", [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe")
        ]);
        if (wt is not null)
        {
            return new ToolInfo("terminal", "Terminal", true, wt, null, null, "Windows Terminal");
        }

        var ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        return new ToolInfo("terminal", "Terminal", File.Exists(ps), File.Exists(ps) ? ps : null, null, null,
            File.Exists(ps) ? "PowerShell fallback" : "No terminal executable found.");
    }

    private static async Task<ToolInfo> DetectSsmsAsync(string? overridePath, CancellationToken ct)
    {
        var candidates = new List<string>();
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
        })
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root, "Microsoft SQL Server Management Studio*"))
                {
                    candidates.Add(Path.Combine(dir, "Common7", "IDE", "Ssms.exe"));
                }
            }
            catch
            {
                // Ignore restricted directories.
            }
        }

        var path = ResolveExecutable(overridePath, "Ssms.exe", candidates);
        string? version = null;
        if (path is not null)
        {
            try
            {
                version = FileVersionInfo.GetVersionInfo(path).ProductVersion;
            }
            catch
            {
                // Optional metadata.
            }
        }

        await Task.CompletedTask;
        return new ToolInfo("ssms", "SSMS", path is not null, path, version, overridePath,
            path is null ? "Ssms.exe not found." : null);
    }

    private static ToolInfo DetectSystemTool(string id, string displayName, string? overridePath, string exeName)
    {
        var path = ResolveExecutable(overridePath, exeName, [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), exeName)
        ]);
        return new ToolInfo(id, displayName, path is not null, path, null, overridePath,
            path is null ? $"{exeName} not found." : null);
    }

    private static ToolInfo DetectIisManager(string? overridePath)
    {
        var path = ResolveExecutable(overridePath, "InetMgr.exe", [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "inetsrv", "InetMgr.exe")
        ]);
        return new ToolInfo("iisManager", "IIS Manager", path is not null, path, null, overridePath,
            path is null ? "IIS Management Console (InetMgr.exe) not installed." : "May require elevation for remote IIS.");
    }

    private static string? GetOverride(Dictionary<string, string> overrides, string key)
    {
        return overrides.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val) ? val.Trim().Trim('"') : null;
    }

    internal static string? ResolveExecutable(string? overridePath, string fileName, IEnumerable<string> wellKnownPaths)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return File.Exists(overridePath) ? Path.GetFullPath(overridePath) : null;
        }

        foreach (var candidate in wellKnownPaths)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim().Trim('"'), fileName);
                    if (File.Exists(candidate))
                    {
                        return Path.GetFullPath(candidate);
                    }
                }
                catch
                {
                    // Skip malformed PATH entries.
                }
            }
        }

        return null;
    }

    private static async Task<string?> RunVersionCommandAsync(
        string executable,
        IEnumerable<string> arguments,
        CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo(executable)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }

            using var process = Process.Start(psi);
            if (process is null) return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            var output = await process.StandardOutput.ReadToEndAsync(timeoutCts.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return output;
        }
        catch
        {
            return null;
        }
    }

    [GeneratedRegex(@"^(\d+\.\d+\.\d+(?:-[^\s]+)?)\s+\[")]
    private static partial Regex SdkLineRegex();
}
