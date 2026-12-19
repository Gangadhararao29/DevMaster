using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.WinGet;

namespace DevMaster.Infrastructure.Detection;

/// <summary>
/// Scans installed SDKs, runtimes, package managers, IDEs, and CLI tools with 30s TTL caching,
/// parallel process probes, Store-stub filtering, and SQLite override integration.
/// </summary>
public sealed partial class ToolScanner : IToolScanner
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);

    private readonly IToolCatalogue _catalogue;
    private readonly IDevMasterStore _store;
    private readonly IEnvironmentHealthService _healthService;
    private readonly IVersionFeedService _feedService;
    private readonly SemaphoreSlim _cacheLock = new(1, 1);
    private SystemScanBundle? _cachedBundle;
    private DateTimeOffset _cacheTimestamp;

    public ToolScanner(
        IToolCatalogue catalogue,
        IDevMasterStore store,
        IEnvironmentHealthService healthService,
        IVersionFeedService feedService)
    {
        _catalogue = catalogue;
        _store = store;
        _healthService = healthService;
        _feedService = feedService;
    }

    public async Task<SystemScanBundle> ScanAllAsync(
        bool forceRefresh = false,
        bool offline = false,
        CancellationToken cancellationToken = default)
    {
        await _cacheLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh &&
                _cachedBundle is not null &&
                DateTimeOffset.UtcNow - _cacheTimestamp < CacheTtl)
            {
                return _cachedBundle with { FromCache = true };
            }

            var overrides = await _store.GetToolPathOverridesAsync(cancellationToken).ConfigureAwait(false);
            var defs = _catalogue.GetAllTools();

            var tasks = defs.Select(def => DetectSingleToolAsync(def, overrides.GetValueOrDefault(def.Id), cancellationToken));
            var results = (await Task.WhenAll(tasks).ConfigureAwait(false)).ToList();

            var regSnapshot = WindowsRegistryReader.ReadPathSnapshot();
            var pathFindings = DiagnosePaths(results, regSnapshot.UserPathEntries, regSnapshot.MachinePathEntries);
            var health = await _healthService.EvaluateAsync(results, pathFindings, cancellationToken).ConfigureAwait(false);

            VersionFeedSnapshot? feeds = null;
            try
            {
                feeds = await _feedService.GetFeedsAsync(forceRefresh, offline, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Feeds are non-fatal for tool scan
            }

            var nowStr = DateTimeOffset.UtcNow.ToString("O");
            var bundle = new SystemScanBundle(nowStr, results, pathFindings, health, feeds, FromCache: false);

            await _store.SaveToolDetectionsAsync(results, nowStr, cancellationToken).ConfigureAwait(false);
            _cachedBundle = bundle;
            _cacheTimestamp = DateTimeOffset.UtcNow;

            return bundle;
        }
        finally
        {
            _cacheLock.Release();
        }
    }

    public async Task<DetectionResult?> ScanToolAsync(string toolId, CancellationToken cancellationToken = default)
    {
        var def = _catalogue.FindById(toolId);
        if (def is null) return null;

        var overrides = await _store.GetToolPathOverridesAsync(cancellationToken).ConfigureAwait(false);
        var result = await DetectSingleToolAsync(def, overrides.GetValueOrDefault(def.Id), cancellationToken).ConfigureAwait(false);

        // Invalidate bundle cache so subsequent full scan sees updated state
        _cachedBundle = null;
        return result;
    }

    public IReadOnlyList<PathDiagnosticFinding> DiagnosePaths(
        IReadOnlyList<DetectionResult> detections,
        IReadOnlyList<string>? userPathEntries = null,
        IReadOnlyList<string>? machinePathEntries = null) =>
        PathResolver.DiagnosePaths(detections, userPathEntries, machinePathEntries);

    private static Task<DetectionResult> DetectSingleToolAsync(
        ToolDefinition def,
        string? overridePath,
        CancellationToken ct)
    {
        if (def.Id.Equals("winget", StringComparison.OrdinalIgnoreCase))
        {
            return DetectWinGetAsync(def, overridePath, ct);
        }

        if (def.Id.Equals("vs", StringComparison.OrdinalIgnoreCase))
        {
            return DetectVisualStudioAsync(def, overridePath, ct);
        }

        return def.DetectorKind switch
        {
            DetectorKind.DotNet => DetectDotNetAsync(def, overridePath, ct),
            DetectorKind.NodeJs => DetectNodeAsync(def, overridePath, ct),
            _ => DetectGenericAsync(def, overridePath, ct)
        };
    }

    private static async Task<DetectionResult> DetectWinGetAsync(
        ToolDefinition def,
        string? overridePath,
        CancellationToken ct)
    {
        var info = await WinGetLocator.InspectAsync(overridePath, ct).ConfigureAwait(false);
        var warnings = new List<string>();
        var versions = new List<DetectedVersion>();
        var installPaths = new List<string>();

        if (!string.IsNullOrWhiteSpace(info.ExecutablePath))
        {
            installPaths.Add(info.ExecutablePath);
        }

        if (info.State == WinGetState.Working && !string.IsNullOrWhiteSpace(info.ExecutablePath))
        {
            var ver = info.Version ?? "unknown";
            versions.Add(new DetectedVersion(
                Version: ver,
                Path: info.ExecutablePath,
                IsActive: true,
                Kind: DetectedVersionKind.Cli,
                Source: "WinGetLocator",
                InstallSource: info.AppInstallerPackageInfo is not null ? "Microsoft.DesktopAppInstaller" : PathResolver.InferInstallSource(info.ExecutablePath),
                Architecture: RuntimeInformation.OSArchitecture.ToString()));

            var onPath = PathResolver.GetProcessPathEntries()
                .Any(p => info.ExecutablePath.StartsWith(p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

            return new DetectionResult(
                ToolId: def.Id,
                DisplayName: def.DisplayName,
                Status: DetectionStatus.Installed,
                Versions: versions,
                ActiveVersion: ver,
                ActivePath: info.ExecutablePath,
                DetectionMethod: info.HasWinGetClientModule ? "WinGetLocator + Microsoft.WinGet.Client" : "WinGetLocator",
                Warnings: warnings,
                InstallPaths: installPaths,
                InstallSource: info.AppInstallerPackageInfo is not null ? "App Installer" : PathResolver.InferInstallSource(info.ExecutablePath),
                Architecture: RuntimeInformation.OSArchitecture.ToString(),
                RuntimeHealth: RuntimeHealthState.Healthy,
                PathResolution: new PathResolutionSummary(onPath, info.ExecutablePath, []),
                Category: def.Category,
                OverridePath: overridePath);
        }

        if (info.State is WinGetState.Inaccessible or WinGetState.Broken)
        {
            warnings.Add(info.Summary);
            return new DetectionResult(
                ToolId: def.Id,
                DisplayName: def.DisplayName,
                Status: DetectionStatus.Unhealthy,
                Versions: versions,
                ActiveVersion: null,
                ActivePath: info.ExecutablePath,
                DetectionMethod: "WinGetLocator",
                Warnings: warnings,
                InstallPaths: installPaths,
                Architecture: RuntimeInformation.OSArchitecture.ToString(),
                RuntimeHealth: RuntimeHealthState.Unhealthy,
                PathResolution: new PathResolutionSummary(false, info.ExecutablePath, []),
                Category: def.Category,
                OverridePath: overridePath);
        }

        warnings.Add(info.Summary);
        return new DetectionResult(
            ToolId: def.Id,
            DisplayName: def.DisplayName,
            Status: DetectionStatus.Missing,
            Versions: [],
            ActiveVersion: null,
            ActivePath: null,
            DetectionMethod: "WinGetLocator",
            Warnings: warnings,
            InstallPaths: [],
            RuntimeHealth: RuntimeHealthState.Unknown,
            Category: def.Category,
            OverridePath: overridePath);
    }

    private static async Task<DetectionResult> DetectDotNetAsync(ToolDefinition def, string? overridePath, CancellationToken ct)
    {
        var (executables, stubs) = PathResolver.FindExecutables(def, overridePath);
        if (executables.Count == 0)
        {
            return MissingResult(def, overridePath, stubs);
        }

        var primary = executables[0];
        var warnings = new List<string>();
        var versions = new List<DetectedVersion>();

        var sdksProbe = await RunProbeAsync(primary.FilePath, ["--list-sdks"], ct).ConfigureAwait(false);
        var activeVerProbe = await RunProbeAsync(primary.FilePath, ["--version"], ct).ConfigureAwait(false);
        var activeVer = activeVerProbe.Succeeded ? SemverMatcher.ExtractFirstVersion(activeVerProbe.Stdout) : null;

        if (sdksProbe.Succeeded)
        {
            foreach (var line in sdksProbe.Stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = line.IndexOf('[');
                if (idx <= 0) continue;
                var ver = line[..idx].Trim();
                var sdkBase = line[(idx + 1)..].Trim().TrimEnd(']');
                versions.Add(new DetectedVersion(
                    Version: ver,
                    Path: Path.Combine(sdkBase, ver),
                    IsActive: string.Equals(ver, activeVer, StringComparison.OrdinalIgnoreCase),
                    Kind: DetectedVersionKind.Sdk,
                    InstallSource: PathResolver.InferInstallSource(primary.FilePath),
                    Architecture: RuntimeInformation.OSArchitecture.ToString()));
            }
        }

        var runtimesProbe = await RunProbeAsync(primary.FilePath, ["--list-runtimes"], ct).ConfigureAwait(false);
        if (runtimesProbe.Succeeded)
        {
            foreach (var line in runtimesProbe.Stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                versions.Add(new DetectedVersion(
                    Version: parts[1].Trim(),
                    Path: primary.FilePath,
                    IsActive: true,
                    Kind: DetectedVersionKind.Runtime,
                    RuntimeName: parts[0].Trim()));
            }
        }

        var status = versions.Count > 0 || activeVer is not null ? DetectionStatus.Installed : DetectionStatus.Unknown;
        return new DetectionResult(
            ToolId: def.Id,
            DisplayName: def.DisplayName,
            Status: status,
            Versions: versions,
            ActiveVersion: activeVer ?? versions.FirstOrDefault(v => v.Kind == DetectedVersionKind.Sdk)?.Version,
            ActivePath: primary.FilePath,
            DetectionMethod: "DotNetCliProbe",
            Warnings: warnings,
            InstallPaths: executables.Select(e => e.FilePath).ToList(),
            InstallSource: PathResolver.InferInstallSource(primary.FilePath),
            Architecture: RuntimeInformation.OSArchitecture.ToString(),
            RuntimeHealth: status == DetectionStatus.Installed ? RuntimeHealthState.Healthy : RuntimeHealthState.Unknown,
            PathResolution: new PathResolutionSummary(primary.IsFirstOnPath || primary.Source == "path", primary.FilePath, executables.Skip(1).Select(e => e.FilePath).ToList()),
            Category: def.Category,
            OverridePath: overridePath);
    }

    private static async Task<DetectionResult> DetectNodeAsync(ToolDefinition def, string? overridePath, CancellationToken ct)
    {
        var (executables, stubs) = PathResolver.FindExecutables(def, overridePath);
        var versions = new List<DetectedVersion>();
        var warnings = new List<string>();
        string? activeVer = null;
        string? activePath = executables.FirstOrDefault()?.FilePath;

        if (activePath is not null)
        {
            var probe = await RunProbeAsync(activePath, ["--version"], ct).ConfigureAwait(false);
            if (probe.Succeeded)
            {
                activeVer = SemverMatcher.ExtractFirstVersion(probe.Stdout);
                if (activeVer is not null)
                {
                    versions.Add(new DetectedVersion(
                        Version: activeVer,
                        Path: activePath,
                        IsActive: true,
                        Kind: DetectedVersionKind.Runtime,
                        VersionManager: PathResolver.InferVersionManager(activePath),
                        InstallSource: PathResolver.InferInstallSource(activePath),
                        Architecture: RuntimeInformation.OSArchitecture.ToString()));
                }
            }
        }

        // Also scan nvm-windows directory for inactive Node installations
        var nvmHome = Environment.GetEnvironmentVariable("NVM_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nvm");
        if (Directory.Exists(nvmHome))
        {
            foreach (var dir in Directory.EnumerateDirectories(nvmHome))
            {
                var nodeExe = Path.Combine(dir, "node.exe");
                if (!File.Exists(nodeExe)) continue;
                var dirVer = SemverMatcher.ExtractFirstVersion(Path.GetFileName(dir));
                if (dirVer is not null && versions.All(v => !string.Equals(v.Version, dirVer, StringComparison.OrdinalIgnoreCase)))
                {
                    versions.Add(new DetectedVersion(
                        Version: dirVer,
                        Path: nodeExe,
                        IsActive: false,
                        Kind: DetectedVersionKind.Runtime,
                        VersionManager: "nvm-windows",
                        InstallSource: "nvm-windows"));
                }
            }
        }

        if (executables.Count == 0 && versions.Count == 0)
        {
            return MissingResult(def, overridePath, stubs);
        }

        var status = versions.Count > 1 && executables.Count > 1 ? DetectionStatus.Conflict : DetectionStatus.Installed;
        return new DetectionResult(
            ToolId: def.Id,
            DisplayName: def.DisplayName,
            Status: status,
            Versions: versions,
            ActiveVersion: activeVer ?? versions.FirstOrDefault()?.Version,
            ActivePath: activePath,
            DetectionMethod: "NodeDetector",
            Warnings: warnings,
            InstallPaths: executables.Select(e => e.FilePath).ToList(),
            VersionManager: PathResolver.InferVersionManager(activePath),
            InstallSource: PathResolver.InferInstallSource(activePath),
            Architecture: RuntimeInformation.OSArchitecture.ToString(),
            RuntimeHealth: RuntimeHealthState.Healthy,
            PathResolution: new PathResolutionSummary(executables.Any(e => e.Source == "path"), activePath, executables.Skip(1).Select(e => e.FilePath).ToList()),
            Category: def.Category,
            OverridePath: overridePath);
    }

    private static async Task<DetectionResult> DetectGenericAsync(ToolDefinition def, string? overridePath, CancellationToken ct)
    {
        var (executables, stubs) = PathResolver.FindExecutables(def, overridePath);
        if (executables.Count == 0)
        {
            return MissingResult(def, overridePath, stubs);
        }

        var primary = executables[0];
        var warnings = new List<string>();
        string? version = null;
        var status = DetectionStatus.Installed;
        var runtimeHealth = RuntimeHealthState.Healthy;

        if (def.VersionArgs.Count > 0)
        {
            var probe = await RunProbeAsync(primary.FilePath, def.VersionArgs, ct).ConfigureAwait(false);
            var combined = $"{probe.Stdout}\n{probe.Stderr}".Trim();

            if (!string.IsNullOrWhiteSpace(def.StoreAliasErrorPattern) &&
                combined.Contains(def.StoreAliasErrorPattern, StringComparison.OrdinalIgnoreCase))
            {
                status = DetectionStatus.Unhealthy;
                runtimeHealth = RuntimeHealthState.Unhealthy;
                warnings.Add($"'{primary.FilePath}' points to a Microsoft Store alias instead of a real {def.DisplayName} installation.");
            }
            else if (probe.Succeeded)
            {
                if (!string.IsNullOrWhiteSpace(def.ParsePattern))
                {
                    var match = Regex.Match(combined, def.ParsePattern, RegexOptions.Multiline);
                    version = match.Success && match.Groups.Count > 1 ? match.Groups[1].Value : SemverMatcher.ExtractFirstVersion(combined);
                }
                else
                {
                    version = SemverMatcher.ExtractFirstVersion(combined);
                }
            }
            else
            {
                runtimeHealth = RuntimeHealthState.Degraded;
                warnings.Add($"Version probe returned exit code {probe.ExitCode}.");
            }
        }
        else
        {
            try
            {
                var fvi = FileVersionInfo.GetVersionInfo(primary.FilePath);
                version = SemverMatcher.ExtractFirstVersion(fvi.ProductVersion) ?? SemverMatcher.ExtractFirstVersion(fvi.FileVersion);
            }
            catch
            {
                // Keep null version
            }
        }

        var versions = new List<DetectedVersion>();
        if (!string.IsNullOrWhiteSpace(version))
        {
            versions.Add(new DetectedVersion(
                Version: version,
                Path: primary.FilePath,
                IsActive: true,
                Kind: DetectedVersionKind.Cli,
                VersionManager: PathResolver.InferVersionManager(primary.FilePath),
                InstallSource: PathResolver.InferInstallSource(primary.FilePath)));
        }

        if (executables.Count > 1 && status == DetectionStatus.Installed)
        {
            status = DetectionStatus.Conflict;
        }

        return new DetectionResult(
            ToolId: def.Id,
            DisplayName: def.DisplayName,
            Status: status,
            Versions: versions,
            ActiveVersion: version,
            ActivePath: primary.FilePath,
            DetectionMethod: "GenericProbe",
            Warnings: warnings,
            InstallPaths: executables.Select(e => e.FilePath).ToList(),
            VersionManager: PathResolver.InferVersionManager(primary.FilePath),
            InstallSource: PathResolver.InferInstallSource(primary.FilePath),
            Architecture: RuntimeInformation.OSArchitecture.ToString(),
            RuntimeHealth: runtimeHealth,
            PathResolution: new PathResolutionSummary(executables.Any(e => e.Source is "path" or "override"), primary.FilePath, executables.Skip(1).Select(e => e.FilePath).ToList()),
            Category: def.Category,
            OverridePath: overridePath);
    }

    private static async Task<DetectionResult> DetectVisualStudioAsync(
        ToolDefinition def,
        string? overridePath,
        CancellationToken ct)
    {
        string? devenvPath = null;
        string detectionMethod = "vswhere";

        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            if (File.Exists(overridePath))
            {
                devenvPath = overridePath;
                detectionMethod = "UserOverride";
            }
            else
            {
                return MissingResult(def, overridePath, []);
            }
        }

        if (devenvPath is null)
        {
            var vswhere = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Microsoft Visual Studio",
                "Installer",
                "vswhere.exe");

            if (File.Exists(vswhere))
            {
                var probe = await RunProbeAsync(vswhere, ["-latest", "-products", "*", "-property", "productPath"], ct)
                    .ConfigureAwait(false);
                if (probe.Succeeded)
                {
                    var candidate = probe.Stdout
                        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                        .Select(l => l.Trim())
                        .FirstOrDefault(File.Exists);
                    if (!string.IsNullOrWhiteSpace(candidate))
                    {
                        devenvPath = candidate;
                        detectionMethod = "vswhere";
                    }
                }
            }
        }

        if (devenvPath is null)
        {
            var (executables, stubs) = PathResolver.FindExecutables(def, overridePath);
            if (executables.Count > 0)
            {
                devenvPath = executables[0].FilePath;
                detectionMethod = "PathAndLocationProbe";
            }
            else
            {
                string[] years = ["2022", "2026", "2019", "18", "17"];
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
                                devenvPath = candidate;
                                detectionMethod = "DiskProbe";
                                break;
                            }
                        }
                        if (devenvPath is not null) break;
                    }
                    if (devenvPath is not null) break;
                }

                if (devenvPath is null)
                {
                    return MissingResult(def, overridePath, stubs);
                }
            }
        }

        string? version = null;
        try
        {
            var fvi = FileVersionInfo.GetVersionInfo(devenvPath);
            version = SemverMatcher.ExtractFirstVersion(fvi.ProductVersion)
                ?? SemverMatcher.ExtractFirstVersion(fvi.FileVersion);
        }
        catch
        {
            // Version extraction is best-effort
        }

        var versions = new List<DetectedVersion>();
        if (!string.IsNullOrWhiteSpace(version))
        {
            versions.Add(new DetectedVersion(
                Version: version,
                Path: devenvPath,
                IsActive: true,
                Kind: DetectedVersionKind.Cli,
                Source: detectionMethod,
                InstallSource: "Visual Studio Installer",
                Architecture: RuntimeInformation.OSArchitecture.ToString()));
        }

        var onPath = PathResolver.GetProcessPathEntries()
            .Any(p => devenvPath.StartsWith(p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

        return new DetectionResult(
            ToolId: def.Id,
            DisplayName: def.DisplayName,
            Status: DetectionStatus.Installed,
            Versions: versions,
            ActiveVersion: version ?? "Installed",
            ActivePath: devenvPath,
            DetectionMethod: detectionMethod,
            Warnings: [],
            InstallPaths: [devenvPath],
            InstallSource: "Visual Studio Installer",
            Architecture: RuntimeInformation.OSArchitecture.ToString(),
            RuntimeHealth: RuntimeHealthState.Healthy,
            PathResolution: new PathResolutionSummary(onPath, devenvPath, []),
            Category: def.Category,
            OverridePath: overridePath);
    }

    private static DetectionResult MissingResult(ToolDefinition def, string? overridePath, IReadOnlyList<string> stubs)
    {
        var warnings = new List<string>();
        var status = DetectionStatus.Missing;
        if (stubs.Count > 0)
        {
            status = DetectionStatus.Unhealthy;
            warnings.Add($"Only a 0-byte Windows Store AppExecutionAlias stub was found at '{stubs[0]}'.");
        }
        else if (!string.IsNullOrWhiteSpace(overridePath) && !File.Exists(overridePath))
        {
            status = DetectionStatus.Unhealthy;
            warnings.Add($"Configured override path '{overridePath}' does not exist.");
        }

        return new DetectionResult(
            ToolId: def.Id,
            DisplayName: def.DisplayName,
            Status: status,
            Versions: [],
            ActiveVersion: null,
            ActivePath: null,
            DetectionMethod: "PathAndLocationProbe",
            Warnings: warnings,
            InstallPaths: [],
            Category: def.Category,
            OverridePath: overridePath);
    }

    private static async Task<(bool Succeeded, int ExitCode, string Stdout, string Stderr)> RunProbeAsync(
        string executablePath,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null) return (false, -1, string.Empty, "Failed to start probe.");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));

            var outTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            return (proc.ExitCode == 0, proc.ExitCode, await outTask.ConfigureAwait(false), await errTask.ConfigureAwait(false));
        }
        catch
        {
            return (false, -1, string.Empty, string.Empty);
        }
    }
}
