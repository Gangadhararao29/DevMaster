using DevMaster.Core.Models;

namespace DevMaster.Infrastructure.Detection;

public sealed record DiscoveredExecutable(
    string FilePath,
    string Source,
    bool IsFirstOnPath);

/// <summary>
/// Resolves tool executables across PATH and well-known Windows locations while filtering
/// 0-byte Windows Store AppExecutionAlias stubs and diagnosing PATH/registry issues.
/// </summary>
public static class PathResolver
{
    public static IReadOnlyList<string> GetProcessPathEntries()
    {
        var raw = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return raw.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static string? ExpandLocationTemplate(string template)
    {
        if (string.IsNullOrWhiteSpace(template)) return null;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var expanded = template
            .Replace("{UserProfile}", profile, StringComparison.OrdinalIgnoreCase)
            .Replace("{Home}", profile, StringComparison.OrdinalIgnoreCase)
            .Replace("{LocalAppData}", localAppData, StringComparison.OrdinalIgnoreCase)
            .Replace("{AppData}", appData, StringComparison.OrdinalIgnoreCase)
            .Replace("{ProgramFiles}", pf, StringComparison.OrdinalIgnoreCase)
            .Replace("{ProgramFilesX86}", string.IsNullOrWhiteSpace(pf86) ? pf : pf86, StringComparison.OrdinalIgnoreCase)
            .Replace("{NvmHome}", Environment.GetEnvironmentVariable("NVM_HOME") ?? Path.Combine(appData, "nvm"), StringComparison.OrdinalIgnoreCase)
            .Replace("{NvmSymlink}", Environment.GetEnvironmentVariable("NVM_SYMLINK") ?? @"C:\Program Files\nodejs", StringComparison.OrdinalIgnoreCase);

        return expanded;
    }

    public static bool IsWindowsStoreAliasStub(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        if (!filePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) return false;

        try
        {
            var info = new FileInfo(filePath);
            return info.Exists && info.Length == 0;
        }
        catch
        {
            return false;
        }
    }

    public static string? InferVersionManager(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        var norm = filePath.Replace('\\', '/').ToLowerInvariant();
        if (norm.Contains("/.nvm/")) return "nvm";
        if (norm.Contains("/nvm/")) return "nvm-windows";
        if (norm.Contains("/fnm")) return "fnm";
        if (norm.Contains("/volta/")) return "volta";
        if (norm.Contains("/.pyenv/")) return "pyenv";
        if (norm.Contains("/mise/")) return "mise";
        if (norm.Contains("/asdf/")) return "asdf";
        return null;
    }

    public static string InferInstallSource(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return "Unknown";
        var vm = InferVersionManager(filePath);
        if (vm is not null) return vm;

        var norm = filePath.Replace('\\', '/').ToLowerInvariant();
        if (norm.Contains("/winget/")) return "WinGet";
        if (norm.Contains("/scoop/")) return "Scoop";
        if (norm.Contains("/chocolatey/")) return "Chocolatey";
        if (norm.Contains("/windowsapps/")) return "Microsoft Store / AppInstaller";
        if (norm.Contains("/program files")) return "System Installer";
        if (norm.Contains("/appdata/")) return "User Installer";
        return "PATH";
    }

    public static (IReadOnlyList<DiscoveredExecutable> Discovered, IReadOnlyList<string> StoreStubsFound) FindExecutables(
        ToolDefinition def,
        string? overridePath = null)
    {
        var found = new List<DiscoveredExecutable>();
        var stubs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath) && !IsWindowsStoreAliasStub(overridePath))
        {
            var full = Path.GetFullPath(overridePath);
            if (seen.Add(full))
            {
                found.Add(new DiscoveredExecutable(full, "override", true));
            }
        }

        var pathEntries = GetProcessPathEntries();
        var firstOnPathAssigned = false;

