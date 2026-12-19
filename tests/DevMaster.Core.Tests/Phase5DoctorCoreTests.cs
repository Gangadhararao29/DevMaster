using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Core.Tests;

public sealed class Phase5DoctorCoreTests
{
    [Fact]
    public void SemverMatcher_EvaluatesNpmRangesAndNuGetIntervals()
    {
        Assert.True(SemverMatcher.SatisfiesRange("20.11.1", "^20.10.0"));
        Assert.False(SemverMatcher.SatisfiesRange("21.0.0", "^20.10.0"));
        Assert.True(SemverMatcher.SatisfiesRange("1.2.9", "~1.2.3"));
        Assert.False(SemverMatcher.SatisfiesRange("1.3.0", "~1.2.3"));
        Assert.True(SemverMatcher.SatisfiesRange("22.1.0", ">=20.0.0 <23.0.0"));
        Assert.True(SemverMatcher.SatisfiesRange("18.19.0", "18.x || 20.x"));

        Assert.True(SemverMatcher.SatisfiesNuGetRange("1.5.0", "[1.0.0, 2.0.0)"));
        Assert.False(SemverMatcher.SatisfiesNuGetRange("2.0.0", "[1.0.0, 2.0.0)"));
        Assert.True(SemverMatcher.SatisfiesNuGetRange("1.9.4", "1.*"));
        Assert.False(SemverMatcher.SatisfiesNuGetRange("2.0.0", "1.*"));
    }

    [Fact]
    public void SemverMatcher_EvaluatesDotNetGlobalJsonRollForwardAndTfms()
    {
        Assert.True(SemverMatcher.SatisfiesDotNetGlobalJson("8.0.402", "8.0.100", "latestFeature"));
        Assert.False(SemverMatcher.SatisfiesDotNetGlobalJson("8.0.402", "8.0.100", "disable"));
        Assert.True(SemverMatcher.SatisfiesDotNetGlobalJson("10.0.101", "8.0.100", "latestMajor"));

        var compat = SemverMatcher.EvaluateNuGetTfmCompatibility(["net8.0"], ["netstandard2.0", "net6.0"]);
        Assert.Equal(CompatibilityStatus.Compatible, compat.Status);

        var incompat = SemverMatcher.EvaluateNuGetTfmCompatibility(["net8.0"], ["net9.0"]);
        Assert.Equal(CompatibilityStatus.Incompatible, incompat.Status);
    }

    [Fact]
    public void ToolCatalogue_AndFiveBuiltInProfiles_AreComplete()
    {
        var catalogue = new ToolCatalogue();
        Assert.True(catalogue.GetAllTools().Count >= 18);
        Assert.NotNull(catalogue.FindById("dotnet"));
        Assert.NotNull(catalogue.FindById("node"));
        Assert.NotNull(catalogue.FindById("pnpm"));
        Assert.NotNull(catalogue.FindById("kubectl"));

        Assert.Equal(5, BuiltInDevelopmentProfiles.All.Count);
        var dotnetProf = BuiltInDevelopmentProfiles.All.First(p => p.Id == "dotnet-developer");

        var detections = new List<DetectionResult>
        {
            new("dotnet", ".NET SDK", DetectionStatus.Installed, [new("10.0.101", "C:\\Program Files\\dotnet", true, DetectedVersionKind.Sdk)], "10.0.101", "C:\\Program Files\\dotnet\\dotnet.exe", "Test", [], []),
            new("git", "Git", DetectionStatus.Installed, [new("2.47.0", "git.exe", true, DetectedVersionKind.Cli)], "2.47.0", "git.exe", "Test", [], [])
        };

        var report = BuiltInDevelopmentProfiles.Evaluate(dotnetProf, detections);
        Assert.True(report.Ready);
        Assert.Equal(2, report.RequiredSatisfied);
    }

    [Fact]
    public void AngularCli_IsInCatalogueAndRequiredByAngularProfile()
    {
        var catalogue = new ToolCatalogue();
        var ng = catalogue.FindById("angular-cli");
        Assert.NotNull(ng);
        Assert.Contains("ng.cmd", ng!.Executables);
        Assert.Equal(["version"], ng.VersionArgs);
        Assert.Equal(InstallStrategy.NpmGlobal, ng.InstallStrategy);
        Assert.Equal("@angular/cli", ng.NpmPackageName);

        var angularProfile = BuiltInDevelopmentProfiles.All.First(p => p.Id == "angular-developer");
        var ngRule = angularProfile.Rules.FirstOrDefault(r => r.ToolId == "angular-cli");
        Assert.NotNull(ngRule);
        Assert.True(ngRule!.Required);

        var baseDetections = new List<DetectionResult>
        {
            new("node", "Node.js", DetectionStatus.Installed, [new("22.12.0", "node.exe", true, DetectedVersionKind.Runtime)], "22.12.0", "node.exe", "Test", [], []),
            new("npm", "npm CLI", DetectionStatus.Installed, [new("10.9.0", "npm.cmd", true, DetectedVersionKind.Cli)], "10.9.0", "npm.cmd", "Test", [], []),
            new("git", "Git", DetectionStatus.Installed, [new("2.47.0", "git.exe", true, DetectedVersionKind.Cli)], "2.47.0", "git.exe", "Test", [], [])
        };

        var missingReport = BuiltInDevelopmentProfiles.Evaluate(angularProfile, baseDetections);
        Assert.False(missingReport.Ready);

        var fullDetections = baseDetections.Append(
            new DetectionResult("angular-cli", "Angular CLI", DetectionStatus.Installed, [new("19.0.6", "ng.cmd", true, DetectedVersionKind.Cli)], "19.0.6", "ng.cmd", "Test", [], [])
        ).ToList();

        var readyReport = BuiltInDevelopmentProfiles.Evaluate(angularProfile, fullDetections);
        Assert.True(readyReport.Ready);
    }
}
