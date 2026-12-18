using System.Diagnostics;
using System.Text.Json;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;

namespace DevMaster.Infrastructure.Launch;

/// <summary>
/// Detects developer launch tools (Visual Studio, VS Code, SSMS, Terminal, IIS, RDP, Git, .NET)
/// while honoring user overrides persisted in SQLite.
/// </summary>
public sealed class LaunchToolDetector : ILaunchToolDetector
{
    private readonly IDevMasterStore _store;

    public LaunchToolDetector(IDevMasterStore store)
    {
        _store = store;
    }

    public async Task<IReadOnlyList<LaunchToolStatus>> DetectToolsAsync(CancellationToken cancellationToken = default)
    {
        var overrides = await _store.GetToolPathOverridesAsync(cancellationToken).ConfigureAwait(false);
        var projects = await _store.ListProjectsAsync(cancellationToken).ConfigureAwait(false);

        var requiredTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var proj in projects)
        {
            foreach (var repo in proj.Repositories)
            {
                if (!string.IsNullOrWhiteSpace(repo.Ide))
                {
                    var key = repo.Ide.Trim().ToLowerInvariant() switch
                    {
                        "visualstudio" or "vs" => "vs",
                        "vscode" => "vscode",
                        _ => repo.Ide.Trim().ToLowerInvariant()
                    };
                    requiredTools.Add(key);
                }
            }

            foreach (var env in proj.Environments)
            {
                foreach (var res in env.Resources)
                {
                    if (res.Kind.Equals("sql", StringComparison.OrdinalIgnoreCase)) requiredTools.Add("ssms");
                    if (res.Kind.Equals("server", StringComparison.OrdinalIgnoreCase))
                    {
                        requiredTools.Add("rdp");
                        requiredTools.Add("iis");
                    }
                }
            }
        }

