using System.Runtime.InteropServices;
using System.Text;
using DevMaster.Core.Common;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Infrastructure.Diagnostics;

/// <summary>
/// Collects runtime, storage, log tail, and launch-tool diagnostics for Support/Settings.
/// </summary>
public sealed class DiagnosticsService : IDiagnosticsService
{
    private readonly AppPaths _paths;
    private readonly IDevMasterStore _store;
    private readonly ILaunchToolDetector _toolDetector;
    private readonly IRunTracker _runTracker;

    public DiagnosticsService(
        AppPaths paths,
        IDevMasterStore store,
        ILaunchToolDetector toolDetector,
        IRunTracker runTracker)
    {
        _paths = paths;
        _store = store;
        _toolDetector = toolDetector;
        _runTracker = runTracker;
    }

    public async Task<DiagnosticsSummary> GetDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        var projects = await _store.ListProjectsAsync(cancellationToken).ConfigureAwait(false);
        var scans = await _store.ListScanHistoryAsync(limit: 1000, cancellationToken: cancellationToken).ConfigureAwait(false);
        var installs = await _store.ListInstallationHistoryAsync(limit: 1000, cancellationToken: cancellationToken).ConfigureAwait(false);
        var tools = await _toolDetector.DetectToolsAsync(cancellationToken).ConfigureAwait(false);
        var (latestLog, recentLines) = ReadLatestLogTail(_paths.LogsDirectory, maxLines: 50);
        var logFiles = ReadLogFiles(_paths.LogsDirectory);

        return new DiagnosticsSummary(
            AppVersion: DevMasterInfo.Version,
            RuntimeDescription: RuntimeInformation.FrameworkDescription,
            OsDescription: RuntimeInformation.OSDescription,
            DataDirectory: _paths.DataDirectory,
            DatabasePath: _paths.DatabasePath,
            LogsDirectory: _paths.LogsDirectory,
            BackupsDirectory: _paths.BackupsDirectory,
            ProjectCount: projects.Count,
            ScanHistoryCount: scans.Count,
            InstallHistoryCount: installs.Count,
            ActiveRunCount: _runTracker.ActiveRunCount,
            LatestLogFile: latestLog,
            RecentLogLines: recentLines.Select(SensitiveDataRedactor.Redact).ToList(),
            LaunchTools: tools,
            LogFiles: logFiles);
    }

    public async Task<string> FormatDiagnosticsMarkdownAsync(CancellationToken cancellationToken = default)
    {
        var d = await GetDiagnosticsAsync(cancellationToken).ConfigureAwait(false);
        var sb = new StringBuilder();
        sb.AppendLine("# DevMaster Diagnostics");
        sb.AppendLine();
        sb.AppendLine($"- **Version**: {d.AppVersion}");
        sb.AppendLine($"- **Runtime**: {d.RuntimeDescription}");
        sb.AppendLine($"- **OS**: {d.OsDescription}");
        sb.AppendLine($"- **Data Directory**: `{d.DataDirectory}`");
        sb.AppendLine($"- **SQLite Database**: `{d.DatabasePath}`");
        sb.AppendLine($"- **Backups Directory**: `{d.BackupsDirectory}`");
        sb.AppendLine($"- **Logs Directory**: `{d.LogsDirectory}`");
        sb.AppendLine($"- **Projects**: {d.ProjectCount}");
        sb.AppendLine($"- **Scan History Entries**: {d.ScanHistoryCount}");
        sb.AppendLine($"- **Install History Entries**: {d.InstallHistoryCount}");
        sb.AppendLine($"- **Active Runs**: {d.ActiveRunCount}");
        sb.AppendLine();
        sb.AppendLine("## Detected Launch Tools");
        foreach (var tool in d.LaunchTools)
        {
            sb.AppendLine($"- **{tool.DisplayName}** (`{tool.Id}`): {(tool.IsInstalled ? $"Installed ({tool.ResolvedPath})" : "Not found")}");
        }

        if (d.RecentLogLines.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"## Recent Log Tail ({d.LatestLogFile})");
            sb.AppendLine("```text");
            foreach (var line in d.RecentLogLines)
            {
                sb.AppendLine(SensitiveDataRedactor.Redact(line));
            }
            sb.AppendLine("```");
        }
        if (d.LogFiles.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Log Files");
            foreach (var log in d.LogFiles)
            {
                sb.AppendLine($"- `{log.FileName}`: {log.SizeBytes} bytes, {log.LineCount} lines, {log.ErrorCount} errors, {log.WarningCount} warnings, updated {log.LastWriteTime:yyyy-MM-dd HH:mm:ss}");
            }
        }

        return sb.ToString();
    }

    private static (string? LatestLogFile, IReadOnlyList<string> RecentLines) ReadLatestLogTail(string logsDirectory, int maxLines)
    {
        if (!Directory.Exists(logsDirectory))
        {
            return (null, []);
        }

        var latest = Directory.EnumerateFiles(logsDirectory, "devmaster-*.log")
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();

        if (latest is null)
        {
            return (null, []);
        }

        try
        {
            using var stream = new FileStream(latest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            var tail = new Queue<string>(maxLines);
            while (reader.ReadLine() is { } line)
            {
                if (tail.Count == maxLines) tail.Dequeue();
                tail.Enqueue(line);
            }
            return (latest.Name, tail.ToList());
        }
        catch
        {
            return (latest.Name, []);
        }
    }

    private static IReadOnlyList<LogFileInfo> ReadLogFiles(string logsDirectory)
    {
        if (!Directory.Exists(logsDirectory))
        {
            return [];
        }

        var result = new List<LogFileInfo>();
        foreach (var path in Directory.EnumerateFiles(logsDirectory, "devmaster-*.log")
                     .OrderByDescending(p => new FileInfo(p).LastWriteTimeUtc))
        {
            try
            {
                var info = new FileInfo(path);
                var lineCount = 0;
                var trace = 0;
                var debug = 0;
                var information = 0;
                var warning = 0;
                var error = 0;
                var fatal = 0;

                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    lineCount++;
                    if (line.Contains("[TRC]", StringComparison.OrdinalIgnoreCase)) trace++;
                    else if (line.Contains("[DBG]", StringComparison.OrdinalIgnoreCase)) debug++;
                    else if (line.Contains("[INF]", StringComparison.OrdinalIgnoreCase)) information++;
                    else if (line.Contains("[WRN]", StringComparison.OrdinalIgnoreCase)) warning++;
                    else if (line.Contains("[ERR]", StringComparison.OrdinalIgnoreCase)) error++;
                    else if (line.Contains("[FTL]", StringComparison.OrdinalIgnoreCase)) fatal++;
                }

                result.Add(new LogFileInfo(
                    Path.GetFileName(path),
                    path,
                    info.Length,
                    new DateTimeOffset(info.LastWriteTime),
                    lineCount,
                    trace,
                    debug,
                    information,
                    warning,
                    error,
                    fatal));
            }
            catch
            {
                try
                {
                    var info = new FileInfo(path);
                    if (info.Exists)
                    {
                        result.Add(new LogFileInfo(Path.GetFileName(path), path, info.Length,
                            new DateTimeOffset(info.LastWriteTime), 0, 0, 0, 0, 0, 0, 0));
                    }
                }
                catch
                {
                    // The log may have been removed or become inaccessible while diagnostics were reading it.
                }
            }
        }
        return result;
    }
}
