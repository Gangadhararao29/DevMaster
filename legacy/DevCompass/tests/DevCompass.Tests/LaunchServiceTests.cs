using System.Diagnostics;
using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Storage;
using DevCompass.App.Host;
using Xunit;

namespace DevCompass.Tests;

public sealed class LaunchServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DevCompassLaunchTests", Guid.NewGuid().ToString("N"));
    private readonly string _repoDir;
    private readonly string _fakeToolsDir;

    private sealed class SpyProcessStarter : IProcessStarter
    {
        public List<ProcessStartInfo> Started { get; } = [];
        public void Start(ProcessStartInfo startInfo) => Started.Add(startInfo);
    }

    public LaunchServiceTests()
    {
        _repoDir = Directory.CreateDirectory(Path.Combine(_tempDir, "repo")).FullName;
        _fakeToolsDir = Directory.CreateDirectory(Path.Combine(_tempDir, "tools")).FullName;
        File.WriteAllText(Path.Combine(_repoDir, "Sample.sln"), "");
        File.WriteAllText(Path.Combine(_fakeToolsDir, "Ssms.exe"), "");
        File.WriteAllText(Path.Combine(_fakeToolsDir, "Code.exe"), "");
        File.WriteAllText(Path.Combine(_fakeToolsDir, "devenv.exe"), "");
        File.WriteAllText(Path.Combine(_fakeToolsDir, "InetMgr.exe"), "");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task LaunchActions_BuildExpectedArgumentsAndRequireProductionConfirmation()
    {
        var paths = new AppPaths(Path.Combine(_tempDir, "data"));
        using var storage = new StorageService(paths);
        await storage.SaveStateAsync(new UserState
        {
            ToolPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["ssms"] = Path.Combine(_fakeToolsDir, "Ssms.exe"),
                ["vsCode"] = Path.Combine(_fakeToolsDir, "Code.exe"),
                ["visualStudio"] = Path.Combine(_fakeToolsDir, "devenv.exe"),
                ["iisManager"] = Path.Combine(_fakeToolsDir, "InetMgr.exe")
            }
        });

        var app = new ApplicationRecord
        {
            Id = "app-1",
            Name = "Sample",
            RootPath = _tempDir,
            Repositories =
            [
                new RepositoryRecord
                {
                    Id = "repo-1",
                    Name = "Backend",
                    Type = "backend",
                    LocalPath = _repoDir,
                    GitHubUrl = "https://github.com/example-org/sample-api",
                    DefaultBranch = "develop"
                }
            ],
            Environments =
            [
                new EnvironmentRecord
                {
                    Id = "env-dev",
                    Name = "DEV",
                    Order = 1,
                    IsProduction = false,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Id = "res-sql-dev",
                            Kind = "sql",
                            Label = "DEV DB",
                            Fields = new Dictionary<string, string>
                            {
                                ["server"] = "DEVSQL01",
                                ["instance"] = "SQLEXPRESS",
                                ["port"] = "1433",
                                ["database"] = "SampleDb",
                                ["auth"] = "windows"
                            }
                        }
                    ]
                },
                new EnvironmentRecord
                {
                    Id = "env-prod",
                    Name = "PROD",
                    Order = 2,
                    IsProduction = true,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Id = "res-sql-prod",
                            Kind = "sql",
                            Label = "PROD DB",
                            Fields = new Dictionary<string, string>
                            {
                                ["server"] = "PRODSQL01",
                                ["database"] = "SampleDb",
                                ["auth"] = "windows"
                            }
                        },
                        new ResourceRecord
                        {
                            Id = "res-srv-prod",
                            Kind = "server",
                            Label = "PROD IIS",
                            Fields = new Dictionary<string, string>
                            {
                                ["host"] = "PRODWEB01"
                            }
                        }
                    ]
                }
            ]
        };

        await storage.CreateApplicationAsync(1, app);

        var spy = new SpyProcessStarter();
        var service = new LaunchService(storage, new ToolDetector(), spy);

        // SSMS in DEV works without confirmation and builds exact ArgumentList.
        await service.ExecuteAsync("ssms", new LaunchActionRequest("app-1", EnvironmentId: "env-dev", ResourceId: "res-sql-dev"));
        var ssmsStart = Assert.Single(spy.Started);
        Assert.Equal(["-S", @"DEVSQL01\SQLEXPRESS,1433", "-d", "SampleDb", "-E"], ssmsStart.ArgumentList);

        // SSMS & IIS in PROD require confirmation first.
        var prodEx = await Assert.ThrowsAsync<ActionValidationException>(() =>
            service.ExecuteAsync("ssms", new LaunchActionRequest("app-1", EnvironmentId: "env-prod", ResourceId: "res-sql-prod")));
        Assert.True(prodEx.RequiresProductionConfirmation);
        Assert.Equal(409, prodEx.StatusCode);

        var iisProdEx = await Assert.ThrowsAsync<ActionValidationException>(() =>
            service.ExecuteAsync("iis", new LaunchActionRequest("app-1", EnvironmentId: "env-prod", ResourceId: "res-srv-prod")));
        Assert.True(iisProdEx.RequiresProductionConfirmation);

        // Confirming PROD IIS launches local IIS Manager without claiming remote connection succeeded.
        var iisResult = await service.ExecuteAsync("iis", new LaunchActionRequest("app-1", EnvironmentId: "env-prod", ResourceId: "res-srv-prod", ConfirmProduction: true));
        Assert.True(iisResult.Launched);
        Assert.Equal("PRODWEB01", iisResult.ServerNameToCopy);
        Assert.Equal("PRODWEB01", iisResult.TargetHost);
        Assert.False(iisResult.RemoteConnectionEstablished);
        Assert.True(iisResult.RequiresManualCompletion);
        Assert.Contains("PRODWEB01", iisResult.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not supported", iisResult.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(iisResult.NextSteps);
        Assert.Contains("Connect to a Server", iisResult.NextSteps, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(spy.Started[^1].ArgumentList);

        // GitHub PRs link.
        await service.ExecuteAsync("github", new LaunchActionRequest("app-1", RepositoryId: "repo-1", LinkType: "pulls"));
        Assert.Equal("https://github.com/example-org/sample-api/pulls", spy.Started[^1].FileName);

        // VS Code opens repo folder.
        await service.ExecuteAsync("vsCode", new LaunchActionRequest("app-1", RepositoryId: "repo-1"));
        Assert.Equal([_repoDir], spy.Started[^1].ArgumentList);

        // Visual Studio opens .sln inside repo.
        await service.ExecuteAsync("visualStudio", new LaunchActionRequest("app-1", RepositoryId: "repo-1"));
        Assert.Equal([Path.Combine(_repoDir, "Sample.sln")], spy.Started[^1].ArgumentList);

        // SSMS opens repository .sql file when launched at repository level.
        var sqlFile = Path.Combine(_repoDir, "init.sql");
        File.WriteAllText(sqlFile, "SELECT 1;");
        var repoSsmsResult = await service.ExecuteAsync("ssms", new LaunchActionRequest("app-1", RepositoryId: "repo-1"));
        Assert.True(repoSsmsResult.Launched);
        Assert.Equal([sqlFile], spy.Started[^1].ArgumentList);
    }

    [Fact]
    public async Task LaunchIis_ValidatesHostAndPort_HandlesMissingTool_AndGuidesRemoteWorkflow()
    {
        var paths = new AppPaths(Path.Combine(_tempDir, "iis-data"));
        using var storage = new StorageService(paths);
        await storage.SaveStateAsync(new UserState
        {
            ToolPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["iisManager"] = Path.Combine(_fakeToolsDir, "InetMgr.exe")
            }
        });

        await storage.CreateApplicationAsync(1, new ApplicationRecord
        {
            Id = "app-iis",
            Name = "IisApp",
            RootPath = _tempDir,
            Repositories = [new RepositoryRecord { Id = "repo-1", Name = "Api", LocalPath = _repoDir }],
            Environments =
            [
                new EnvironmentRecord
                {
                    Id = "env-dev",
                    Name = "DEV",
                    Order = 1,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Id = "res-missing-host",
                            Kind = "server",
                            Label = "No Host IIS",
                            Fields = new Dictionary<string, string> { ["siteName"] = "Default Web Site" }
                        },
                        new ResourceRecord
                        {
                            Id = "res-bad-port",
                            Kind = "server",
                            Label = "Bad Port IIS",
                            Fields = new Dictionary<string, string> { ["host"] = "DEVWEB02", ["port"] = "notaport" }
                        },
                        new ResourceRecord
                        {
                            Id = "res-remote",
                            Kind = "server",
                            Label = "Remote IIS",
                            Fields = new Dictionary<string, string> { ["host"] = "DEVWEB02", ["port"] = "8173", ["siteName"] = "PortalSite" }
                        },
                        new ResourceRecord
                        {
                            Id = "res-local",
                            Kind = "server",
                            Label = "Local IIS",
                            Fields = new Dictionary<string, string> { ["host"] = "localhost", ["siteName"] = "LocalSite" }
                        }
                    ]
                }
            ]
        });

        var spy = new SpyProcessStarter();
        var service = new LaunchService(storage, new ToolDetector(), spy);

        // Missing host fails before launching InetMgr.exe.
        await Assert.ThrowsAsync<ActionValidationException>(() =>
            service.ExecuteAsync("iis", new LaunchActionRequest("app-iis", EnvironmentId: "env-dev", ResourceId: "res-missing-host")));
        Assert.Empty(spy.Started);

        // Invalid port fails before launching InetMgr.exe.
        await Assert.ThrowsAsync<ActionValidationException>(() =>
            service.ExecuteAsync("iis", new LaunchActionRequest("app-iis", EnvironmentId: "env-dev", ResourceId: "res-bad-port")));
        Assert.Empty(spy.Started);

        // Remote IIS includes requested host, port, site guidance, and never reports completed remote connection.
        var remoteResult = await service.ExecuteAsync("iis", new LaunchActionRequest("app-iis", EnvironmentId: "env-dev", ResourceId: "res-remote"));
        Assert.True(remoteResult.Launched);
        Assert.False(remoteResult.RemoteConnectionEstablished);
        Assert.True(remoteResult.RequiresManualCompletion);
        Assert.Equal("DEVWEB02", remoteResult.TargetHost);
        Assert.Equal("DEVWEB02", remoteResult.ServerNameToCopy);
        Assert.Contains("DEVWEB02", remoteResult.NextSteps);
        Assert.Contains("8173", remoteResult.NextSteps);
        Assert.Contains("PortalSite", remoteResult.NextSteps);
        Assert.Single(spy.Started);

        // Localhost IIS opens local IIS Manager cleanly without claiming remote connection.
        var localResult = await service.ExecuteAsync("iis", new LaunchActionRequest("app-iis", EnvironmentId: "env-dev", ResourceId: "res-local"));
        Assert.True(localResult.Launched);
        Assert.False(localResult.RemoteConnectionEstablished);
        Assert.Equal("localhost", localResult.TargetHost);
        Assert.Contains("LocalSite", localResult.NextSteps);

        // Missing InetMgr.exe gives actionable fallback error.
        await storage.SaveStateAsync(new UserState
        {
            ToolPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["iisManager"] = Path.Combine(_fakeToolsDir, "MissingInetMgr.exe")
            }
        });
        var missingEx = await Assert.ThrowsAsync<ActionValidationException>(() =>
            service.ExecuteAsync("iis", new LaunchActionRequest("app-iis", EnvironmentId: "env-dev", ResourceId: "res-remote")));
        Assert.Contains("Remote Desktop", missingEx.Message, StringComparison.OrdinalIgnoreCase);
    }
}
