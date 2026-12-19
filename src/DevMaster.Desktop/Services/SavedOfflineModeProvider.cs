using DevMaster.Core.Interfaces;

namespace DevMaster.Desktop.Services;

public sealed class SavedOfflineModeProvider : IOfflineModeProvider
{
    private readonly IDesktopSettingsService _settings;

    public SavedOfflineModeProvider(IDesktopSettingsService settings)
    {
        _settings = settings;
    }

    public async Task<bool> IsOfflineAsync(CancellationToken cancellationToken = default) =>
        (await _settings.LoadAsync(cancellationToken).ConfigureAwait(false)).OfflineMode;
}
