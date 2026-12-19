using DevMaster.Application.Analysis;
using DevMaster.Application.Dependencies;
using DevMaster.Application.Export;
using DevMaster.Application.History;
using DevMaster.Application.Planning;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Application.Tests;

public sealed class Phase5AnalysisDependenciesExportDiffTests : IDisposable
{
    private readonly string _tempRoot;

    public Phase5AnalysisDependenciesExportDiffTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"devmaster-p5-app-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task ProjectAnalyzer_EvaluatesGlobalJsonCsprojAndEngines()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempRoot, "global.json"), """{ "sdk": { "version": "10.0.100", "rollForward": "latestFeature" } }""");
        await File.WriteAllTextAsync(Path.Combine(_tempRoot, "package.json"), """{ "name": "web", "engines": { "node": ">=20.0.0" }, "dependencies": { "vue": "3.5.0" } }""");
        await File.WriteAllTextAsync(Path.Combine(_tempRoot, "App.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");

        var detections = new List<DetectionResult>
        {
            new("dotnet", ".NET SDK", DetectionStatus.Installed, [new("10.0.101", "C:\\dotnet", true, DetectedVersionKind.Sdk)], "10.0.101", "dotnet.exe", "Test", [], []),
            new("node", "Node.js", DetectionStatus.Missing, [], null, null, "Test", [], [])
        };

        var analyzer = new ProjectAnalyzer();
        var report = await analyzer.AnalyzeAsync(_tempRoot, detections);

        Assert.False(report.Ready);
        Assert.Contains(report.Technologies, t => t == ".NET");
        Assert.Contains(report.Technologies, t => t == "Vue");
        Assert.Contains(report.Checks, c => c.Requirement.ToolId == "dotnet" && c.Status == RequirementStatus.Satisfied);
        Assert.Contains(report.Checks, c => c.Requirement.ToolId == "node" && c.Status == RequirementStatus.Missing);

        var planGen = new PlanGenerator(new ToolCatalogue());
        var plan = planGen.CreatePlan(report);
        Assert.Single(plan.Actions);
        Assert.Equal("node", plan.Actions[0].ToolId);
        Assert.Equal("install", plan.Actions[0].ActionKind);
    }

    [Fact]
    public async Task ManifestDependencyParser_ParsesNpmLockAndDotNetCpm()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempRoot, "Directory.Packages.props"), """
            <Project>
              <ItemGroup>
                <PackageVersion Include="Serilog" Version="4.3.0" />
              </ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(_tempRoot, "Api.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Serilog" /></ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(_tempRoot, "package.json"), """
            {
              "name": "web",
              "dependencies": { "axios": "^1.7.0" }
            }
            """);
        await File.WriteAllTextAsync(Path.Combine(_tempRoot, "package-lock.json"), """
            {
              "lockfileVersion": 3,
              "packages": {
                "": { "dependencies": { "axios": "^1.7.0" } },
                "node_modules/axios": { "version": "1.7.7" },
                "node_modules/follow-redirects": { "version": "1.15.9" }
              }
            }
            """);

        var parser = new ManifestDependencyParser();
        var ctx = await parser.ParseAsync(_tempRoot);

        Assert.Contains(ctx.ManifestDependencies, d => d.Name == "Serilog" && d.CentrallyManaged && d.DeclaredVersion == "4.3.0");
        Assert.Contains(ctx.ManifestDependencies, d => d.Name == "axios" && d.Ecosystem == Ecosystem.NodeJs);
        Assert.Contains(ctx.LockfileEntries, l => l.Name == "follow-redirects" && l.Classification == DependencyClassification.Transitive);

        var metaByKey = new Dictionary<string, PackageMetadata>(StringComparer.OrdinalIgnoreCase)
        {
            ["NodeJs:axios"] = new PackageMetadata(Ecosystem.NodeJs, "axios", "1.7.9", null, ["1.7.7", "1.7.9"], null, null, MetadataSource.Live, false, null)
        };
        var inventory = DependencyInventoryAndRecommendationEngine.BuildInventory(ctx, metaByKey);
        var axios = Assert.Single(inventory, d => d.Name == "axios");
        Assert.Equal(UpdateKind.Patch, axios.UpdateKind);
        Assert.Equal(CompatibilityStatus.Compatible, axios.Compatibility);
    }

    [Fact]
    public void Exporter_AndScanComparison_ProduceExpectedFormatsAndDiffs()
    {
        var detections1 = new List<DetectionResult>
        {
            new("git", "Git", DetectionStatus.Installed, [], "2.45.0", "git.exe", "Test", [], [])
        };
        var detections2 = new List<DetectionResult>
        {
            new("git", "Git", DetectionStatus.Installed, [], "2.47.1", "git.exe", "Test", [], []),
            new("node", "Node.js", DetectionStatus.Installed, [], "22.12.0", "node.exe", "Test", [], [])
        };

        var exporter = new ManifestExporter();
        var wingetYaml = exporter.Export(ExportFormat.WingetDsc, detections2);
        Assert.Contains("Microsoft.WinGet.DSC/WinGetPackage", wingetYaml);
        Assert.Contains("Git.Git", wingetYaml);

        var scan1 = new ScanHistoryEntry("s1", "2026-01-01T00:00:00Z", "system-scan", null, "PC", true, "ok", System.Text.Json.JsonSerializer.Serialize(new { tools = detections1 }));
        var scan2 = new ScanHistoryEntry("s2", "2026-01-02T00:00:00Z", "system-scan", null, "PC", true, "ok", System.Text.Json.JsonSerializer.Serialize(new { tools = detections2 }));

        var cmp = new ScanComparisonService().Compare(scan1, scan2);
        Assert.Equal(1, cmp.AddedCount);
        Assert.Equal(1, cmp.ChangedCount);
    }

    [Fact]
    public async Task AngularProject_DetectsAngularCliRequirementAndPlansNpmGlobalInstall()
    {
        var angularDir = Path.Combine(_tempRoot, "ng-app");
        Directory.CreateDirectory(angularDir);
        await File.WriteAllTextAsync(Path.Combine(angularDir, "angular.json"), "{ \"version\": 1 }");

        var catalogue = new ToolCatalogue();
        var analyzer = new ProjectAnalyzer();
        var report = await analyzer.AnalyzeAsync(
            angularDir,
            [
                new DetectionResult("angular-cli", "Angular CLI", DetectionStatus.Missing, [], null, null, "Test", [], [])
            ]);

        Assert.Contains("Angular", report.Technologies);
        Assert.Contains(report.Checks, c => c.Requirement.ToolId == "angular-cli" && c.Status == RequirementStatus.Missing);

        var planGen = new PlanGenerator(catalogue);
        var plan = planGen.CreatePlan(report);
        var ngAction = Assert.Single(plan.Actions, a => a.ToolId == "angular-cli");
        Assert.Equal("npm", ngAction.InstallSource);
        Assert.Equal("@angular/cli", ngAction.WinGetPackageId);
        Assert.Equal("npm", ngAction.Command.Executable);
        Assert.Equal(["install", "-g", "@angular/cli@latest"], ngAction.Command.Args);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
