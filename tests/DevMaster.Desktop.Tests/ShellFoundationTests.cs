using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Desktop.Services;
using DevMaster.Desktop.ViewModels;
using DevMaster.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace DevMaster.Desktop.Tests;

public sealed class ShellFoundationTests
{
    [Fact]
    public void NavigationServiceEnumeratesAllTwelveDestinations()
    {
        var nav = new NavigationService();
        Assert.Equal(12, nav.Pages.Count);
        Assert.Equal(NavigationPageKey.Overview, nav.CurrentPage);

        nav.Navigate(NavigationPageKey.SystemDoctor);
        Assert.Equal(NavigationPageKey.SystemDoctor, nav.CurrentPage);
        Assert.Equal("System Doctor", nav.CurrentDescriptor.Title);

        Assert.True(nav.TryNavigateByName("projectdoctor"));
        Assert.Equal(NavigationPageKey.ProjectDoctor, nav.CurrentPage);
        Assert.False(nav.TryNavigateByName("nonexistent-page"));
    }

    [Fact]
    public void CommandPaletteSearchesNavigationAndCustomProviders()
    {
        var nav = new NavigationService();
        var theme = new ThemeService();
        var palette = new CommandPaletteService(nav, theme);

        palette.RegisterDynamicProvider(() =>
        [
            new CommandPaletteItem("proj:1", "Project", "BillingPortal", "C:\\Code\\Billing", "billing api", () => { })
        ]);

        var doctorResults = palette.Search("doctor");
        Assert.Contains(doctorResults, r => r.Id == "nav:SystemDoctor");
        Assert.Contains(doctorResults, r => r.Id == "nav:ProjectDoctor");

        var projectResults = palette.Search("billing");
        Assert.Single(projectResults);
        Assert.Equal("BillingPortal", projectResults[0].Title);
    }

    [Fact]
    public async Task MainWindowViewModelRestoresLastPageAndSavesShellState()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-shell-test-{Guid.NewGuid():N}");
        try
        {
            var paths = new AppPaths(tempDir);
            using var provider = App.BuildServiceProvider(paths);

            var settingsService = provider.GetRequiredService<IDesktopSettingsService>();
            var vm = provider.GetRequiredService<MainWindowViewModel>();

            await vm.InitializeAsync(new DesktopSettings
            {
                Theme = "Dark",
                LastSelectedPage = "SetupAssistant",
                IsNavigationCollapsed = true
            });

            Assert.Equal(NavigationPageKey.SetupAssistant, vm.CurrentPageKey);
            Assert.IsType<SetupAssistantViewModel>(vm.CurrentViewModel);
            Assert.True(vm.IsDarkTheme);
            Assert.True(vm.IsNavigationCollapsed);

            vm.NavigateCommand.Execute(NavigationPageKey.Profiles);
            await vm.SaveShellStateAsync(1280, 820, 100, 80, false);

            var reloaded = await settingsService.LoadAsync();
            Assert.Equal("Profiles", reloaded.LastSelectedPage);
            Assert.Equal("Dark", reloaded.Theme);
            Assert.Equal(1280, reloaded.WindowWidth);
            Assert.Equal(820, reloaded.WindowHeight);

            await vm.SaveShellStateAsync(1320, 860, 140, 110, true);
            var reloadedMax = await settingsService.LoadAsync();
            Assert.True(reloadedMax.IsMaximized);
            Assert.Equal(1320, reloadedMax.WindowWidth);
            Assert.Equal(860, reloadedMax.WindowHeight);
            Assert.Equal(140, reloadedMax.WindowLeft);
            Assert.Equal(110, reloadedMax.WindowTop);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public void NotificationServiceMaintainsBoundedHistoryAndBanner()
    {
        var notifications = new NotificationService();
        notifications.Notify("Scan complete", "All 8 tools detected.", StatusTone.Success);

        Assert.NotNull(notifications.ActiveBanner);
        Assert.Equal("Scan complete", notifications.ActiveBanner!.Title);
        Assert.Single(notifications.History);

        notifications.DismissBanner();
        Assert.Null(notifications.ActiveBanner);
        Assert.Single(notifications.History);
    }

    [Fact]
    public async Task MainWindowViewModel_ToggleNotificationHistory_OpensWithoutCreatingNewToast()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-notif-test-{Guid.NewGuid():N}");
        try
        {
            var paths = new AppPaths(tempDir);
            using var provider = App.BuildServiceProvider(paths);
            var vm = provider.GetRequiredService<MainWindowViewModel>();
            await vm.InitializeAsync(new DesktopSettings());

            vm.Notifications.Notify("Build", "Succeeded", StatusTone.Success);
            Assert.Equal(1, vm.NotificationCount);
            Assert.False(vm.IsNotificationHistoryOpen);

            vm.ToggleNotificationHistoryCommand.Execute(null);
            Assert.True(vm.IsNotificationHistoryOpen);
            Assert.Equal(1, vm.NotificationCount);

            vm.ClearNotificationHistoryCommand.Execute(null);
            Assert.Equal(0, vm.NotificationCount);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
