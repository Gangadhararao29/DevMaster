using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DevCompass.App.Features.Discovery;
using DevCompass.App.Features.Storage;
using DevCompass.App.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DevCompass.Tests;

public sealed class RepositoryReadmeTests : IAsyncLifetime
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DevCompassReadmeTests", Guid.NewGuid().ToString("N"));
    private readonly string _dataDir;
    private readonly string _workspaceRoot;
    private readonly string _outsideSecret;
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private HttpClient _unauthenticatedClient = null!;

    public RepositoryReadmeTests()
    {
        _dataDir = Path.Combine(_tempDir, "data");
        _workspaceRoot = Path.Combine(_tempDir, "project-root");
        _outsideSecret = Path.Combine(_tempDir, "outside-secret.md");
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_workspaceRoot);
        await File.WriteAllTextAsync(_outsideSecret, "# SECRET");
        await File.WriteAllBytesAsync(Path.Combine(_tempDir, "outside.png"), [137, 80, 78, 71]);

        _app = AppHostBuilder.BuildWebApplication(new DevCompassServerOptions
        {
            DataDirectory = _dataDir,
            UseKestrelLoopbackZero = true,
            UseEmbeddedUi = false
        });

        await _app.StartAsync();
        var port = AppHostBuilder.GetRequiredBoundPort(_app);
        var token = _app.Services.GetRequiredService<SessionTokenProvider>().Token;
        _client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        _client.DefaultRequestHeaders.Add(RequestSecurityMiddleware.TokenHeaderName, token);
        _unauthenticatedClient = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        _unauthenticatedClient.Dispose();
        await _app.DisposeAsync();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ReadmeEndpoints_EnforceAuthDiscoveryAndContainment()
    {
        var repoWithReadme = Path.Combine(_workspaceRoot, "api");
        var repoEmptyReadme = Path.Combine(_workspaceRoot, "worker");
        var repoNoReadme = Path.Combine(_workspaceRoot, "shared");
        var repoMissingDir = Path.Combine(_workspaceRoot, "missing-dir");

        Directory.CreateDirectory(Path.Combine(repoWithReadme, "docs"));
        Directory.CreateDirectory(repoEmptyReadme);
        Directory.CreateDirectory(repoNoReadme);

        await File.WriteAllTextAsync(Path.Combine(repoWithReadme, "README.md"), "# API Service\n\n[Install](docs/install.md)");
        await File.WriteAllTextAsync(Path.Combine(repoWithReadme, "docs", "install.md"), "# Install\n\nRun `dotnet run`.");
        await File.WriteAllTextAsync(Path.Combine(repoWithReadme, "docs", "secret.txt"), "not markdown");
        await File.WriteAllBytesAsync(Path.Combine(repoWithReadme, "docs", "arch.png"), [137, 80, 78, 71, 13, 10, 26, 10]);
        await File.WriteAllTextAsync(Path.Combine(repoWithReadme, "docs", "diagram.svg"), "<svg><script>alert(1)</script></svg>");
        await File.WriteAllTextAsync(Path.Combine(repoEmptyReadme, "Readme.md"), "   \n");

        var storage = _app.Services.GetRequiredService<StorageService>();
        var created = await storage.CreateApplicationAsync(1, new ApplicationRecord
        {
            Id = "app-readme",
            Name = "Readme App",
            RootPath = _workspaceRoot,
            Repositories =
            [
                new RepositoryRecord { Id = "repo-api", Name = "API", LocalPath = "api" },
                new RepositoryRecord { Id = "repo-worker", Name = "Worker", LocalPath = "worker" },
                new RepositoryRecord { Id = "repo-shared", Name = "Shared", LocalPath = "shared" },
                new RepositoryRecord { Id = "repo-missing", Name = "Missing", LocalPath = "missing-dir" }
            ]
        });
        Assert.Single(created.Applications);

        // Unauthenticated call is rejected with 401.
        using (var unauth = await _unauthenticatedClient.GetAsync("/api/repositories/repo-api/readme"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);
        }

        // Default README discovery returns content without leaking raw disk path.
        var readmeRes = await _client.GetFromJsonAsync<RepositoryReadmeResponse>("/api/repositories/repo-api/readme");
        Assert.NotNull(readmeRes);
        Assert.Equal("README.md", readmeRes.FileName);
        Assert.Equal("README.md", readmeRes.RelativePath);
        Assert.False(readmeRes.IsEmpty);
        Assert.Contains("# API Service", readmeRes.Content, StringComparison.Ordinal);

        // Empty README returns 200 with isEmpty = true.
        var emptyRes = await _client.GetFromJsonAsync<RepositoryReadmeResponse>("/api/repositories/repo-worker/readme");
        Assert.NotNull(emptyRes);
        Assert.True(emptyRes.IsEmpty);

        // Missing README returns 404.
        using (var missingReadme = await _client.GetAsync("/api/repositories/repo-shared/readme"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingReadme.StatusCode);
        }

        // Missing repository folder returns 404.
        using (var missingDir = await _client.GetAsync("/api/repositories/repo-missing/readme"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingDir.StatusCode);
        }

        // Unknown repository ID returns 404.
        using (var unknownRepo = await _client.GetAsync("/api/repositories/does-not-exist/readme"))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknownRepo.StatusCode);
        }

        // Relative Markdown doc inside repo succeeds.
        var subDoc = await _client.GetFromJsonAsync<RepositoryReadmeResponse>(
            "/api/repositories/repo-api/readme?path=docs/install.md");
        Assert.NotNull(subDoc);
        Assert.Equal("install.md", subDoc.FileName);
        Assert.Equal("docs/install.md", subDoc.RelativePath);
        Assert.Contains("# Install", subDoc.Content, StringComparison.Ordinal);

        // Path traversal, absolute paths, and non-Markdown files are rejected.
        foreach (var badDocPath in new[]
        {
            "../outside-secret.md",
            "docs/../../outside-secret.md",
            _outsideSecret,
            "docs/secret.txt"
        })
        {
            using var resp = await _client.GetAsync(
                $"/api/repositories/repo-api/readme?path={Uri.EscapeDataString(badDocPath)}");
            Assert.True(
                resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest,
                $"Expected 403 or 400 for '{badDocPath}', got {resp.StatusCode}");
        }

        // Valid relative image returns image bytes; traversal & SVG are rejected.
        using (var imgResp = await _client.GetAsync("/api/repositories/repo-api/readme-asset?path=docs/arch.png"))
        {
            Assert.Equal(HttpStatusCode.OK, imgResp.StatusCode);
            Assert.Equal("image/png", imgResp.Content.Headers.ContentType?.MediaType);
        }

        foreach (var badAssetPath in new[]
        {
            "../outside.png",
            "../../outside.png",
            "docs/diagram.svg",
            "docs/secret.txt"
        })
        {
            using var resp = await _client.GetAsync(
                $"/api/repositories/repo-api/readme-asset?path={Uri.EscapeDataString(badAssetPath)}");
            Assert.True(
                resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest,
                $"Expected 403 or 400 for asset '{badAssetPath}', got {resp.StatusCode}");
        }

        // Unused path reference suppression.
        Assert.False(Directory.Exists(repoMissingDir));
    }
}
