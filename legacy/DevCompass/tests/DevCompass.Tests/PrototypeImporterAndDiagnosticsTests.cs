using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using DevCompass.App.Features.Storage;
using DevCompass.App.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DevCompass.Tests;

public sealed class PrototypeImporterAndDiagnosticsTests : IAsyncLifetime
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DevCompassM4Tests", Guid.NewGuid().ToString("N"));
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _token = null!;

    public async Task InitializeAsync()
    {
        _app = AppHostBuilder.BuildWebApplication(new DevCompassServerOptions
        {
            DataDirectory = _tempDir,
            UseKestrelLoopbackZero = true,
            UseEmbeddedUi = false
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
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PrototypeImporter_ConvertsAppsJsonWithReposEnvironmentsAndOthersSection()
    {
        const string prototypeJson = """
        {
          "apps": [
            {
              "name": "sample-app",
              "repos": {
                "frontend": "\"C:\\src\\sample-ui\"",
                "backend": "C:\\src\\sample-api",
                "sql": "C:\\src\\sample-sql"
              },
              "environments": {
                "prod": {
                  "url": "https://prod.example.com/sample",
                  "iisServer": "PRODWEB01",
                  "sqlServer": "PRODSQL01",
                  "database": "SampleDb",
                  "supportOwner": "Ops Team",
                  "password": "should-not-be-imported",
                  "access_token": "tok-abc",
                  "refreshToken": "ref-xyz",
                  "client_secret": "sec-123",
                  "connectionString": "Server=x;Password=y;",
                  "private_key": "pem-key"
                },
                "dev": {
                  "url": "https://dev.example.com/sample",
                  "iisServer": "DEVWEB01",
                  "sqlServer": "DEVSQL01",
                  "database": "SampleDb",
                  "customNote": "Sandbox only"
                }
              }
            }
          ]
        }
        """;

        var ok = PrototypeImporter.TryConvertPrototypeAppsJson(
            prototypeJson,
            out var converted,
            out var warnings,
            out var errors);

        Assert.True(ok);
        Assert.Empty(errors);
        Assert.NotNull(converted);
        Assert.Contains(warnings, w => w.Contains("Skipped secret-named field 'password'", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("Skipped secret-named field 'access_token'", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("Skipped secret-named field 'refreshToken'", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("Skipped secret-named field 'client_secret'", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("Skipped secret-named field 'connectionString'", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("Skipped secret-named field 'private_key'", StringComparison.Ordinal));

        var app = Assert.Single(converted.Applications);
        Assert.Equal("sample-app", app.Name);
        Assert.Equal(3, app.Repositories.Count);
        Assert.Contains(app.Repositories, r => r.Type == "frontend" && r.LocalPath == @"C:\src\sample-ui");
        Assert.Contains(app.Repositories, r => r.Type == "backend" && r.LocalPath == @"C:\src\sample-api");
        Assert.Contains(app.Repositories, r => r.Type == "sql" && r.LocalPath == @"C:\src\sample-sql");

        // Environments ordered dev -> prod
        Assert.Equal(["DEV", "PROD"], app.Environments.Select(e => e.Name).ToArray());
        Assert.False(app.Environments[0].IsProduction);
        Assert.True(app.Environments[1].IsProduction);

        var devOther = Assert.Single(app.Environments[0].Resources, r => r.Kind == "other");
        Assert.Equal("Sandbox only", devOther.Fields["customNote"]);

        var prodOther = Assert.Single(app.Environments[1].Resources, r => r.Kind == "other");
        Assert.Equal("Ops Team", prodOther.Fields["supportOwner"]);
        Assert.False(prodOther.Fields.ContainsKey("password"));
        Assert.False(prodOther.Fields.ContainsKey("access_token"));
        Assert.False(prodOther.Fields.ContainsKey("refreshToken"));
        Assert.False(prodOther.Fields.ContainsKey("client_secret"));
        Assert.False(prodOther.Fields.ContainsKey("connectionString"));
        Assert.False(prodOther.Fields.ContainsKey("private_key"));
    }

    [Fact]
    public async Task ImportEndpoint_AcceptsPrototypeAppsJson_MergeMode_AndClearsApprovals()
    {
        var storage = _app.Services.GetRequiredService<StorageService>();
        await storage.CreateApplicationAsync(1, new ApplicationRecord { Id = "existing-1", Name = "ExistingApp", RootPath = @"C:\src\existing" });
        await storage.SaveStateAsync(new UserState
        {
            CommandApprovals = new Dictionary<string, string> { ["cmd-1"] = "old-hash" }
        });

        const string prototypeJson = """
        {
          "apps": [
            {
              "name": "sample-app",
              "repos": { "backend": "C:\\src\\sample-api" },
              "environments": {
                "dev": { "url": "https://dev.example.com/sample", "extraFlag": "blue" }
              }
            }
          ]
        }
        """;

        var previewResp = await _client.PostAsJsonAsync("/api/import", new { rawJson = prototypeJson, apply = false, merge = true });
        Assert.Equal(HttpStatusCode.OK, previewResp.StatusCode);
        var preview = await previewResp.Content.ReadFromJsonAsync<ImportPreviewResult>();
        Assert.NotNull(preview);
        Assert.True(preview.IsValid);
        Assert.Equal(["sample-app"], preview.AddedApplications);

        var applyResp = await _client.PostAsJsonAsync("/api/import", new { rawJson = prototypeJson, apply = true, expectedRevision = 2, merge = true });
        Assert.Equal(HttpStatusCode.OK, applyResp.StatusCode);
        var updated = await applyResp.Content.ReadFromJsonAsync<AppConfig>();
        Assert.NotNull(updated);
        Assert.Equal(2, updated.Applications.Count);
        Assert.Contains(updated.Applications, a => a.Name == "ExistingApp");
        Assert.Contains(updated.Applications, a => a.Name == "sample-app");

        var state = await storage.GetStateAsync();
        Assert.Empty(state.CommandApprovals);
    }

    [Fact]
    public async Task DiagnosticsEndpoint_ReturnsVersionPathsAndNoSecrets()
    {
        var resp = await _client.GetAsync("/api/diagnostics");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        var body = await resp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(_token, body, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(body);
        var expectedVersion = typeof(AppHostBuilder).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(AppHostBuilder).Assembly.GetName().Version?.ToString()
            ?? "1.0.0";
        Assert.False(string.IsNullOrWhiteSpace(expectedVersion));
        Assert.Equal(expectedVersion, doc.RootElement.GetProperty("appVersion").GetString());
        Assert.Equal("M4", doc.RootElement.GetProperty("milestone").GetString());
        Assert.Equal(_tempDir, doc.RootElement.GetProperty("dataDirectory").GetString());
        Assert.True(doc.RootElement.GetProperty("tools").GetArrayLength() >= 6);
    }
}
