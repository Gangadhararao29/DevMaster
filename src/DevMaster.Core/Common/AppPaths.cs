namespace DevMaster.Core.Common;

/// <summary>
/// Resolves local application data directories and file locations for DevMaster.
/// </summary>
public sealed record AppPaths
{
    public string DataDirectory { get; }
    public string DatabasePath { get; }
    public string SettingsFilePath { get; }
    public string BackupsDirectory { get; }
    public string LogsDirectory { get; }
    public string CacheDirectory { get; }
    public string ExportsDirectory { get; }

    public AppPaths(string? dataDirectory = null, string? databasePathOverride = null)
    {
        DataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DevMaster")
            : Path.GetFullPath(dataDirectory);

        BackupsDirectory = Path.Combine(DataDirectory, "backups");
        LogsDirectory = Path.Combine(DataDirectory, "logs");
        CacheDirectory = Path.Combine(DataDirectory, "cache");
        ExportsDirectory = Path.Combine(DataDirectory, "exports");
        SettingsFilePath = Path.Combine(DataDirectory, "settings.json");
        DatabasePath = string.IsNullOrWhiteSpace(databasePathOverride)
            ? Path.Combine(DataDirectory, "DevMaster.db")
            : Path.GetFullPath(databasePathOverride);
    }

    /// <summary>
    /// Ensures all required DevMaster local directories exist.
    /// </summary>
    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(BackupsDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(ExportsDirectory);

        var dbDir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrWhiteSpace(dbDir))
        {
            Directory.CreateDirectory(dbDir);
        }
    }
}