        foreach (var dir in pathEntries)
        {
            foreach (var exeName in def.Executables)
            {
                try
                {
                    var candidate = Path.Combine(dir, exeName);
                    if (!File.Exists(candidate)) continue;
                    if (IsWindowsStoreAliasStub(candidate))
                    {
                        stubs.Add(candidate);
                        continue;
                    }

                    var full = Path.GetFullPath(candidate);
                    if (seen.Add(full))
                    {
                        found.Add(new DiscoveredExecutable(full, "path", !firstOnPathAssigned));
                        firstOnPathAssigned = true;
                    }
                }
                catch
                {
                    // Skip malformed PATH entries
                }
            }
        }

        foreach (var template in def.KnownInstallLocations)
        {
            var expanded = ExpandLocationTemplate(template);
            if (string.IsNullOrWhiteSpace(expanded) || expanded.Contains('*')) continue;

            try
            {
                if (File.Exists(expanded) && !IsWindowsStoreAliasStub(expanded))
                {
                    var full = Path.GetFullPath(expanded);
                    if (seen.Add(full))
                    {
                        found.Add(new DiscoveredExecutable(full, "known-location", false));
                    }
                }
            }
            catch
            {
                // Ignore inaccessible candidate
            }
        }

        return (found, stubs.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    public static IReadOnlyList<string> FindBrokenPathEntries()
    {
        var broken = new List<string>();
        foreach (var entry in GetProcessPathEntries())
        {
            try
            {
                if (!Directory.Exists(entry))
                {
                    broken.Add(entry);
                }
            }
            catch
            {
                broken.Add(entry);
            }
        }
        return broken.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IReadOnlyList<PathDiagnosticFinding> DiagnosePaths(
        IReadOnlyList<DetectionResult> detections,
        IReadOnlyList<string>? userPathEntries = null,
        IReadOnlyList<string>? machinePathEntries = null)
    {
        var findings = new List<PathDiagnosticFinding>();

        foreach (var d in detections)
        {
            if (d.Status == DetectionStatus.Conflict || (d.PathResolution?.ShadowedPaths.Count ?? 0) > 0)
            {
                findings.Add(new PathDiagnosticFinding(
                    Severity: "warning",
                    Code: "multiple-versions",
                    ToolId: d.ToolId,
                    Message: $"{d.DisplayName} has multiple installations ({d.Versions.Count}) or shadowed executables on PATH."));
            }

            if (d.Status == DetectionStatus.Installed && string.IsNullOrWhiteSpace(d.ActivePath) && d.Versions.Count > 0)
            {
                findings.Add(new PathDiagnosticFinding(
                    Severity: "warning",
                    Code: "off-path",
                    ToolId: d.ToolId,
                    Message: $"{d.DisplayName} is installed at '{d.InstallPaths.FirstOrDefault()}' but is not active on PATH."));
            }

            if (d.Status == DetectionStatus.Unhealthy)
            {
                findings.Add(new PathDiagnosticFinding(
                    Severity: "error",
                    Code: "unhealthy-tool",
                    ToolId: d.ToolId,
                    Message: d.Warnings.FirstOrDefault() ?? $"{d.DisplayName} installation is unhealthy."));
            }
        }

        foreach (var broken in FindBrokenPathEntries().Take(5))
        {
            findings.Add(new PathDiagnosticFinding(
                Severity: "info",
                Code: "broken-path-entry",
                ToolId: "system",
                Message: $"PATH contains missing directory '{broken}'."));
        }

        if (userPathEntries is not null && machinePathEntries is not null)
        {
            var processSet = new HashSet<string>(GetProcessPathEntries().Select(p => p.TrimEnd('\\')), StringComparer.OrdinalIgnoreCase);
            foreach (var regEntry in userPathEntries.Concat(machinePathEntries))
            {
                var trimmed = regEntry.TrimEnd('\\');
                if (!string.IsNullOrWhiteSpace(trimmed) && !processSet.Contains(trimmed) && Directory.Exists(trimmed))
                {
                    findings.Add(new PathDiagnosticFinding(
                        Severity: "info",
                        Code: "registry-drift",
                        ToolId: "system",
                        Message: $"Registry PATH contains '{trimmed}' not yet loaded in current process PATH."));
                }
            }
        }

        return findings;
    }
}
