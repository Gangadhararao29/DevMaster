using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DevCompass.App.Features.Discovery;
using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Runs;
using DevCompass.App.Features.Storage;
using DevCompass.App.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DevCompass.Tests;

public sealed class ProjectRootContainmentAndMigrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DevCompassR1Tests", Guid.NewGuid().ToString("N"));

    public ProjectRootContainmentAndMigrationTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ConfigValidator_AllowsOptionalRepoFields_AndEnforcesRootContainment()
    {
        var projectRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "CompanyProject")).FullName;
        var insideUi = Directory.CreateDirectory(Path.Combine(projectRoot, "UI")).FullName;
        var outsideRepo = Directory.CreateDirectory(Path.Combine(_tempDir, "OutsideRepo")).FullName;

        // Valid minimal repository without GitHub URL, type, IDE, or commands
        var validApp = new ApplicationRecord
        {
            Id = Guid.NewGuid().ToString("D"),
            Name = "CompanyProject",
            RootPath = projectRoot,
            Repositories =
            [
                new RepositoryRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "UI",
                    LocalPath = "UI"
                },
                new RepositoryRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "Shared",
                    Type = "shared-library",
                    LocalPath = insideUi
                }
            ]
        };

        var validErrors = ConfigValidator.NormalizeAndValidateApplication(validApp);
        Assert.Empty(validErrors);

        // Escaping via '..'
        var traversalApp = new ApplicationRecord
        {
            Name = "TraversalApp",
            RootPath = projectRoot,
            Repositories = [new RepositoryRecord { Name = "Escape", LocalPath = @"..\OutsideRepo" }]
        };
        Assert.NotEmpty(ConfigValidator.NormalizeAndValidateApplication(traversalApp));

        // Escaping via outside absolute path
        var outsideApp = new ApplicationRecord
        {
            Name = "OutsideApp",
            RootPath = projectRoot,
            Repositories = [new RepositoryRecord { Name = "Outside", LocalPath = outsideRepo }]
        };
        Assert.NotEmpty(ConfigValidator.NormalizeAndValidateApplication(outsideApp));

        // Working directory escaping repository root
        var badWdApp = new ApplicationRecord
        {
            Name = "BadWdApp",
            RootPath = projectRoot,
            Repositories =
            [
                new RepositoryRecord
                {
                    Name = "UI",
                    LocalPath = insideUi,
                    Commands =
                    [
                        new CommandRecord
                        {
                            Label = "BadCmd",
                            Executable = "cmd.exe",
                            WorkingDirectory = @"..\OutsideRepo"
                        }
                    ]
                }
            ]
        };
        Assert.NotEmpty(ConfigValidator.NormalizeAndValidateApplication(badWdApp));
    }

    [Fact]
    public void PathGuard_RejectsEscapingSymbolicLink_WhenSymlinksSupported()
    {
        var projectRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "ProjRoot")).FullName;
        var outsideDir = Directory.CreateDirectory(Path.Combine(_tempDir, "SecretOutside")).FullName;
        var linkPath = Path.Combine(projectRoot, "LinkedOut");

        bool created;
        try
        {
            Directory.CreateSymbolicLink(linkPath, outsideDir);
            created = true;
        }
        catch
        {
            created = false;
        }

        if (!created)
        {
            // Symlink creation requires elevated/Developer Mode privileges on some Windows hosts.
            return;
        }

        Assert.False(PathGuard.TryResolveInsideRoot(projectRoot, linkPath, out _, out var err));
        Assert.Contains("symbolic link", err, StringComparison.OrdinalIgnoreCase);

        // Even nested non-existent child beneath escaping symlink must fail.
        Assert.False(PathGuard.TryResolveInsideRoot(projectRoot, Path.Combine(linkPath, "SubFolder"), out _, out _));
    }

    [Fact]
    public async Task LegacyConfig_WithEmptyPlaceholderRepos_MigratesSafelyWithoutDataLoss()
    {
        var dataDir = Path.Combine(_tempDir, "legacy-data");
        var paths = new AppPaths(dataDir);
        paths.EnsureCreated();

        var projectRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "LegacyProject")).FullName;
        var backendPath = Directory.CreateDirectory(Path.Combine(projectRoot, "api")).FullName;

        // Simulate a pre-Release-1 config.json created by old MasterFolderScan
        var legacyJson = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            revision = 3,
            applications = new[]
            {
                new
                {
                    id = "app-legacy",
                    name = "LegacyProject",
                    description = $"Auto-discovered from {projectRoot}",
                    tags = new[] { "legacy" },
                    notes = "Keep me",
                    repositories = new object[]
                    {
                        new { id = "r1", name = "Backend", type = "backend", gitHubUrl = "", defaultBranch = "main", localPath = backendPath, ide = "visualStudio", commands = Array.Empty<object>() },
                        new { id = "r2", name = "Frontend", type = "frontend", gitHubUrl = "", defaultBranch = "main", localPath = "", ide = "vsCode", commands = Array.Empty<object>() },
                        new { id = "r3", name = "SQL", type = "sql", gitHubUrl = "", defaultBranch = "main", localPath = "", ide = "ssms", commands = Array.Empty<object>() }
                    },
                    environments = new[]
                    {
                        new { id = "e1", name = "DEV", order = 1, isProduction = false, resources = Array.Empty<object>() }
                    }
                }
            }
        });

        await File.WriteAllTextAsync(paths.ConfigFilePath, legacyJson);

        using var storage = new StorageService(paths);
        var loaded = await storage.GetConfigAsync();
        Assert.False(loaded.IsCorrupt);
        Assert.NotNull(loaded.Config);

        var app = Assert.Single(loaded.Config.Applications);
        Assert.Equal(projectRoot, app.RootPath);
        Assert.Equal("Keep me", app.Notes);
        var keptRepo = Assert.Single(app.Repositories);
        Assert.Equal("Backend", keptRepo.Name);
        Assert.Equal(backendPath, keptRepo.LocalPath);
        Assert.Single(app.Environments);

        // Updating and importing the migrated config succeeds cleanly.
        var preview = await storage.PreviewImportAsync(legacyJson);
        Assert.True(preview.IsValid);
    }

    [Fact]
    public async Task RunCommandBuilder_And_DiscoveryEndpoints_EnforceRootRestrictionsAndSupportRediscovery()
    {
        var projectRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "EndpointProj")).FullName;
        var uiDir = Directory.CreateDirectory(Path.Combine(projectRoot, "UI")).FullName;
        Directory.CreateDirectory(Path.Combine(uiDir, ".git"));
        await File.WriteAllTextAsync(Path.Combine(uiDir, "package.json"), """{"name":"ui","scripts":{"dev":"vite"}}""");

        var docsDir = Directory.CreateDirectory(Path.Combine(projectRoot, "Documentation")).FullName;
        await File.WriteAllTextAsync(Path.Combine(docsDir, "guide.md"), "# Guide");

        await using var host = AppHostBuilder.BuildWebApplication(new DevCompassServerOptions
        {
            DataDirectory = Path.Combine(_tempDir, "host-data"),
            UseKestrelLoopbackZero = true,
            UseEmbeddedUi = false
        });
        await host.StartAsync();

        var port = AppHostBuilder.GetRequiredBoundPort(host);
        var token = host.Services.GetRequiredService<SessionTokenProvider>().Token;
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        client.DefaultRequestHeaders.Add(RequestSecurityMiddleware.TokenHeaderName, token);

        // Discover and create project via /api/discovery/project-root
        var createResp = await client.PostAsJsonAsync("/api/discovery/project-root", new
        {
            rootPath = projectRoot,
            createApplication = true,
            includeFolders = true,
            expectedRevision = 1
        });
        Assert.Equal(HttpStatusCode.OK, createResp.StatusCode);

        using var createDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        var createdApp = createDoc.RootElement.GetProperty("application");
        var appId = createdApp.GetProperty("id").GetString()!;
        var repoId = createdApp.GetProperty("repositories")[0].GetProperty("id").GetString()!;
        Assert.Equal(projectRoot, createdApp.GetProperty("rootPath").GetString());
        Assert.Equal(1, createdApp.GetProperty("repositories").GetArrayLength());
        Assert.Equal(1, createdApp.GetProperty("folders").GetArrayLength());

        // Add a second repo and rediscover
        var apiDir = Directory.CreateDirectory(Path.Combine(projectRoot, "API")).FullName;
        Directory.CreateDirectory(Path.Combine(apiDir, ".git"));
        await File.WriteAllTextAsync(Path.Combine(apiDir, "Api.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");

        var rediscoverResp = await client.PostAsync($"/api/applications/{appId}/rediscover", null);
        Assert.Equal(HttpStatusCode.OK, rediscoverResp.StatusCode);
        var rediscovered = await rediscoverResp.Content.ReadFromJsonAsync<ProjectDiscoveryResult>();
        Assert.NotNull(rediscovered);
        Assert.Equal(2, rediscovered.Repositories.Count);

        // Override repo path to outside root -> RunCommandBuilder & LaunchService must block it
        var storage = host.Services.GetRequiredService<StorageService>();
        var outsideDir = Directory.CreateDirectory(Path.Combine(_tempDir, "Outside")).FullName;
        await storage.SaveStateAsync(new UserState
        {
            LocalRepositoryPathOverrides = new Dictionary<string, string> { [repoId] = outsideDir }
        });

        var launchService = host.Services.GetRequiredService<LaunchService>();
        await Assert.ThrowsAsync<ActionValidationException>(() =>
            launchService.ExecuteAsync("folder", new LaunchActionRequest(appId, RepositoryId: repoId)));

        var cmdBuilder = host.Services.GetRequiredService<RunCommandBuilder>();
        await Assert.ThrowsAsync<RunPreconditionException>(() =>
            cmdBuilder.ResolveAndAuthorizeAsync(new StartRunRequest(appId, repoId, ProjectPath: Path.Combine(uiDir, "package.json"), ScriptName: "dev", Approve: true)));
    }

    [Fact]
    public async Task CreateApplication_RequiresValidRootFolder_WhileUpdatePreservesRootlessLegacyCompatibility()
    {
        var dataDir = Path.Combine(_tempDir, "rootless-host");
        var paths = new AppPaths(dataDir);
        paths.EnsureCreated();

        var legacyRepoDir = Directory.CreateDirectory(Path.Combine(_tempDir, "LegacyRepo")).FullName;
        var legacyFolderDir = Directory.CreateDirectory(Path.Combine(_tempDir, "LegacyDocs")).FullName;
        var fakeToolsDir = Directory.CreateDirectory(Path.Combine(_tempDir, "tools")).FullName;
        await File.WriteAllTextAsync(Path.Combine(fakeToolsDir, "Code.exe"), "");

        // Write a genuinely rootless legacy config.json (no rootPath, no "Auto-discovered from " prefix).
        var rootlessAppId = "legacy-rootless-app";
        var rootlessRepoId = "legacy-repo-1";
        var rootlessFolderId = "legacy-folder-1";
        var legacyConfigJson = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            revision = 4,
            applications = new[]
            {
                new
                {
                    id = rootlessAppId,
                    name = "RootlessLegacy",
                    description = "Pre-root project",
                    tags = new[] { "legacy" },
                    notes = "Original note",
                    repositories = new[]
                    {
                        new
                        {
                            id = rootlessRepoId,
                            name = "MainRepo",
                            type = "",
                            gitHubUrl = "",
                            defaultBranch = "",
                            localPath = legacyRepoDir,
                            ide = "",
                            commands = Array.Empty<object>()
                        }
                    },
                    folders = new[]
                    {
                        new
                        {
                            id = rootlessFolderId,
                            name = "Docs",
                            localPath = legacyFolderDir,
                            kind = "docs",
                            notes = ""
                        }
                    },
                    environments = Array.Empty<object>()
                }
            }
        });
        await File.WriteAllTextAsync(paths.ConfigFilePath, legacyConfigJson);

        var spy = new SpyProcessStarter();
        await using var host = AppHostBuilder.BuildWebApplication(new DevCompassServerOptions
        {
            DataDirectory = dataDir,
            UseKestrelLoopbackZero = true,
            UseEmbeddedUi = false,
            ProcessStarterOverride = spy
        });
        await host.StartAsync();

        var port = AppHostBuilder.GetRequiredBoundPort(host);
        var token = host.Services.GetRequiredService<SessionTokenProvider>().Token;
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        client.DefaultRequestHeaders.Add(RequestSecurityMiddleware.TokenHeaderName, token);

        var storage = host.Services.GetRequiredService<StorageService>();
        await storage.SaveStateAsync(new UserState
        {
            ToolPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["vsCode"] = Path.Combine(fakeToolsDir, "Code.exe")
            }
        });

        // Rootless legacy config loads cleanly with empty RootPath.
        var loaded = await client.GetFromJsonAsync<ConfigLoadResult>("/api/config");
        Assert.NotNull(loaded?.Config);
        var loadedApp = Assert.Single(loaded.Config.Applications);
        Assert.Equal(string.Empty, loadedApp.RootPath);

        // Updating an existing rootless legacy app without adding a rootPath preserves backward compatibility.
        loadedApp.Notes = "Updated note without root";
        var updateLegacyResp = await client.PutAsJsonAsync($"/api/applications/{rootlessAppId}", new
        {
            expectedRevision = loaded.Config.Revision,
            application = loadedApp
        });
        Assert.Equal(HttpStatusCode.OK, updateLegacyResp.StatusCode);
        var afterLegacyUpdate = await updateLegacyResp.Content.ReadFromJsonAsync<AppConfig>();
        Assert.NotNull(afterLegacyUpdate);

        // Launch actions work on rootless legacy app.
        var launchService = host.Services.GetRequiredService<LaunchService>();
        var vsCodeResult = await launchService.ExecuteAsync("vsCode", new LaunchActionRequest(rootlessAppId, RepositoryId: rootlessRepoId));
        Assert.True(vsCodeResult.Launched);
        Assert.Equal([legacyRepoDir], spy.Started[^1].ArgumentList);

        var folderResult = await launchService.ExecuteAsync("folder", new LaunchActionRequest(rootlessAppId, FolderId: rootlessFolderId));
        Assert.True(folderResult.Launched);

        // Creating a brand-new project WITHOUT rootPath must fail validation.
        var newProjectRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "NewRoot")).FullName;
        var newRepoDir = Directory.CreateDirectory(Path.Combine(newProjectRoot, "App")).FullName;
        var missingRootResp = await client.PostAsJsonAsync("/api/applications", new
        {
            expectedRevision = afterLegacyUpdate.Revision,
            application = new ApplicationRecord
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = "NoRootNewApp",
                RootPath = "",
                Repositories = [new RepositoryRecord { Name = "App", LocalPath = newRepoDir }]
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, missingRootResp.StatusCode);
        var missingRootBody = await missingRootResp.Content.ReadAsStringAsync();
        Assert.Contains("root folder", missingRootBody, StringComparison.OrdinalIgnoreCase);

        // Creating a new project with a file path as rootPath must fail validation.
        var someFile = Path.Combine(_tempDir, "not-a-dir.txt");
        await File.WriteAllTextAsync(someFile, "hi");
        var fileRootResp = await client.PostAsJsonAsync("/api/applications", new
        {
            expectedRevision = afterLegacyUpdate.Revision,
            application = new ApplicationRecord
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = "FileRootApp",
                RootPath = someFile,
                Repositories = [new RepositoryRecord { Name = "App", LocalPath = newRepoDir }]
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, fileRootResp.StatusCode);

        // Creating a new project WITH rootPath (and optional repo fields omitted) succeeds.
        var validNewAppId = Guid.NewGuid().ToString("D");
        var validNewResp = await client.PostAsJsonAsync("/api/applications", new
        {
            expectedRevision = afterLegacyUpdate.Revision,
            application = new ApplicationRecord
            {
                Id = validNewAppId,
                Name = "ValidNewApp",
                RootPath = newProjectRoot,
                Repositories =
                [
                    new RepositoryRecord
                    {
                        Id = Guid.NewGuid().ToString("D"),
                        Name = "Core",
                        LocalPath = "App"
                    }
                ]
            }
        });
        Assert.Equal(HttpStatusCode.Created, validNewResp.StatusCode);
        var afterNew = await validNewResp.Content.ReadFromJsonAsync<AppConfig>();
        Assert.NotNull(afterNew);

        // Cannot wipe out rootPath on an application that already has one.
        var createdNew = afterNew.Applications.Single(a => a.Id == validNewAppId);
        createdNew.RootPath = "";
        var clearRootResp = await client.PutAsJsonAsync($"/api/applications/{validNewAppId}", new
        {
            expectedRevision = afterNew.Revision,
            application = createdNew
        });
        Assert.Equal(HttpStatusCode.BadRequest, clearRootResp.StatusCode);

        // Updating a rootless legacy app with an invalid rootPath (e.g. relative or file) must fail.
        var latestAfterClear = await client.GetFromJsonAsync<ConfigLoadResult>("/api/config");
        var legacyAgain = latestAfterClear!.Config!.Applications.Single(a => a.Id == rootlessAppId);
        legacyAgain.RootPath = someFile;
        var invalidLegacyRootResp = await client.PutAsJsonAsync($"/api/applications/{rootlessAppId}", new
        {
            expectedRevision = latestAfterClear.Config.Revision,
            application = legacyAgain
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidLegacyRootResp.StatusCode);
    }

    [Fact]
    public async Task PutState_RejectsEscapingRepositoryOverride_WhileAllowingValidOverride()
    {
        var projectRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "OverrideProj")).FullName;
        var uiDir = Directory.CreateDirectory(Path.Combine(projectRoot, "UI")).FullName;
        var altUiDir = Directory.CreateDirectory(Path.Combine(projectRoot, "UI-Alt")).FullName;
        var outsideDir = Directory.CreateDirectory(Path.Combine(_tempDir, "OutsideOverride")).FullName;

        await using var host = AppHostBuilder.BuildWebApplication(new DevCompassServerOptions
        {
            DataDirectory = Path.Combine(_tempDir, "override-data"),
            UseKestrelLoopbackZero = true,
            UseEmbeddedUi = false
        });
        await host.StartAsync();

        var port = AppHostBuilder.GetRequiredBoundPort(host);
        var token = host.Services.GetRequiredService<SessionTokenProvider>().Token;
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        client.DefaultRequestHeaders.Add(RequestSecurityMiddleware.TokenHeaderName, token);

        var repoId = Guid.NewGuid().ToString("D");
        var appId = Guid.NewGuid().ToString("D");
        var createResp = await client.PostAsJsonAsync("/api/applications", new
        {
            expectedRevision = 1,
            application = new ApplicationRecord
            {
                Id = appId,
                Name = "OverrideTest",
                RootPath = projectRoot,
                Repositories = [new RepositoryRecord { Id = repoId, Name = "UI", LocalPath = uiDir }]
            }
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

        // Escaping override via outside absolute path -> 400
        var badAbsResp = await client.PutAsJsonAsync("/api/state", new UserState
        {
            LocalRepositoryPathOverrides = new Dictionary<string, string> { [repoId] = outsideDir }
        });
        Assert.Equal(HttpStatusCode.BadRequest, badAbsResp.StatusCode);

        // Escaping override via .. traversal -> 400
        var badRelResp = await client.PutAsJsonAsync("/api/state", new UserState
        {
            LocalRepositoryPathOverrides = new Dictionary<string, string> { [repoId] = @"..\OutsideOverride" }
        });
        Assert.Equal(HttpStatusCode.BadRequest, badRelResp.StatusCode);

        // Valid override inside project root -> 200
        var okResp = await client.PutAsJsonAsync("/api/state", new UserState
        {
            LocalRepositoryPathOverrides = new Dictionary<string, string> { [repoId] = altUiDir }
        });
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
    }

    [Fact]
    public async Task ValidationAndExecution_RejectInvalidFoldersAndWorkingDirectories()
    {
        var projectRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "InvalidPathsProj")).FullName;
        var repoDir = Directory.CreateDirectory(Path.Combine(projectRoot, "Api")).FullName;
        var docsDir = Directory.CreateDirectory(Path.Combine(projectRoot, "Docs")).FullName;
        var outsideDir = Directory.CreateDirectory(Path.Combine(_tempDir, "OutsideInvalid")).FullName;
        var outsideProjFile = Path.Combine(outsideDir, "Evil.csproj");
        await File.WriteAllTextAsync(outsideProjFile, "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");

        // Project folder escaping root -> ConfigValidator rejects.
        var badFolderApp = new ApplicationRecord
        {
            Name = "BadFolderApp",
            RootPath = projectRoot,
            Repositories = [new RepositoryRecord { Name = "Api", LocalPath = repoDir }],
            Folders = [new ProjectFolderRecord { Name = "OutsideDocs", LocalPath = outsideDir }]
        };
        Assert.NotEmpty(ConfigValidator.NormalizeAndValidateApplication(badFolderApp, requireRootPath: true));

        // Partial rooted folder path on rootless app -> ConfigValidator rejects.
        var partialPathApp = new ApplicationRecord
        {
            Name = "PartialPathApp",
            RootPath = "",
            Repositories = [new RepositoryRecord { Name = "Api", LocalPath = @"C:relative-drive" }],
            Folders = [new ProjectFolderRecord { Name = "Docs", LocalPath = @"\root-relative" }]
        };
        var partialErrors = ConfigValidator.NormalizeAndValidateApplication(partialPathApp, requireRootPath: false);
        Assert.True(partialErrors.Count >= 2);

        // Multi-repo project with optional fields omitted succeeds.
        var multiRepoApp = new ApplicationRecord
        {
            Id = "multi-app",
            Name = "MultiRepoApp",
            RootPath = projectRoot,
            Repositories =
            [
                new RepositoryRecord { Id = "r-api", Name = "Api", LocalPath = repoDir },
                new RepositoryRecord { Id = "r-ui", Name = "DocsRepo", LocalPath = "Docs" }
            ],
            Folders = [new ProjectFolderRecord { Id = "f-docs", Name = "Docs", LocalPath = "Docs", Kind = "docs" }]
        };
        Assert.Empty(ConfigValidator.NormalizeAndValidateApplication(multiRepoApp, requireRootPath: true));

        // Runtime launch & RunCommandBuilder enforcement when config on disk has tampered escaping paths.
        var dataDir = Path.Combine(_tempDir, "tamper-data");
        var paths = new AppPaths(dataDir);
        paths.EnsureCreated();
        var fakeToolsDir = Directory.CreateDirectory(Path.Combine(_tempDir, "tamper-tools")).FullName;
        await File.WriteAllTextAsync(Path.Combine(fakeToolsDir, "devenv.exe"), "");

        using var storage = new StorageService(paths);
        await storage.SaveStateAsync(new UserState
        {
            ToolPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["visualStudio"] = Path.Combine(fakeToolsDir, "devenv.exe")
            }
        });

        var tamperedConfig = new AppConfig
        {
            SchemaVersion = 1,
            Revision = 1,
            Applications =
            [
                new ApplicationRecord
                {
                    Id = "tampered-app",
                    Name = "Tampered",
                    RootPath = projectRoot,
                    Repositories =
                    [
                        new RepositoryRecord
                        {
                            Id = "tampered-repo",
                            Name = "Api",
                            LocalPath = repoDir,
                            Commands =
                            [
                                new CommandRecord
                                {
                                    Id = "bad-wd-cmd",
                                    Label = "BadWd",
                                    Executable = "cmd.exe",
                                    WorkingDirectory = outsideDir
                                }
                            ]
                        }
                    ],
                    Folders =
                    [
                        new ProjectFolderRecord
                        {
                            Id = "bad-folder",
                            Name = "EscapeFolder",
                            LocalPath = outsideDir
                        }
                    ]
                }
            ]
        };
        await File.WriteAllTextAsync(paths.ConfigFilePath, JsonSerializer.Serialize(tamperedConfig));

        var launch = new LaunchService(storage, new ToolDetector(), new SpyProcessStarter());
        await Assert.ThrowsAsync<ActionValidationException>(() =>
            launch.ExecuteAsync("folder", new LaunchActionRequest("tampered-app", FolderId: "bad-folder")));
        await Assert.ThrowsAsync<ActionValidationException>(() =>
            launch.ExecuteAsync("vsCode", new LaunchActionRequest("tampered-app", FolderId: "bad-folder")));
        await Assert.ThrowsAsync<ActionValidationException>(() =>
            launch.ExecuteAsync("terminal", new LaunchActionRequest("tampered-app", FolderId: "bad-folder")));
        await Assert.ThrowsAsync<ActionValidationException>(() =>
            launch.ExecuteAsync("visualStudio", new LaunchActionRequest("tampered-app", RepositoryId: "tampered-repo", ProjectPath: outsideProjFile)));

        var cmdBuilder = new RunCommandBuilder(storage, new ToolDetector());
        await Assert.ThrowsAsync<RunPreconditionException>(() =>
            cmdBuilder.ResolveAndAuthorizeAsync(new StartRunRequest("tampered-app", "tampered-repo", CommandId: "bad-wd-cmd", Approve: true)));
        await Assert.ThrowsAsync<RunPreconditionException>(() =>
            cmdBuilder.ResolveAndAuthorizeAsync(new StartRunRequest("tampered-app", "tampered-repo", ProjectPath: outsideProjFile, Approve: true)));
    }

    [Fact]
    public void PathGuard_HandlesCanonicalAncestorsAndBrokenSymlinks_WhenSymlinksSupported()
    {
        var realParent = Directory.CreateDirectory(Path.Combine(_tempDir, "RealParent")).FullName;
        var projectReal = Directory.CreateDirectory(Path.Combine(realParent, "Project")).FullName;
        var innerSub = Directory.CreateDirectory(Path.Combine(projectReal, "Sub")).FullName;
        var outsideReal = Directory.CreateDirectory(Path.Combine(realParent, "Outside")).FullName;

        var symParent = Path.Combine(_tempDir, "SymParent");
        var projectViaSymParent = Path.Combine(symParent, "Project");
        var insideLink = Path.Combine(projectReal, "LinkToSub");
        var escapingLink = Path.Combine(projectReal, "LinkToOutside");
        var brokenEscapingLink = Path.Combine(projectReal, "BrokenOutside");

        try
        {
            Directory.CreateSymbolicLink(symParent, realParent);
            Directory.CreateSymbolicLink(insideLink, innerSub);
            Directory.CreateSymbolicLink(escapingLink, outsideReal);
            Directory.CreateSymbolicLink(brokenEscapingLink, Path.Combine(outsideReal, "MissingTarget"));
        }
        catch
        {
            // Symlink creation requires elevated/Developer Mode privileges on some Windows hosts.
            return;
        }

        // Canonical ancestor resolution allows internal symlink pointing to the same canonical project.
        Assert.True(PathGuard.TryResolveInsideRoot(projectViaSymParent, Path.Combine(projectViaSymParent, "LinkToSub"), out _, out _));

        // Escaping symlink and broken escaping symlink are both rejected.
        Assert.False(PathGuard.TryResolveInsideRoot(projectViaSymParent, Path.Combine(projectViaSymParent, "LinkToOutside"), out _, out _));
        Assert.False(PathGuard.TryResolveInsideRoot(projectViaSymParent, brokenEscapingLink, out _, out _));
        Assert.False(PathGuard.TryResolveInsideRoot(projectViaSymParent, Path.Combine(brokenEscapingLink, "Child"), out _, out _));
    }

    private sealed class SpyProcessStarter : IProcessStarter
    {
        public List<ProcessStartInfo> Started { get; } = [];
        public void Start(ProcessStartInfo startInfo) => Started.Add(startInfo);
    }
}
