using System.Text.Json;
using DevMaster.Core.Common;
using DevMaster.Core.Interfaces;
using DevMaster.Infrastructure.FileSystem;
using Microsoft.Extensions.Logging;

namespace DevMaster.Infrastructure.Persistence;

/// <summary>
/// Persists desktop shell settings in settings.json using atomic writes.
/// </summary>
public sealed class DesktopSettingsService : IDesktopSettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly AppPaths _paths;
    private readonly ILogger<DesktopSettingsService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DesktopSettingsService(AppPaths paths, ILogger<DesktopSettingsService> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    public async Task<DesktopSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _paths.EnsureCreated();
            if (!File.Exists(_paths.SettingsFilePath))
            {
                return new DesktopSettings();
            }

            try
            {
                var json = await File.ReadAllTextAsync(_paths.SettingsFilePath, cancellationToken).ConfigureAwait(false);
                var parsed = JsonSerializer.Deserialize<DesktopSettings>(json, JsonOptions) ?? new DesktopSettings();
                Normalize(parsed);
                return parsed;
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                _logger.LogWarning(ex, "Could not parse settings.json; backing up corrupt file and using defaults.");
                try
                {
                    var quarantine = Path.Combine(
                        _paths.DataDirectory,
                        $"settings.corrupt.{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}.json");
                    File.Copy(_paths.SettingsFilePath, quarantine, overwrite: false);
                }
                catch
                {
                    // Best effort quarantine.
                }
                return new DesktopSettings();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(DesktopSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _paths.EnsureCreated();
            Normalize(settings);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            await AtomicFileWriter.WriteAllTextAtomicAsync(_paths.SettingsFilePath, json, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void Normalize(DesktopSettings settings)
    {
        settings.Theme = string.Equals(settings.Theme, "Dark", StringComparison.OrdinalIgnoreCase) ? "Dark" : "Light";
        if (string.IsNullOrWhiteSpace(settings.LastSelectedPage))
        {
            settings.LastSelectedPage = "Overview";
        }
        if (double.IsNaN(settings.WindowWidth) || settings.WindowWidth < 900)
        {
            settings.WindowWidth = 1400;
        }
        if (double.IsNaN(settings.WindowHeight) || settings.WindowHeight < 600)
        {
            settings.WindowHeight = 900;
        }
        settings.MetadataCacheHours = Math.Clamp(settings.MetadataCacheHours, 1, 168);
        settings.HistoryRetentionDays = Math.Clamp(settings.HistoryRetentionDays, 7, 3650);
        settings.ProcessOutputMaxLines = Math.Clamp(settings.ProcessOutputMaxLines, 500, 20000);
        settings.ScanExclusions ??= [];
    }
}
