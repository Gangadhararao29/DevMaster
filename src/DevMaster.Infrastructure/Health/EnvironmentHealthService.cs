using System.Diagnostics;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Infrastructure.Detection;

namespace DevMaster.Infrastructure.Health;

/// <summary>
/// Evaluates 5 core workstation health checks: PATH config, executable conflicts,
/// runtime health, Docker daemon state, and Registry vs live PATH drift.
/// </summary>
public sealed class EnvironmentHealthService : IEnvironmentHealthService
{
    public async Task<EnvironmentHealthReport> EvaluateAsync(
        IReadOnlyList<DetectionResult> detections,
        IReadOnlyList<PathDiagnosticFinding> pathFindings,
        CancellationToken cancellationToken = default)
    {
        var checks = new List<HealthCheckItem>();

        // 1. PATH Configuration
        var pathIssues = PathResolver.InspectPathEntries().ToList();
        var driftFindings = pathFindings.Where(f => f.Code == "registry-drift").ToList();
        foreach (var drift in driftFindings)
        {
            var location = ExtractQuotedPath(drift.Message) ?? drift.Message;
            pathIssues.Add(new HealthDiagnosticDetail(
                IssueType: "Registry PATH drift",
                Location: location,
                AffectedTool: PathResolver.InferAffectedToolFromPath(location) ?? "System PATH",
                Explanation: "This directory is saved in Windows Registry PATH but is not loaded in the current process PATH (often because a tool was installed after DevMaster started).",
                RecommendedAction: "Restart DevMaster or click 'Refresh PATH / Rescan' to reload environment variables."));
        }

        var missingOrInvalidCount = pathIssues.Count(i => i.IssueType is "Missing directory" or "Invalid PATH entry" or "Inaccessible directory");
        var duplicateCount = pathIssues.Count(i => i.IssueType == "Duplicate PATH entry");
        var driftCount = driftFindings.Count;

        if (pathIssues.Count > 0)
        {
            var parts = new List<string>();
            if (missingOrInvalidCount > 0) parts.Add($"{missingOrInvalidCount} missing/invalid/inaccessible");
            if (duplicateCount > 0) parts.Add($"{duplicateCount} duplicate");
            if (driftCount > 0) parts.Add($"{driftCount} unrefreshed registry");

            checks.Add(new HealthCheckItem(
                "health-path-config",
                "path",
                "PATH Configuration",
                HealthState.Degraded,
                $"{string.Join(", ", parts)} PATH {(pathIssues.Count == 1 ? "entry" : "entries")} detected.",
                string.Join(" | ", pathIssues.Take(5).Select(i => $"{i.IssueType}: {i.Location}")),
                DiagnosticDetails: pathIssues));
        }
        else
        {
            checks.Add(new HealthCheckItem(
                "health-path-config",
                "path",
                "PATH Configuration",
                HealthState.Healthy,
                $"{PathResolver.GetProcessPathEntries().Count} PATH entries verified."));
        }

        // 2. Executable conflicts & off-PATH installs
        var conflicts = detections.Where(d => d.Status == DetectionStatus.Conflict).ToList();
        var offPath = detections.Where(d => d.Status == DetectionStatus.Installed && string.IsNullOrWhiteSpace(d.ActivePath) && d.Versions.Count > 0).ToList();
        var resolutionDetails = new List<HealthDiagnosticDetail>();
        foreach (var c in conflicts)
        {
            var shadowed = c.PathResolution?.ShadowedPaths ?? [];
            var location = !string.IsNullOrWhiteSpace(c.ActivePath)
                ? $"{c.ActivePath}{(shadowed.Count > 0 ? $" (shadows: {string.Join(", ", shadowed)})" : string.Empty)}"
                : string.Join(", ", c.InstallPaths);
            resolutionDetails.Add(new HealthDiagnosticDetail(
                IssueType: "Shadowed / multiple executables",
                Location: location,
                AffectedTool: c.DisplayName,
                Explanation: $"Multiple executables for {c.DisplayName} were found on PATH; Windows runs the first match, which can cause unexpected versions in builds or terminals.",
                RecommendedAction: "Remove the unwanted installation, reorder PATH, or configure an explicit Tool Override in Settings.",
                ToolId: c.ToolId));
        }
        foreach (var o in offPath)
        {
            resolutionDetails.Add(new HealthDiagnosticDetail(
                IssueType: "Installed off PATH",
                Location: o.InstallPaths.FirstOrDefault() ?? "Unknown location",
                AffectedTool: o.DisplayName,
                Explanation: $"{o.DisplayName} was found in a known install directory, but its folder is not on the active PATH.",
                RecommendedAction: "Add the tool's bin directory to PATH in Environment Variables or set a Tool Override.",
                ToolId: o.ToolId));
        }

        checks.Add(resolutionDetails.Count > 0
            ? new HealthCheckItem(
                "health-exec-resolution",
                "resolution",
                "Executable Resolution",
                HealthState.Degraded,
                $"{conflicts.Count} shadowed tool(s), {offPath.Count} off-PATH installation(s).",
                string.Join(", ", resolutionDetails.Select(d => d.AffectedTool)),
                DiagnosticDetails: resolutionDetails)
            : new HealthCheckItem(
                "health-exec-resolution",
                "resolution",
                "Executable Resolution",
                HealthState.Healthy,
                "All detected tools resolve cleanly without PATH shadowing."));

        // 3. Unhealthy stubs / corrupted installs
        var unhealthy = detections.Where(d => d.Status == DetectionStatus.Unhealthy).ToList();
        var integrityDetails = new List<HealthDiagnosticDetail>();
        foreach (var u in unhealthy)
        {
            var stubLoc = u.PathResolution?.ResolvedPath
                ?? u.ActivePath
                ?? u.InstallPaths.FirstOrDefault()
                ?? "WindowsApps AppExecutionAlias";
            var warning = u.Warnings.FirstOrDefault() ?? $"{u.DisplayName} executable failed validation or resolved to a 0-byte Windows Store alias stub.";
            integrityDetails.Add(new HealthDiagnosticDetail(
                IssueType: "Broken installation / Store stub",
                Location: stubLoc,
                AffectedTool: u.DisplayName,
                Explanation: warning,
                RecommendedAction: $"Install {u.DisplayName} via Setup Assistant or disable its App Execution Alias in Windows Settings.",
                ToolId: u.ToolId));
        }

        checks.Add(unhealthy.Count > 0
            ? new HealthCheckItem(
                "health-runtime-integrity",
                "integrity",
                "Runtime Integrity & Store Alias Stubs",
                HealthState.Unhealthy,
                $"{unhealthy.Count} tool(s) require repair (e.g. Store alias stub or broken override).",
                string.Join(" | ", unhealthy.SelectMany(u => u.Warnings)),
                DiagnosticDetails: integrityDetails)
            : new HealthCheckItem(
                "health-runtime-integrity",
                "integrity",
                "Runtime Integrity & Store Alias Stubs",
                HealthState.Healthy,
                "No broken stubs or unhealthy tool installations detected."));

        // 4. Docker Daemon Check (only degraded if docker CLI exists but daemon not running)
        var docker = detections.FirstOrDefault(d => d.ToolId.Equals("docker", StringComparison.OrdinalIgnoreCase));
        if (docker is { Status: DetectionStatus.Installed or DetectionStatus.Conflict } && !string.IsNullOrWhiteSpace(docker.ActivePath))
        {
            var daemonOk = await CheckDockerDaemonAsync(docker.ActivePath!, cancellationToken).ConfigureAwait(false);
            checks.Add(daemonOk
                ? new HealthCheckItem("health-docker-daemon", "service", "Docker Daemon", HealthState.Healthy, "Docker engine is reachable and responding.", ToolId: "docker")
                : new HealthCheckItem(
                    "health-docker-daemon",
                    "service",
                    "Docker Daemon",
                    HealthState.Degraded,
                    "Docker CLI is installed, but the Docker daemon is not running.",
                    docker.ActivePath,
                    ToolId: "docker",
                    DiagnosticDetails:
                    [
                        new HealthDiagnosticDetail(
                            IssueType: "Service not running",
                            Location: docker.ActivePath!,
                            AffectedTool: "Docker",
                            Explanation: "The Docker CLI binary exists and responds, but `docker info` could not reach the Docker Engine daemon.",
                            RecommendedAction: "Start Docker Desktop or the Docker Engine Windows service, then rescan.",
                            ToolId: "docker")
                    ]));
        }
        else
        {
            checks.Add(new HealthCheckItem("health-docker-daemon", "service", "Docker Daemon", HealthState.Healthy, "Docker CLI not required or not installed."));
        }

        // 5. Core Toolchain Presence
        var hasDotNetOrNode = detections.Any(d => d.ToolId is "dotnet" or "node" && d.Status is DetectionStatus.Installed or DetectionStatus.Conflict);
        var hasGit = detections.Any(d => d.ToolId == "git" && d.Status is DetectionStatus.Installed or DetectionStatus.Conflict);
        var baselineDetails = new List<HealthDiagnosticDetail>();
        if (!hasGit)
        {
            baselineDetails.Add(new HealthDiagnosticDetail(
                IssueType: "Missing core tool",
                Location: "git.exe (not found on PATH or standard install directories)",
                AffectedTool: "Git",
                Explanation: "Git is required for repository status, branch detection, and workspace operations in DevMaster.",
                RecommendedAction: "Install Git using Setup Assistant or WinGet (`Git.Git`).",
                ToolId: "git"));
        }
        if (!hasDotNetOrNode)
        {
            baselineDetails.Add(new HealthDiagnosticDetail(
                IssueType: "Missing primary runtime",
                Location: "dotnet.exe / node.exe (not found on PATH or standard install directories)",
                AffectedTool: ".NET SDK / Node.js",
                Explanation: "Neither .NET SDK nor Node.js was detected on this workstation.",
                RecommendedAction: "Install .NET SDK or Node.js LTS via Setup Assistant.",
                ToolId: "dotnet"));
        }

        checks.Add(hasDotNetOrNode && hasGit
            ? new HealthCheckItem("health-core-baseline", "runtime", "Core Workstation Baseline", HealthState.Healthy, "Git and primary SDK/runtime (.NET or Node.js) are available.")
            : new HealthCheckItem(
                "health-core-baseline",
                "runtime",
                "Core Workstation Baseline",
                HealthState.Degraded,
                "Missing Git or primary development runtime (.NET / Node.js).",
                DiagnosticDetails: baselineDetails));

        var overall = checks.Any(c => c.Status == HealthState.Unhealthy)
            ? HealthState.Unhealthy
            : checks.Any(c => c.Status == HealthState.Degraded)
                ? HealthState.Degraded
                : HealthState.Healthy;

        var healthyCount = checks.Count(c => c.Status == HealthState.Healthy);
        return new EnvironmentHealthReport(
            CheckedAt: DateTimeOffset.UtcNow.ToString("O"),
            OverallStatus: overall,
            Summary: $"{healthyCount}/{checks.Count} environment health checks passed ({overall}).",
            Checks: checks);
    }

    private static string? ExtractQuotedPath(string message)
    {
        var first = message.IndexOf('\'');
        if (first < 0) return null;
        var second = message.IndexOf('\'', first + 1);
        return second > first + 1 ? message[(first + 1)..second] : null;
    }

    private static async Task<bool> CheckDockerDaemonAsync(string dockerExe, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = dockerExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("info");
            psi.ArgumentList.Add("--format");
            psi.ArgumentList.Add("{{.ServerVersion}}");

            using var proc = Process.Start(psi);
            if (proc is null) return false;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
