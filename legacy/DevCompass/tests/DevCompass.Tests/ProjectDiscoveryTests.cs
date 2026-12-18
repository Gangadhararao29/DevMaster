using DevCompass.App.Features.Discovery;
using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Storage;
using Xunit;

namespace DevCompass.Tests;

public sealed class ProjectDiscoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DevCompassDiscoveryTests", Guid.NewGuid().ToString("N"));

    public ProjectDiscoveryTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ScanDirectory_DetectsLegacyMvcPackageManagersAndSkipsIgnoredFolders()
    {
        // Depth 1: Legacy MVC + solution
        var backendDir = Directory.CreateDirectory(Path.Combine(_root, "backend"));
        await File.WriteAllTextAsync(Path.Combine(backendDir.FullName, "Legacy.sln"), "");
        await File.WriteAllTextAsync(Path.Combine(backendDir.FullName, "LegacyWeb.csproj"),
            "<Project><ItemGroup><Reference Include=\"System.Web.Mvc\" /></ItemGroup></Project>");

        // Depth 2: ASP.NET Core MVC
        var apiDir = Directory.CreateDirectory(Path.Combine(backendDir.FullName, "ModernApi"));
        Directory.CreateDirectory(Path.Combine(apiDir.FullName, "Views"));
        await File.WriteAllTextAsync(Path.Combine(apiDir.FullName, "ModernApi.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");

        // Depth 1: package.json with pnpm-lock.yaml and unsafe script name filtered out
        var uiDir = Directory.CreateDirectory(Path.Combine(_root, "frontend"));
        await File.WriteAllTextAsync(Path.Combine(uiDir.FullName, "pnpm-lock.yaml"), "lockfileVersion: '9.0'");
        await File.WriteAllTextAsync(Path.Combine(uiDir.FullName, "package.json"),
            """
            {
              "name": "sample-ui",
              "scripts": {
                "dev": "vite",
                "build:prod": "vite build",
                "bad;calc": "echo nope"
              }
            }
            """);

        // Ignored node_modules should be skipped
        var ignoredDir = Directory.CreateDirectory(Path.Combine(uiDir.FullName, "node_modules", "pkg"));
        await File.WriteAllTextAsync(Path.Combine(ignoredDir.FullName, "package.json"), """{"name":"ignored","scripts":{"start":"x"}}""");

        // Depth 5 should be skipped (0=root, 1=d1, 2=d2, 3=d3, 4=d4, 5=d5)
        var d5 = Directory.CreateDirectory(Path.Combine(_root, "d1", "d2", "d3", "d4", "d5"));
        await File.WriteAllTextAsync(Path.Combine(d5.FullName, "TooDeep.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");

        var service = new ProjectDiscoveryService(new ToolDetector());
        var result = await service.ScanDirectoryAsync(_root, new UserState());

        Assert.Contains(result.Projects, p => p.Kind == "solution" && p.Name == "Legacy.sln");
        Assert.Contains(result.Projects, p => p.Kind == "dotnetFrameworkMvc" && p.Name == "LegacyWeb.csproj" && !p.CanRun);
        Assert.Contains(result.Projects, p => p.Kind == "aspnetCoreMvc" && p.Name == "ModernApi.csproj" && p.CanRun);

        var pkg = Assert.Single(result.Projects, p => p.Kind == "packageJson");
        Assert.Equal("pnpm", pkg.PackageManager);
        Assert.Equal(["dev", "build:prod"], pkg.Scripts);
        Assert.DoesNotContain("bad;calc", pkg.Scripts);
        Assert.DoesNotContain(result.Projects, p => p.Name == "TooDeep.csproj");
    }

    [Fact]
    public async Task ScanMasterFolder_LeavesFrontendEmptyWhenPackageJsonMissing()
    {
        var apiDir = Directory.CreateDirectory(Path.Combine(_root, "SampleApp", "api"));
        await File.WriteAllTextAsync(Path.Combine(apiDir.FullName, "Sample.sln"), "");

        var service = new ProjectDiscoveryService(new ToolDetector());
        var master = await service.ScanMasterFolderAsync(Path.Combine(_root, "SampleApp"), new UserState());

        Assert.Equal(apiDir.FullName, master.BackendPath);
        Assert.Equal(string.Empty, master.FrontendPath);
        Assert.Equal(string.Empty, master.SqlPath);
    }

    [Fact]
    public async Task DiscoverProject_ScenarioA_MultipleGitRepositories_ReadsRemotesWithoutCredentials()
    {
        var projectRoot = Directory.CreateDirectory(Path.Combine(_root, "CompanyProject")).FullName;
        var repos = new[]
        {
            ("UI", "https://user:secret@github.com/example-org/ui.git", "main"),
            ("API", "git@github.com:example-org/api.git", "develop"),
            ("Database", "", ""),
            ("Shared", "https://github.com/example-org/shared", "main")
        };

        foreach (var (name, remote, branch) in repos)
        {
            var repoDir = Directory.CreateDirectory(Path.Combine(projectRoot, name)).FullName;
            var gitDir = Directory.CreateDirectory(Path.Combine(repoDir, ".git")).FullName;
            if (!string.IsNullOrEmpty(branch))
            {
                await File.WriteAllTextAsync(Path.Combine(gitDir, "HEAD"), $"ref: refs/heads/{branch}");
            }
            if (!string.IsNullOrEmpty(remote))
            {
                await File.WriteAllTextAsync(
                    Path.Combine(gitDir, "config"),
                    $"""
                    [core]
                        repositoryformatversion = 0
                    [remote "origin"]
                        url = {remote}
                    """);
            }
        }

        await File.WriteAllTextAsync(Path.Combine(projectRoot, "UI", "package.json"), """{"name":"ui","scripts":{"dev":"vite"}}""");
        await File.WriteAllTextAsync(Path.Combine(projectRoot, "API", "Api.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");
        await File.WriteAllTextAsync(Path.Combine(projectRoot, "Database", "Db.sqlproj"), "<Project></Project>");

        var service = new ProjectDiscoveryService(new ToolDetector());
        var result = await service.DiscoverProjectAsync(projectRoot);

        Assert.Equal(projectRoot, result.RootPath);
        Assert.Equal("CompanyProject", result.SuggestedProjectName);
        Assert.Equal(4, result.Repositories.Count);
        Assert.Empty(result.Folders);

        var ui = Assert.Single(result.Repositories, r => r.Name == "UI");
        Assert.Equal("https://github.com/example-org/ui", ui.GitHubUrl);
        Assert.DoesNotContain("secret", ui.GitHubUrl, StringComparison.Ordinal);
        Assert.Equal("main", ui.DefaultBranch);
        Assert.Equal("ui", ui.SuggestedType);

        var api = Assert.Single(result.Repositories, r => r.Name == "API");
        Assert.Equal("https://github.com/example-org/api", api.GitHubUrl);
        Assert.Equal("develop", api.DefaultBranch);
        Assert.Equal("api", api.SuggestedType);

        var db = Assert.Single(result.Repositories, r => r.Name == "Database");
        Assert.Equal("database", db.SuggestedType);
    }

    [Fact]
    public async Task DiscoverProject_ScenarioB_SingleRepositoryWithUiApiDbFolders_DisplaysOneRepository()
    {
        var projectRoot = Directory.CreateDirectory(Path.Combine(_root, "SingleRepoProject")).FullName;
        var mainRepo = Directory.CreateDirectory(Path.Combine(projectRoot, "MainRepo")).FullName;
        Directory.CreateDirectory(Path.Combine(mainRepo, ".git"));
        var uiDir = Directory.CreateDirectory(Path.Combine(mainRepo, "UI")).FullName;
        var apiDir = Directory.CreateDirectory(Path.Combine(mainRepo, "API")).FullName;
        var dbDir = Directory.CreateDirectory(Path.Combine(mainRepo, "Database")).FullName;

        await File.WriteAllTextAsync(Path.Combine(uiDir, "package.json"), """{"name":"ui","scripts":{"dev":"vite"}}""");
        await File.WriteAllTextAsync(Path.Combine(apiDir, "Api.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");
        await File.WriteAllTextAsync(Path.Combine(dbDir, "Db.sqlproj"), "<Project></Project>");

        var service = new ProjectDiscoveryService(new ToolDetector());
        var result = await service.DiscoverProjectAsync(projectRoot);

        var singleRepo = Assert.Single(result.Repositories);
        Assert.Equal("MainRepo", singleRepo.Name);
        Assert.Equal(mainRepo, singleRepo.LocalPath);
        Assert.Equal(string.Empty, singleRepo.SuggestedType);
        Assert.Equal(3, singleRepo.Projects.Count);
        Assert.Empty(result.Folders);
    }

    [Fact]
    public async Task DiscoverProject_ScenarioC_MixedAndNestedAndSkipsOutsideSymlink()
    {
        var projectRoot = Directory.CreateDirectory(Path.Combine(_root, "MixedProject")).FullName;
        var outsideDir = Directory.CreateDirectory(Path.Combine(_root, "OutsideLocation")).FullName;
        Directory.CreateDirectory(Path.Combine(outsideDir, ".git"));

        // Scenario C: UI (repo), Backend (nested under services/api), Documentation (normal folder)
        var uiDir = Directory.CreateDirectory(Path.Combine(projectRoot, "UI")).FullName;
        Directory.CreateDirectory(Path.Combine(uiDir, ".git"));
        var nestedApi = Directory.CreateDirectory(Path.Combine(projectRoot, "services", "api")).FullName;
        Directory.CreateDirectory(Path.Combine(nestedApi, ".git"));
        var docsDir = Directory.CreateDirectory(Path.Combine(projectRoot, "Documentation")).FullName;
        await File.WriteAllTextAsync(Path.Combine(docsDir, "README.md"), "# Docs");

        // Attempt to create a junction/symlink escaping root (skip test assertion on link creation if OS disallows)
        var linkPath = Path.Combine(projectRoot, "EscapingLink");
        try
        {
            Directory.CreateSymbolicLink(linkPath, outsideDir);
        }
        catch
        {
            // Symbolic link privilege may be restricted on some Windows setups; discovery still skips reparse points.
        }

        var service = new ProjectDiscoveryService(new ToolDetector());
        var result = await service.DiscoverProjectAsync(projectRoot);

        Assert.Equal(2, result.Repositories.Count);
        Assert.Contains(result.Repositories, r => r.Name == "UI");
        Assert.Contains(result.Repositories, r => r.Name == "api" && r.LocalPath == nestedApi);
        Assert.DoesNotContain(result.Repositories, r => r.Name == "EscapingLink" || r.Name == "OutsideLocation");

        var docFolder = Assert.Single(result.Folders);
        Assert.Equal("Documentation", docFolder.Name);
        Assert.Equal("docs", docFolder.Kind);
    }

    [Fact]
    public async Task ScanDirectory_ClassifiesDotNetProjectsAccurately()
    {
        var projRoot = Directory.CreateDirectory(Path.Combine(_root, "DotNetMatrix")).FullName;

        // 1. ASP.NET Core web app -> runnable
        var webDir = Directory.CreateDirectory(Path.Combine(projRoot, "WebApp")).FullName;
        await File.WriteAllTextAsync(Path.Combine(webDir, "WebApp.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");

        // 2. Worker service -> runnable
        var workerDir = Directory.CreateDirectory(Path.Combine(projRoot, "WorkerSvc")).FullName;
        await File.WriteAllTextAsync(Path.Combine(workerDir, "WorkerSvc.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk.Worker"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");

        // 3. Console app -> runnable
        var consoleDir = Directory.CreateDirectory(Path.Combine(projRoot, "ConsoleCli")).FullName;
        await File.WriteAllTextAsync(Path.Combine(consoleDir, "ConsoleCli.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");

        // 4. Class library -> NOT runnable
        var libDir = Directory.CreateDirectory(Path.Combine(projRoot, "SharedLib")).FullName;
        await File.WriteAllTextAsync(Path.Combine(libDir, "SharedLib.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");

        // 5. Test project (even with OutputType Exe) -> NOT runnable
        var testDir = Directory.CreateDirectory(Path.Combine(projRoot, "UnitTests")).FullName;
        await File.WriteAllTextAsync(Path.Combine(testDir, "UnitTests.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.0" />
                <PackageReference Include="xunit" Version="2.9.3" />
              </ItemGroup>
            </Project>
            """);

        // 6. Legacy .NET Framework console/non-MVC -> NOT runnable
        var legacyDir = Directory.CreateDirectory(Path.Combine(projRoot, "LegacyNetFx")).FullName;
        await File.WriteAllTextAsync(Path.Combine(legacyDir, "LegacyNetFx.csproj"),
            """
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFrameworkVersion>v4.8</TargetFrameworkVersion>
              </PropertyGroup>
            </Project>
            """);

        // 7. Legacy .NET Framework MVC -> NOT runnable
        var legacyMvcDir = Directory.CreateDirectory(Path.Combine(projRoot, "LegacyMvc")).FullName;
        await File.WriteAllTextAsync(Path.Combine(legacyMvcDir, "LegacyMvc.csproj"),
            """
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <ItemGroup><Reference Include="System.Web.Mvc, Version=5.2.9.0" /></ItemGroup>
            </Project>
            """);

        var service = new ProjectDiscoveryService(new ToolDetector());
        var scan = await service.ScanDirectoryAsync(projRoot, new UserState());

        Assert.Contains(scan.Projects, p => p.Name == "WebApp.csproj" && p.Kind == "aspnetCore" && p.CanRun);
        Assert.Contains(scan.Projects, p => p.Name == "WorkerSvc.csproj" && p.Kind == "dotnetWorker" && p.CanRun);
        Assert.Contains(scan.Projects, p => p.Name == "ConsoleCli.csproj" && p.Kind == "dotnetConsole" && p.CanRun);
        Assert.Contains(scan.Projects, p => p.Name == "SharedLib.csproj" && p.Kind == "dotnetLibrary" && !p.CanRun);
        Assert.Contains(scan.Projects, p => p.Name == "UnitTests.csproj" && p.Kind == "dotnetTest" && !p.CanRun);
        Assert.Contains(scan.Projects, p => p.Name == "LegacyNetFx.csproj" && p.Kind == "dotnetFramework" && !p.CanRun);
        Assert.Contains(scan.Projects, p => p.Name == "LegacyMvc.csproj" && p.Kind == "dotnetFrameworkMvc" && !p.CanRun);

        // Sole worker repo infers "worker" type
        var workerRepoRoot = Directory.CreateDirectory(Path.Combine(_root, "WorkerOnlyRepo")).FullName;
        Directory.CreateDirectory(Path.Combine(workerRepoRoot, ".git"));
        await File.WriteAllTextAsync(Path.Combine(workerRepoRoot, "Worker.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk.Worker"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        var discovery = await service.DiscoverProjectAsync(workerRepoRoot);
        var workerRepo = Assert.Single(discovery.Repositories);
        Assert.Equal("worker", workerRepo.SuggestedType);
    }
}
