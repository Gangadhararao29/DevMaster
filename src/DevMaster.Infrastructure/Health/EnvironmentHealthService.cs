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
        var brokenEntries = PathResolver.FindBrokenPathEntries();
        var driftCount = pathFindings.Count(f => f.Code == "registry-drift");
        checks.Add(brokenEntries.Count > 0 || driftCount > 0
            ? new HealthCheckItem(
                "health-path-config",
                "path",
                "PATH Configuration",
                HealthState.Degraded,
                $"{brokenEntries.Count} missing PATH directories, {driftCount} unrefreshed registry entries.",
                string.Join(" | ", brokenEntries.Take(5)))
            : new HealthCheckItem(
                "health-path-config",
                "path",
                "PATH Configuration",
                HealthState.Healthy,
                $"{PathResolver.GetProcessPathEntries().Count} PATH entries verified."));

        // 2. Executable conflicts & off-PATH installs
        var conflicts = detections.Where(d => d.Status == DetectionStatus.Conflict).ToList();
        checks.Add(conflicts.Count > 0
            ? new HealthCheckItem(
                "health-exec-resolution",
                "resolution",
                "Executable Resolution",
                HealthState.Degraded,
                $"{conflicts.Count} tool(s) have multiple or shadowed executables on PATH.",
                string.Join(", ", conflicts.Select(c => c.DisplayName)))
            : new HealthCheckItem(
                "health-exec-resolution",
                "resolution",
                "Executable Resolution",
                HealthState.Healthy,
                "All detected tools resolve cleanly without PATH shadowing."));

        // 3. Unhealthy stubs / corrupted installs
        var unhealthy = detections.Where(d => d.Status == DetectionStatus.Unhealthy).ToList();
        checks.Add(unhealthy.Count > 0
            ? new HealthCheckItem(
                "health-runtime-integrity",
                "integrity",
                "Runtime Integrity & Store Alias Stubs",
                HealthState.Unhealthy,
                $"{unhealthy.Count} tool(s) require repair (e.g. Store alias stub or broken override).",
                string.Join(" | ", unhealthy.SelectMany(u => u.Warnings)))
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
                : new HealthCheckItem("health-docker-daemon", "service", "Docker Daemon", HealthState.Degraded, "Docker CLI is installed, but the Docker daemon is not running.", ToolId: "docker"));
        }
        else
        {
            checks.Add(new HealthCheckItem("health-docker-daemon", "service", "Docker Daemon", HealthState.Healthy, "Docker CLI not required or not installed."));
        }

        // 5. Core Toolchain Presence
        var hasDotNetOrNode = detections.Any(d => d.ToolId is "dotnet" or "node" && d.Status is DetectionStatus.Installed or DetectionStatus.Conflict);
        var hasGit = detections.Any(d => d.ToolId == "git" && d.Status is DetectionStatus.Installed or DetectionStatus.Conflict);
        checks.Add(hasDotNetOrNode && hasGit
            ? new HealthCheckItem("health-core-baseline", "runtime", "Core Workstation Baseline", HealthState.Healthy, "Git and primary SDK/runtime (.NET or Node.js) are available.")
            : new HealthCheckItem("health-core-baseline", "runtime", "Core Workstation Baseline", HealthState.Degraded, "Missing Git or primary development runtime (.NET / Node.js)."));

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
