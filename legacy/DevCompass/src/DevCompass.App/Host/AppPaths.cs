namespace DevCompass.App.Host;

public sealed record AppPaths
{
    public string DataDirectory { get; }
    public string LogsDirectory { get; }
    public string BackupsDirectory { get; }
    public string ConfigFilePath { get; }
    public string StateFilePath { get; }

    public AppPaths(string? dataDirectory = null)
    {
        DataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DevCompass")
            : Path.GetFullPath(dataDirectory);

        LogsDirectory = Path.Combine(DataDirectory, "logs");
        BackupsDirectory = Path.Combine(DataDirectory, "backups");
        ConfigFilePath = Path.Combine(DataDirectory, "config.json");
        StateFilePath = Path.Combine(DataDirectory, "state.json");
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(BackupsDirectory);
    }
}
