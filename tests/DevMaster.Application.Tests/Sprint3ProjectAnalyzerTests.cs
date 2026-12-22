using DevMaster.Application.Analysis;
using DevMaster.Core.Models;

namespace DevMaster.Application.Tests;

public sealed class Sprint3ProjectAnalyzerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-sprint3-{Guid.NewGuid():N}");

    public Sprint3ProjectAnalyzerTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task AnalyzeAsync_RequirementsTxt_DoesNotHardcodePythonVersion()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "requirements.txt"), "requests==2.32.0\n");
        var analyzer = new ProjectAnalyzer();

        var report = await analyzer.AnalyzeAsync(_tempDir, []);

        Assert.Contains("Python", report.Technologies);
        var req = Assert.Single(report.Requirements, r => r.ToolId == "python");
        Assert.Equal("*", req.RequiredExpression);
        Assert.Equal("presence", req.RequiredKind);
    }

    [Fact]
    public async Task AnalyzeAsync_PyprojectToml_ParsesRequiresPython()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "pyproject.toml"), """
        [project]
        name = "demo"
        requires-python = ">=3.11"
        """);
        var analyzer = new ProjectAnalyzer();

        var report = await analyzer.AnalyzeAsync(_tempDir, []);

        var req = Assert.Single(report.Requirements, r => r.ToolId == "python");
        Assert.Equal(">=3.11", req.RequiredExpression);
        Assert.Equal("semver-range", req.RequiredKind);
    }

    [Fact]
    public async Task AnalyzeAsync_PomXml_ParsesJavaVersion()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "pom.xml"), """
        <project>
          <properties>
            <java.version>21</java.version>
          </properties>
        </project>
        """);
        var analyzer = new ProjectAnalyzer();

        var report = await analyzer.AnalyzeAsync(_tempDir, []);

        Assert.Contains("Java", report.Technologies);
        var req = Assert.Single(report.Requirements, r => r.ToolId == "java");
        Assert.Equal(">=21.0.0", req.RequiredExpression);
    }

    [Fact]
    public async Task AnalyzeAsync_DirectoryBuildPropsAndPnpmLock_Detected()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "Directory.Build.props"), """
        <Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>
        """);
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "pnpm-lock.yaml"), "lockfileVersion: '9.0'\n");
        var analyzer = new ProjectAnalyzer();

        var report = await analyzer.AnalyzeAsync(_tempDir, []);

        Assert.Contains(".NET", report.Technologies);
        Assert.Contains("pnpm", report.Technologies);
        Assert.Contains(report.Requirements, r => r.ToolId == "dotnet" && r.RequiredExpression == ">=10.0.100");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
