using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DevCompass.App.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DevCompass.Tests;

public sealed class HostSecurityAndEmbeddedUiTests : IAsyncLifetime
{
    private readonly string _tempDataDir = Path.Combine(Path.GetTempPath(), "DevCompassTests", Guid.NewGuid().ToString("N"));
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private int _port;
    private string _token = null!;

    public async Task InitializeAsync()
    {
        _app = AppHostBuilder.BuildWebApplication(new DevCompassServerOptions
        {
            DataDirectory = _tempDataDir,
            UseKestrelLoopbackZero = true,
            UseEmbeddedUi = true
        });

        await _app.StartAsync();
        _port = AppHostBuilder.GetRequiredBoundPort(_app);
        _token = _app.Services.GetRequiredService<SessionTokenProvider>().Token;
        _client = new HttpClient
        {
            BaseAddress = new Uri($"http://127.0.0.1:{_port}")
        };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();

        if (Directory.Exists(_tempDataDir))
        {
            try
            {
                Directory.Delete(_tempDataDir, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup contention.
            }
        }
    }

    [Fact]
    public async Task EmbeddedIndex_IsServedWithStrictSecurityHeaders()
    {
        using var response = await _client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);

        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("<div id=\"app\"></div>", html, StringComparison.Ordinal);

        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        var csp = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unsafe-eval", csp, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SpaRoute_FallsBackToIndex_WhileUnknownApiRouteReturns404()
    {
        using var spaResponse = await _client.GetAsync("/runs");
        Assert.Equal(HttpStatusCode.OK, spaResponse.StatusCode);
        Assert.Equal("text/html", spaResponse.Content.Headers.ContentType?.MediaType);

        using var apiRequest = new HttpRequestMessage(HttpMethod.Get, "/api/does-not-exist");
        apiRequest.Headers.Add(RequestSecurityMiddleware.TokenHeaderName, _token);
        using var apiResponse = await _client.SendAsync(apiRequest);
        Assert.Equal(HttpStatusCode.NotFound, apiResponse.StatusCode);
    }

    [Fact]
    public async Task ApiHealth_WithoutToken_IsRejectedWith401ProblemDetails()
    {
        using var response = await _client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(401, problem.Status);
    }

    [Fact]
    public async Task ApiHealth_WithWrongToken_IsRejectedWith401()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add(RequestSecurityMiddleware.TokenHeaderName, "wrong-token");

        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ApiHealth_WithValidToken_ReturnsHostMetadataWithoutLeakingToken()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add(RequestSecurityMiddleware.TokenHeaderName, _token);
        request.Headers.Add("Origin", $"http://127.0.0.1:{_port}");

        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));

        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(_token, body, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(body);
        Assert.Equal("DevCompass", json.RootElement.GetProperty("app").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("milestone").GetString()));
        Assert.Equal(_port, json.RootElement.GetProperty("port").GetInt32());
        Assert.Equal(_tempDataDir, json.RootElement.GetProperty("dataDirectory").GetString());
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://127.0.0.1:1")]
    [InlineData("null")]
    public async Task ApiHealth_WithUnexpectedOrigin_IsRejectedWith403(string origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add(RequestSecurityMiddleware.TokenHeaderName, _token);
        request.Headers.TryAddWithoutValidation("Origin", origin);

        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Request_WithUnexpectedHost_IsRejectedWith403()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add(RequestSecurityMiddleware.TokenHeaderName, _token);
        request.Headers.Host = "evil.example:8080";

        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ApiHealth_WithCrossSiteFetchMetadata_IsRejectedWith403()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add(RequestSecurityMiddleware.TokenHeaderName, _token);
        request.Headers.Add("Sec-Fetch-Site", "cross-site");

        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
