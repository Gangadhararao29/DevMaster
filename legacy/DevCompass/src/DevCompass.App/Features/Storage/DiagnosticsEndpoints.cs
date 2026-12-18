using System.Reflection;
using System.Runtime.InteropServices;
using DevCompass.App.Features.Launch;
using DevCompass.App.Host;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace DevCompass.App.Features.Storage;

public sealed record DiagnosticsSnapshot(
    string AppVersion,
    string Milestone,
    string RuntimeDescription,
    string OsDescription,
    int? Port,
    string DataDirectory,
    string LogsDirectory,
    string BackupsDirectory,
    bool ConfigExists,
    bool ConfigIsCorrupt,
    int? ConfigRevision,
    int ApplicationCount,
    int BackupCount,
    int ActiveRunCount,
    string? LatestLogFile,
    IReadOnlyList<string> RecentLogLines,
    IReadOnlyList<ToolInfo> Tools);

public static class DiagnosticsEndpoints
{
    public static void MapDiagnosticsEndpoints(this WebApplication app)
    {
        app.MapGet("/api/diagnostics", async (
            AppPaths paths,
            StorageService storage,
            ToolDetector toolDetector,
            IRunTracker runTracker,
            IServer server,
            CancellationToken ct) =>
        {
            var version = typeof(Program).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? typeof(Program).Assembly.GetName().Version?.ToString()
                ?? "1.0.0";

            int? port = null;
            var firstAddress = server.Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();
            if (firstAddress is not null && Uri.TryCreate(firstAddress, UriKind.Absolute, out var uri))
            {
                port = uri.Port;
            }

            var configResult = await storage.GetConfigAsync(ct).ConfigureAwait(false);
            var state = await storage.GetStateAsync(ct).ConfigureAwait(false);
            var tools = await toolDetector.DetectAllAsync(state, ct).ConfigureAwait(false);
            var (latestLog, recentLines) = ReadLatestLogTail(paths.LogsDirectory, maxLines: 40);

            return Results.Ok(new DiagnosticsSnapshot(
                AppVersion: version,
                Milestone: "M4",
                RuntimeDescription: RuntimeInformation.FrameworkDescription,
                OsDescription: RuntimeInformation.OSDescription,
                Port: port,
                DataDirectory: paths.DataDirectory,
                LogsDirectory: paths.LogsDirectory,
                BackupsDirectory: paths.BackupsDirectory,
                ConfigExists: File.Exists(paths.ConfigFilePath),
                ConfigIsCorrupt: configResult.IsCorrupt,
                ConfigRevision: configResult.Config?.Revision,
                ApplicationCount: configResult.Config?.Applications.Count ?? 0,
                BackupCount: configResult.Backups.Count,
                ActiveRunCount: runTracker.ActiveRunCount,
                LatestLogFile: latestLog,
                RecentLogLines: recentLines,
                Tools: tools));
        });
    }

    private static (string? LatestLogFile, IReadOnlyList<string> RecentLines) ReadLatestLogTail(string logsDirectory, int maxLines)
    {
        if (!Directory.Exists(logsDirectory))
        {
            return (null, []);
        }

        var latest = Directory.EnumerateFiles(logsDirectory, "devcompass-*.log")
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
}
