using DevMaster.Application.Discovery;
using DevMaster.Application.Projects;
using DevMaster.Application.Runs;
using DevMaster.Core.Common;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace DevMaster.Application.Tests;

public sealed class Phase4DiscoveryReadmeRunsTests : IDisposable
{
    private readonly string _tempRoot;

    public Phase4DiscoveryReadmeRunsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"devmaster-app-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task Discovery_FindsSeparateReposFoldersAndRunnableTargets()
    {
        var apiRepo = Path.Combine(_tempRoot, "orders-api");
        Directory.CreateDirectory(Path.Combine(apiRepo, ".git"));
        await File.WriteAllTextAsync(Path.Combine(apiRepo, ".git", "HEAD"), "ref: refs/heads/develop\n");
        await File.WriteAllTextAsync(Path.Combine(apiRepo, ".git", "config"), """
            [remote "origin"]
                url = git@github.com:org/orders-api.git
            """);
        await File.WriteAllTextAsync(Path.Combine(apiRepo, "Orders.Api.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            </Project>
            """);

        var uiRepo = Path.Combine(_tempRoot, "orders-ui");
        Directory.CreateDirectory(Path.Combine(uiRepo, ".git"));
        await File.WriteAllTextAsync(Path.Combine(uiRepo, "pnpm-lock.yaml"), "lockfileVersion: 9.0");
        await File.WriteAllTextAsync(Path.Combine(uiRepo, "package.json"), """
            {
              "name": "orders-ui",
              "scripts": {
                "dev": "vite",
                "build": "vite build",
                "bad;script": "echo nope"
              }
            }
            """);

        var service = new ProjectDiscoveryService(NullLogger<ProjectDiscoveryService>.Instance);
        var suggestion = await service.DiscoverAsync(_tempRoot);

        Assert.Equal(2, suggestion.Repositories.Count);
        var api = Assert.Single(suggestion.Repositories, r => r.Name == "orders-api");
        Assert.Equal("https://github.com/org/orders-api", api.GitHubUrl);
        Assert.Equal("develop", api.DefaultBranch);
        Assert.Equal("visualStudio", api.SuggestedIde);

        var ui = Assert.Single(suggestion.Repositories, r => r.Name == "orders-ui");
        Assert.Equal("vsCode", ui.SuggestedIde);

        var pkg = Assert.Single(suggestion.RunnableProjects, p => p.Kind == "packageJson");
        Assert.Equal("pnpm", pkg.PackageManager);
        Assert.Equal(["dev", "build"], pkg.Scripts);

        var web = Assert.Single(suggestion.RunnableProjects, p => p.Kind == "aspnetCore");
        Assert.True(web.CanRun);
    }

    [Fact]
    public async Task ReadmeService_ReadsMarkdownAndRejectsPathEscape()
    {
        var repoDir = Path.Combine(_tempRoot, "my-repo");
        var imgDir = Path.Combine(repoDir, "docs");
        Directory.CreateDirectory(imgDir);
        await File.WriteAllTextAsync(Path.Combine(repoDir, "README.md"), "# Hello World");
        await File.WriteAllBytesAsync(Path.Combine(imgDir, "arch.png"), [137, 80, 78, 71]);

        var store = new InMemoryProjectStore();
        await store.CreateProjectAsync(new ProjectRecord
        {
            Id = "proj-1",
            Name = "Proj",
            RootPath = _tempRoot,
            Repositories =
            [
                new RepositoryRecord { Id = "repo-1", Name = "my-repo", LocalPath = repoDir }
            ]
        });

        var svc = new RepositoryReadmeService(store);
        var readme = await svc.GetRepositoryReadmeAsync("proj-1", "repo-1");
        Assert.True(readme.Found);
        Assert.Equal("README.md", readme.FileName);
        Assert.Equal("# Hello World", readme.Content);

        var asset = await svc.GetReadmeAssetAsync("proj-1", "repo-1", "docs/arch.png");
        Assert.True(asset.Found);
        Assert.Equal("image/png", asset.MimeType);

        var escape = await svc.GetReadmeAssetAsync("proj-1", "repo-1", "../outside.png");
        Assert.False(escape.Found);
        Assert.Equal(ReadmeErrorKind.PathEscape, escape.ErrorKind);
    }

    [Fact]
    public async Task RunCommandBuilder_BlocksShellAndPersistsSha256Approval()
    {
        var repoDir = Path.Combine(_tempRoot, "app");
        Directory.CreateDirectory(repoDir);

        var store = new InMemoryProjectStore();
        await store.CreateProjectAsync(new ProjectRecord
        {
            Id = "proj-1",
            Name = "Proj",
            RootPath = _tempRoot,
            Repositories =
            [
                new RepositoryRecord
                {
                    Id = "repo-1",
                    Name = "app",
                    LocalPath = repoDir,
                    Commands =
                    [
                        new CommandRecord
                        {
                            Id = "cmd-shell",
                            Label = "Bad Shell",
                            Executable = "powershell.exe",
                            Arguments = ["-Command", "Get-Process"]
                        },
                        new CommandRecord
                        {
                            Id = "cmd-ok",
                            Label = "Dotnet Info",
                            Executable = "dotnet",
                            Arguments = ["--info"]
                        }
                    ]
                }
            ]
        });

        var builder = new RunCommandBuilder(store, new ProjectDiscoveryService(NullLogger<ProjectDiscoveryService>.Instance));

        var blocked = await builder.PrepareRepositoryCommandAsync("proj-1", "repo-1", "cmd-shell");
        Assert.False(blocked.IsValid);
        Assert.Contains("blocked", blocked.Error, StringComparison.OrdinalIgnoreCase);

        var unapproved = await builder.PrepareRepositoryCommandAsync("proj-1", "repo-1", "cmd-ok", saveApproval: false);
        Assert.True(unapproved.IsValid);
        Assert.True(unapproved.RequiresApproval);

        var approved = await builder.PrepareRepositoryCommandAsync("proj-1", "repo-1", "cmd-ok", saveApproval: true);
        Assert.True(approved.IsValid);
        Assert.False(approved.RequiresApproval);

        var secondCheck = await builder.PrepareRepositoryCommandAsync("proj-1", "repo-1", "cmd-ok", saveApproval: false);
        Assert.False(secondCheck.RequiresApproval);
    }

    [Fact]
    public async Task SampleProjectService_CreatesWorkspaceAndFiles()
    {
        var store = new InMemoryProjectStore();
        var paths = new AppPaths(Path.Combine(_tempRoot, "appdata"));
        var sampleSvc = new SampleProjectService(store, paths);

        var result = await sampleSvc.CreateSampleProjectAsync();
        Assert.True(result.CreatedOnDisk);
        Assert.True(Directory.Exists(result.Project.RootPath));
        Assert.Equal(2, result.Project.Repositories.Count);
        Assert.Equal(3, result.Project.Environments.Count);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    private sealed class InMemoryProjectStore : IDevMasterStore
    {
        private readonly Dictionary<string, ProjectRecord> _projects = new(StringComparer.Ordinal);
        private readonly Dictionary<string, CommandApprovalRecord> _approvals = new(StringComparer.Ordinal);

        public Task<IReadOnlyList<ProjectRecord>> ListProjectsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProjectRecord>>(_projects.Values.ToList());

        public Task<ProjectRecord?> GetProjectAsync(string projectId, CancellationToken ct = default)
            => Task.FromResult(_projects.GetValueOrDefault(projectId));

        public Task<ProjectRecord> CreateProjectAsync(ProjectRecord project, CancellationToken ct = default)
        {
            _projects[project.Id] = project;
            return Task.FromResult(project);
        }

        public Task<ProjectRecord> UpdateProjectAsync(ProjectRecord project, int expectedRevision, CancellationToken ct = default) => throw new NotImplementedException();
        public Task DeleteProjectAsync(string projectId, int expectedRevision, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetProjectFavouriteAsync(string projectId, bool isFavourite, CancellationToken ct = default) => Task.CompletedTask;
        public Task TouchProjectOpenedAsync(string projectId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyDictionary<string, string>> GetToolPathOverridesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        public Task SetToolPathOverrideAsync(string toolId, string? executablePath, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyDictionary<string, string>> GetRepositoryPathOverridesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        public Task SetRepositoryPathOverrideAsync(string repositoryId, string? localPath, CancellationToken ct = default) => Task.CompletedTask;
        public Task<CommandApprovalRecord?> GetCommandApprovalAsync(string approvalKey, CancellationToken ct = default)
            => Task.FromResult(_approvals.GetValueOrDefault(approvalKey));
        public Task SaveCommandApprovalAsync(CommandApprovalRecord approval, CancellationToken ct = default)
        {
            _approvals[approval.ApprovalKey] = approval;
            return Task.CompletedTask;
        }
        public Task ClearCommandApprovalsAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DevelopmentProfile>> ListCustomProfilesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task SaveCustomProfileAsync(DevelopmentProfile profile, CancellationToken ct = default) => throw new NotImplementedException();
        public Task DeleteCustomProfileAsync(string profileId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertScanHistoryAsync(ScanHistoryEntry entry, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<ScanHistoryEntry>> ListScanHistoryAsync(int limit = 50, string? kindFilter = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertInstallationHistoryAsync(InstallationHistoryEntry entry, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<InstallationHistoryEntry>> ListInstallationHistoryAsync(int limit = 50, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(string PayloadJson, string FetchedAt)?> GetFeedCacheAsync(string toolId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SaveFeedCacheAsync(string toolId, string payloadJson, string fetchedAt, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(string PayloadJson, string FetchedAt)?> GetPackageMetadataCacheAsync(string cacheKey, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SavePackageMetadataCacheAsync(string cacheKey, string ecosystem, string packageName, string payloadJson, string fetchedAt, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<string?> GetAppSettingAsync(string key, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SaveAppSettingAsync(string key, string valueJson, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SaveToolDetectionsAsync(IReadOnlyList<DetectionResult> detections, string scannedAt, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<DetectionResult>> GetLatestToolDetectionsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task SaveRemediationPlanAsync(RemediationPlan plan, string planKind, CancellationToken ct = default) => throw new NotImplementedException();
        public Task UpdateRemediationActionAsync(string planId, PlanAction action, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
