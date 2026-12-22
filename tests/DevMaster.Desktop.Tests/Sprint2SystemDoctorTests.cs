using DevMaster.Core.Common;
using DevMaster.Core.Models;
using DevMaster.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace DevMaster.Desktop.Tests;

public sealed class Sprint2SystemDoctorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ServiceProvider _provider;

    public Sprint2SystemDoctorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-sprint2-dt-{Guid.NewGuid():N}");
        _provider = App.BuildServiceProvider(new AppPaths(_tempDir));
    }

    [Fact]
    public void SystemDoctorViewModel_SelectTool_PopulatesVersionsAndDiagnosticCommands()
    {
        var vm = _provider.GetRequiredService<SystemDoctorViewModel>();
        var detection = new DetectionResult(
            ToolId: "dotnet",
            DisplayName: ".NET SDK",
            Status: DetectionStatus.Conflict,
            Versions:
            [
                new DetectedVersion("10.0.100", @"C:\Program Files\dotnet\dotnet.exe", true, DetectedVersionKind.Sdk),
                new DetectedVersion("9.0.100", @"D:\Tools\dotnet\dotnet.exe", false, DetectedVersionKind.Sdk)
            ],
            ActiveVersion: "10.0.100",
            ActivePath: @"C:\Program Files\dotnet\dotnet.exe",
            DetectionMethod: "CLI",
            Warnings: [],
            InstallPaths: [@"C:\Program Files\dotnet\dotnet.exe"],
            PathResolution: new PathResolutionSummary(true, @"C:\Program Files\dotnet\dotnet.exe", [@"D:\Tools\dotnet\dotnet.exe"]),
            Category: "SDK");

        var card = new ToolCardItem(
            detection,
            "Conflict",
            Core.Enums.StatusTone.Warning,
            "10.0.100",
            "CLI",
            @"C:\Program Files\dotnet\dotnet.exe",
            string.Empty,
            true);

        vm.SelectToolCommand.Execute(card);

        Assert.True(vm.HasSelectedTool);
        Assert.Equal(2, vm.SelectedToolVersions.Count);
        Assert.Single(vm.SelectedToolShadowedPaths);
        Assert.Contains(vm.SelectedToolCommands, c => c.CommandPreview == "dotnet --info");
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
