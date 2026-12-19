using DevMaster.Core.Common;

namespace DevMaster.Core.Interfaces;

public interface IFolderPicker
{
    Task<string?> PickFolderAsync(string? initialPath = null, CancellationToken cancellationToken = default);
}

public interface IFilePicker
{
    Task<string?> PickOpenFileAsync(string title, string filter, string? initialDirectory = null, CancellationToken cancellationToken = default);
    Task<string?> PickSaveFileAsync(string title, string filter, string defaultFileName, string? initialDirectory = null, CancellationToken cancellationToken = default);
}

public interface IDesktopSettingsService
{
    Task<DesktopSettings> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(DesktopSettings settings, CancellationToken cancellationToken = default);
}

public interface IOfflineModeProvider
{
    Task<bool> IsOfflineAsync(CancellationToken cancellationToken = default);
}

public interface IRunTracker
{
    int ActiveRunCount { get; }
    event EventHandler? ActiveRunsChanged;
    Task StopAllAsync(CancellationToken cancellationToken = default);
}
