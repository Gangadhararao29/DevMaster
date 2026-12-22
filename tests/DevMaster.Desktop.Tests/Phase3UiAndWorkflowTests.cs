using DevMaster.Core.Common;
using DevMaster.Core.Models;
using DevMaster.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace DevMaster.Desktop.Tests;

public sealed class Phase3UiAndWorkflowTests
{
    [Fact]
    public void SettingsViewModel_CategoryNavigation_TogglesActivePanelFlags()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-p3-settings-{Guid.NewGuid():N}");
        try
        {
            var paths = new AppPaths(tempDir);
            using var provider = App.BuildServiceProvider(paths);
            var vm = provider.GetRequiredService<SettingsViewModel>();

            Assert.Equal("General", vm.SelectedCategory);
            Assert.True(vm.IsGeneralCategory);
            Assert.False(vm.IsDeveloperToolsCategory);

            vm.SelectedCategory = "Workspace";
            Assert.False(vm.IsGeneralCategory);
            Assert.True(vm.IsWorkspaceCategory);

            vm.SelectedCategory = "Developer Tools";
            Assert.False(vm.IsWorkspaceCategory);
            Assert.True(vm.IsDeveloperToolsCategory);

            vm.SelectedCategory = "Data & Backup";
            Assert.True(vm.IsStorageCategory);

            vm.SelectedCategory = "Support & Diagnostics";
            Assert.True(vm.IsDiagnosticsCategory);
            Assert.True(vm.IsLogsCategory);

            vm.SetDarkThemeCommand.Execute(null);
            Assert.True(vm.IsDarkTheme);

            vm.SetLightThemeCommand.Execute(null);
            Assert.False(vm.IsDarkTheme);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SetupAssistantViewModel_GeneratesCommandPreview_AndTracksRetryEligibility()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-p3-setup-{Guid.NewGuid():N}");
        try
        {
            var paths = new AppPaths(tempDir);
            using var provider = App.BuildServiceProvider(paths);
            var vm = provider.GetRequiredService<SetupAssistantViewModel>();

            vm.GenerateSingleToolPlanCommand.Execute(null);
            Assert.NotNull(vm.SelectedAction);
            Assert.False(string.IsNullOrWhiteSpace(vm.SelectedActionCommandPreview));
            Assert.False(vm.CanRetrySelectedAction);

            vm.SelectedAction!.Status = PlanActionStatus.Failed;
            var current = vm.SelectedAction;
            vm.SelectedAction = null;
            vm.SelectedAction = current;
            Assert.True(vm.CanRetrySelectedAction);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
