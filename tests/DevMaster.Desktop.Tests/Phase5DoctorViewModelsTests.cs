using DevMaster.Core.Common;
using DevMaster.Core.Models;
using DevMaster.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace DevMaster.Desktop.Tests;

public sealed class Phase5DoctorViewModelsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ServiceProvider _provider;

    public Phase5DoctorViewModelsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-desktop-p5-{Guid.NewGuid():N}");
        _provider = App.BuildServiceProvider(new AppPaths(_tempDir));
    }

    [Fact]
    public async Task ProfilesViewModel_LoadsDuplicatesAndDeletesCustomProfile()
    {
        var vm = _provider.GetRequiredService<ProfilesViewModel>();
        await vm.LoadProfilesCommand.ExecuteAsync(null);
        Assert.Equal(5, vm.Profiles.Count);

        await vm.DuplicateAsCustomCommand.ExecuteAsync(null);
        Assert.Equal(6, vm.Profiles.Count);
        Assert.True(vm.IsCustomSelected);

        await vm.DeleteCustomProfileCommand.ExecuteAsync(null);
        Assert.Equal(5, vm.Profiles.Count);
    }

    [Fact]
    public void SetupAssistantViewModel_GeneratesSingleToolPlan()
    {
        var vm = _provider.GetRequiredService<SetupAssistantViewModel>();
        Assert.NotEmpty(vm.AvailableTools);

        vm.SelectedTool = vm.AvailableTools.First(t => t.Id == "git");
        vm.ActionKind = "install";
        vm.GenerateSingleToolPlanCommand.Execute(null);

        Assert.NotNull(vm.CurrentPlan);
        Assert.Single(vm.PlanActions);
        Assert.Equal("git", vm.PlanActions[0].ToolId);
    }

    [Fact]
    public async Task ReportsViewModel_GeneratesPreviewFormats()
    {
        var vm = _provider.GetRequiredService<ReportsViewModel>();
        await vm.InitializeCommand.ExecuteAsync(null);

        vm.SelectedFormat = "WinGet DSC YAML";
        await vm.GeneratePreviewCommand.ExecuteAsync(null);

        Assert.Contains("Microsoft.WinGet.DSC/WinGetPackage", vm.PreviewContent);
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
