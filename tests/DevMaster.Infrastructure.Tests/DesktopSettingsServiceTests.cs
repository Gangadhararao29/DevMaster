using DevMaster.Core.Common;
using DevMaster.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace DevMaster.Infrastructure.Tests;

public sealed class DesktopSettingsServiceTests
{
    [Fact]
    public async Task SaveAndLoadRoundTripsAndRecoversFromCorruptJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-settings-{Guid.NewGuid():N}");
        try
        {
            var paths = new AppPaths(tempDir);
            var service = new DesktopSettingsService(paths, NullLogger<DesktopSettingsService>.Instance);

            var original = new DesktopSettings
            {
                Theme = "Dark",
                LastSelectedPage = "ProjectDoctor",
                WindowWidth = 1440,
                WindowHeight = 920,
                OfflineMode = true,
                HistoryRetentionDays = 180
            };

            await service.SaveAsync(original);
            var loaded = await service.LoadAsync();

            Assert.Equal("Dark", loaded.Theme);
            Assert.Equal("ProjectDoctor", loaded.LastSelectedPage);
            Assert.True(loaded.OfflineMode);
            Assert.Equal(180, loaded.HistoryRetentionDays);

            await File.WriteAllTextAsync(paths.SettingsFilePath, "{ not-valid-json");
            var recovered = await service.LoadAsync();
            Assert.Equal("Light", recovered.Theme);
            Assert.NotEmpty(Directory.GetFiles(paths.DataDirectory, "settings.corrupt.*.json"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
