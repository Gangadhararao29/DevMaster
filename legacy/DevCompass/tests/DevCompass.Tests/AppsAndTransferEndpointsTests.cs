using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DevCompass.App.Features.Storage;
using DevCompass.App.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DevCompass.Tests;

public sealed class AppsAndTransferEndpointsTests : IAsyncLifetime
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DevCompassM2ApiTests", Guid.NewGuid().ToString("N"));
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _token = null!;

    private sealed class StubFolderPicker(string? path) : IFolderPicker
    {
        public Task<string?> PickFolderAsync(string? initialPath, CancellationToken cancellationToken = default)
            => Task.FromResult(path);
    }

    public async Task InitializeAsync()
    {
        _app = AppHostBuilder.BuildWebApplication(new DevCompassServerOptions
        {
            DataDirectory = _tempDir,
            UseKestrelLoopbackZero = true,
            UseEmbeddedUi = false,
            FolderPickerOverride = new StubFolderPicker(@"C:\src\sample-api")
        });

        await _app.StartAsync();
        var port = AppHostBuilder.GetRequiredBoundPort(_app);
        _token = _app.Services.GetRequiredService<SessionTokenProvider>().Token;
        _client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        _client.DefaultRequestHeaders.Add(RequestSecurityMiddleware.TokenHeaderName, _token);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Ignore cleanup contention.
            }
        }
    }

    [Fact]
    public async Task FullApplicationLifecycle_SurvivesRestartAndDetectsStaleRevision()
    {
        var initialLoad = await _client.GetFromJsonAsync<ConfigLoadResult>("/api/config");
        Assert.NotNull(initialLoad);
        Assert.False(initialLoad.IsCorrupt);
        Assert.NotNull(initialLoad.Config);

        var appRecord = new ApplicationRecord
        {
            Id = Guid.NewGuid().ToString("D"),
            Name = "Sample App",
            Description = "E2E test app",
            Tags = ["api", "ui"],
            RootPath = @"C:\src",
            Repositories =
            [
                new RepositoryRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "Backend",
                    Type = "backend",
                    GitHubUrl = "https://github.com/example-org/sample-api",
                    DefaultBranch = "main",
                    LocalPath = @"C:\src\sample-api",
                    Ide = "visualStudio"
                }
            ],
            Environments =
            [
                new EnvironmentRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "DEV",
                    Order = 1,
                    IsProduction = false,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Id = Guid.NewGuid().ToString("D"),
                            Kind = "url",
                            Label = "Site",
                            Fields = new Dictionary<string, string> { ["url"] = "https://dev.example.com", ["role"] = "site" }
                        }
                    ]
                }
            ]
        };

        var createResp = await _client.PostAsJsonAsync("/api/applications", new
        {
            expectedRevision = initialLoad.Config.Revision,
            application = appRecord
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var createdConfig = await createResp.Content.ReadFromJsonAsync<AppConfig>();
        Assert.NotNull(createdConfig);
        Assert.Equal(2, createdConfig.Revision);

        // Stale revision returns 409 Conflict.
        appRecord.Description = "Updated with stale rev";
        var staleResp = await _client.PutAsJsonAsync($"/api/applications/{appRecord.Id}", new
        {
            expectedRevision = 1,
            application = appRecord
        });
        Assert.Equal(HttpStatusCode.Conflict, staleResp.StatusCode);

        // Valid revision succeeds.
        appRecord.Description = "Updated cleanly";
        var updateResp = await _client.PutAsJsonAsync($"/api/applications/{appRecord.Id}", new
        {
            expectedRevision = createdConfig.Revision,
            application = appRecord
        });
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);

        // Export and re-import preview.
        var exportResp = await _client.GetAsync("/api/export");
        Assert.Equal(HttpStatusCode.OK, exportResp.StatusCode);
        var exportedJson = await exportResp.Content.ReadAsStringAsync();

        var previewResp = await _client.PostAsJsonAsync("/api/import", new { rawJson = exportedJson, apply = false });
        Assert.Equal(HttpStatusCode.OK, previewResp.StatusCode);
        var preview = await previewResp.Content.ReadFromJsonAsync<ImportPreviewResult>();
        Assert.NotNull(preview);
        Assert.True(preview.IsValid);
        Assert.Equal(1, preview.UnchangedCount);

        // Restart host and verify data survives.
        await _app.DisposeAsync();
        _client.Dispose();

        _app = AppHostBuilder.BuildWebApplication(new DevCompassServerOptions
        {
            DataDirectory = _tempDir,
            UseKestrelLoopbackZero = true,
            UseEmbeddedUi = false
        });
        await _app.StartAsync();
        var port2 = AppHostBuilder.GetRequiredBoundPort(_app);
        _token = _app.Services.GetRequiredService<SessionTokenProvider>().Token;
        _client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port2}") };
        _client.DefaultRequestHeaders.Add(RequestSecurityMiddleware.TokenHeaderName, _token);

        var afterRestart = await _client.GetFromJsonAsync<ConfigLoadResult>("/api/config");
        Assert.NotNull(afterRestart?.Config);
        var persisted = Assert.Single(afterRestart.Config.Applications);
        Assert.Equal("Updated cleanly", persisted.Description);
    }

    [Fact]
    public async Task FolderDialogAndStateEndpoints_RoundTripSuccessfully()
    {
        var dialogResp = await _client.PostAsJsonAsync("/api/dialogs/folder", new { initialPath = "" });
        Assert.Equal(HttpStatusCode.OK, dialogResp.StatusCode);
        using var dialogJson = JsonDocument.Parse(await dialogResp.Content.ReadAsStringAsync());
        Assert.False(dialogJson.RootElement.GetProperty("cancelled").GetBoolean());
        Assert.Equal(@"C:\src\sample-api", dialogJson.RootElement.GetProperty("path").GetString());

        var putState = await _client.PutAsJsonAsync("/api/state", new UserState
        {
            Theme = "dark",
            Favourites = ["app-1"],
            RecentApplicationIds = ["app-1"]
        });
        Assert.Equal(HttpStatusCode.OK, putState.StatusCode);

        var getState = await _client.GetFromJsonAsync<UserState>("/api/state");
        Assert.NotNull(getState);
        Assert.Equal("dark", getState.Theme);
        Assert.Equal(["app-1"], getState.Favourites);
    }
}