        var list = new List<LaunchToolStatus>
        {
            DetectVisualStudio(overrides, requiredTools.Contains("vs")),
            DetectFromCandidates("vscode", "Visual Studio Code", overrides, requiredTools.Contains("vscode"), GetVsCodeCandidates(), "Code.exe"),
            DetectFromCandidates("ssms", "SQL Server Management Studio", overrides, requiredTools.Contains("ssms"), GetSsmsCandidates(), "Ssms.exe"),
            DetectTerminal(overrides),
            DetectFromCandidates("iis", "IIS Manager", overrides, requiredTools.Contains("iis"), [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "inetsrv", "InetMgr.exe")], "InetMgr.exe"),
            DetectFromCandidates("rdp", "Remote Desktop (mstsc)", overrides, requiredTools.Contains("rdp"), [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "mstsc.exe")], "mstsc.exe"),
            DetectFromCandidates("git", "Git CLI", overrides, false, GetGitCandidates(), "git.exe"),
            DetectFromCandidates("dotnet", ".NET SDK CLI", overrides, false, [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe")], "dotnet.exe")
        };

        return list;
    }

    public async Task<string?> ResolveExecutableAsync(string toolId, CancellationToken cancellationToken = default)
    {
        var canonicalId = toolId.Trim().ToLowerInvariant() switch
        {
            "vs" or "visualstudio" => "vs",
            "vscode" => "vscode",
            _ => toolId.Trim()
        };
        var all = await DetectToolsAsync(cancellationToken).ConfigureAwait(false);
        return all.FirstOrDefault(t => t.Id.Equals(canonicalId, StringComparison.OrdinalIgnoreCase))?.ResolvedPath;
    }

    public Task<GlobalJsonRollForwardDiagnostic?> CheckGlobalJsonAsync(string rootPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
        {
            return Task.FromResult<GlobalJsonRollForwardDiagnostic?>(null);
        }

        var globalJsonPath = Path.Combine(rootPath, "global.json");
        if (!File.Exists(globalJsonPath))
        {
            return Task.FromResult<GlobalJsonRollForwardDiagnostic?>(null);
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(globalJsonPath));
            if (!doc.RootElement.TryGetProperty("sdk", out var sdkObj) || sdkObj.ValueKind != JsonValueKind.Object)
            {
                return Task.FromResult<GlobalJsonRollForwardDiagnostic?>(null);
            }

            var version = sdkObj.TryGetProperty("version", out var vEl) && vEl.ValueKind == JsonValueKind.String
                ? vEl.GetString()
                : null;
            var rollForward = sdkObj.TryGetProperty("rollForward", out var rfEl) && rfEl.ValueKind == JsonValueKind.String
                ? rfEl.GetString()
                : null;

            var needsAttention = string.Equals(rollForward, "disable", StringComparison.OrdinalIgnoreCase);
            var msg = needsAttention
                ? $"global.json pins SDK '{version ?? "unknown"}' with rollForward=disable; ensure exact SDK is installed."
                : $"global.json specifies SDK '{version ?? "any"}' (rollForward: {rollForward ?? "default"}).";

            return Task.FromResult<GlobalJsonRollForwardDiagnostic?>(
                new GlobalJsonRollForwardDiagnostic(globalJsonPath, version, rollForward, msg, needsAttention));
        }
        catch
        {
            return Task.FromResult<GlobalJsonRollForwardDiagnostic?>(
                new GlobalJsonRollForwardDiagnostic(globalJsonPath, null, null, "global.json could not be parsed as valid JSON.", true));
        }
    }

    private static LaunchToolStatus DetectVisualStudio(IReadOnlyDictionary<string, string> overrides, bool isRequired)
    {
        if (overrides.TryGetValue("vs", out var overridePath) && !string.IsNullOrWhiteSpace(overridePath))
        {
            var exists = File.Exists(overridePath);
            return new LaunchToolStatus("vs", "Visual Studio", exists, exists ? overridePath : null, overridePath, null, "User Override", isRequired);
        }

        var vswhere = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio",
            "Installer",
            "vswhere.exe");

        if (File.Exists(vswhere))
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = vswhere,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-latest");
                psi.ArgumentList.Add("-products");
                psi.ArgumentList.Add("*");
                psi.ArgumentList.Add("-property");
                psi.ArgumentList.Add("productPath");

                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    var output = proc.StandardOutput.ReadToEnd().Trim();
                    proc.WaitForExit(3000);
                    if (!string.IsNullOrWhiteSpace(output) && File.Exists(output))
                    {
                        return new LaunchToolStatus("vs", "Visual Studio", true, output, null, GetFileVersion(output), "vswhere", isRequired);
                    }
                }
            }
            catch
            {
                // Fallback to disk probe
            }
        }

        string[] years = ["2022", "2026", "2019"];
        string[] editions = ["Enterprise", "Professional", "Community", "Preview", "BuildTools"];
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        ];

        foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            foreach (var year in years)
            {
                foreach (var edition in editions)
                {
                    var candidate = Path.Combine(root, "Microsoft Visual Studio", year, edition, "Common7", "IDE", "devenv.exe");
                    if (File.Exists(candidate))
                    {
                        return new LaunchToolStatus("vs", "Visual Studio", true, candidate, null, GetFileVersion(candidate), "Disk Probe", isRequired);
                    }
                }
            }
        }

        return new LaunchToolStatus("vs", "Visual Studio", false, null, null, null, "Not Found", isRequired);
    }

    private static LaunchToolStatus DetectTerminal(IReadOnlyDictionary<string, string> overrides)
    {
        if (overrides.TryGetValue("terminal", out var overridePath) && !string.IsNullOrWhiteSpace(overridePath))
        {
            var exists = File.Exists(overridePath);
            return new LaunchToolStatus("terminal", "Windows Terminal / PowerShell", exists, exists ? overridePath : null, overridePath, null, "User Override");
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var wtCandidate = Path.Combine(localAppData, "Microsoft", "WindowsApps", "wt.exe");
        if (File.Exists(wtCandidate))
        {
            return new LaunchToolStatus("terminal", "Windows Terminal", true, wtCandidate, null, null, "WindowsApps");
        }

        var pwsh = FindOnPath("pwsh.exe");
        if (pwsh is not null)
        {
            return new LaunchToolStatus("terminal", "PowerShell 7", true, pwsh, null, GetFileVersion(pwsh), "PATH");
        }

        var ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        if (File.Exists(ps))
        {
            return new LaunchToolStatus("terminal", "Windows PowerShell", true, ps, null, null, "System32");
        }

        return new LaunchToolStatus("terminal", "Terminal", false, null, null, null, "Not Found");
    }

    private static LaunchToolStatus DetectFromCandidates(
        string id,
        string displayName,
        IReadOnlyDictionary<string, string> overrides,
        bool isRequired,
        IEnumerable<string> candidates,
        string pathExeName)
    {
        if (overrides.TryGetValue(id, out var overridePath) && !string.IsNullOrWhiteSpace(overridePath))
        {
            var exists = File.Exists(overridePath);
            return new LaunchToolStatus(id, displayName, exists, exists ? overridePath : null, overridePath, exists ? GetFileVersion(overridePath) : null, "User Override", isRequired);
        }

        foreach (var path in candidates)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                return new LaunchToolStatus(id, displayName, true, path, null, GetFileVersion(path), "Standard Path", isRequired);
            }
        }

        var onPath = FindOnPath(pathExeName);
        if (onPath is not null)
        {
            return new LaunchToolStatus(id, displayName, true, onPath, null, GetFileVersion(onPath), "PATH", isRequired);
        }

        return new LaunchToolStatus(id, displayName, false, null, null, null, "Not Found", isRequired);
    }

    private static IEnumerable<string> GetVsCodeCandidates()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return
        [
            Path.Combine(localAppData, "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(pf, "Microsoft VS Code", "Code.exe")
        ];
    }

    private static IEnumerable<string> GetSsmsCandidates()
    {
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return
        [
            Path.Combine(pf86, "Microsoft SQL Server Management Studio 20", "Common7", "IDE", "Ssms.exe"),
            Path.Combine(pf86, "Microsoft SQL Server Management Studio 19", "Common7", "IDE", "Ssms.exe"),
            Path.Combine(pf86, "Microsoft SQL Server Management Studio 18", "Common7", "IDE", "Ssms.exe"),
            Path.Combine(pf, "Microsoft SQL Server Management Studio 21", "Release", "Common7", "IDE", "Ssms.exe")
        ];
    }

    private static IEnumerable<string> GetGitCandidates()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        return
        [
            Path.Combine(pf, "Git", "cmd", "git.exe"),
            Path.Combine(pf, "Git", "bin", "git.exe"),
            Path.Combine(pf86, "Git", "cmd", "git.exe")
        ];
    }

    internal static string? FindOnPath(string exeName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, exeName);
                if (File.Exists(candidate))
                {
                    var info = new FileInfo(candidate);
                    if (info.Length > 0)
                    {
                        return candidate;
                    }
                }
            }
            catch
            {
                // Ignore invalid PATH segments
            }
        }

        return null;
    }

    private static string? GetFileVersion(string filePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(filePath);
            return string.IsNullOrWhiteSpace(info.ProductVersion) ? info.FileVersion : info.ProductVersion;
        }
        catch
        {
            return null;
        }
    }
}
