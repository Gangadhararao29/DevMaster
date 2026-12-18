using System.Net;
using System.Reflection;
using DevCompass.App.Features.Apps;
using DevCompass.App.Features.Discovery;
using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Runs;
using DevCompass.App.Features.Storage;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Serilog;

namespace DevCompass.App.Host;

public sealed class DevCompassServerOptions
{
    public string? DataDirectory { get; init; }
    public string? FixedTokenForTests { get; init; }
    public bool UseKestrelLoopbackZero { get; init; } = true;
    public bool AllowPortlessLoopbackHost { get; init; }
    public bool UseEmbeddedUi { get; init; } = true;
    public IFolderPicker? FolderPickerOverride { get; init; }
    public IProcessStarter? ProcessStarterOverride { get; init; }
}

public static class AppHostBuilder
{
    public static WebApplication BuildWebApplication(
        DevCompassServerOptions? serverOptions = null,
        string[]? args = null)
    {
        serverOptions ??= new DevCompassServerOptions();

        var paths = new AppPaths(serverOptions.DataDirectory);
        paths.EnsureCreated();

        var builder = WebApplication.CreateBuilder(args ?? []);

        if (serverOptions.UseKestrelLoopbackZero)
        {
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Listen(IPAddress.Loopback, 0);
            });
        }

        var logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                path: Path.Combine(paths.LogsDirectory, "devcompass-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true)
            .CreateLogger();

        builder.Host.UseSerilog(logger, dispose: true);

        var tokenProvider = new SessionTokenProvider(serverOptions.FixedTokenForTests);

        builder.Services.AddSingleton(paths);
        builder.Services.AddSingleton(tokenProvider);
        builder.Services.AddSingleton<StorageService>();
        builder.Services.AddSingleton<IFolderPicker>(serverOptions.FolderPickerOverride ?? new WinFormsFolderPicker());
        builder.Services.AddSingleton<IProcessStarter>(serverOptions.ProcessStarterOverride ?? new SystemProcessStarter());
        builder.Services.AddSingleton<ToolDetector>();
        builder.Services.AddSingleton<LaunchService>();
        builder.Services.AddSingleton<ProjectDiscoveryService>();
        builder.Services.AddSingleton<RepositoryReadmeService>();
        builder.Services.AddSingleton<RunCommandBuilder>();
        builder.Services.AddSingleton<RunManager>();
        builder.Services.AddSingleton<IRunTracker>(sp => sp.GetRequiredService<RunManager>());
        builder.Services.AddProblemDetails();

        var app = builder.Build();

        int? GetBoundPort()
        {
            var addressesFeature = app.Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>();

            var firstAddress = addressesFeature?.Addresses.FirstOrDefault();
            if (firstAddress is not null && Uri.TryCreate(firstAddress, UriKind.Absolute, out var uri))
            {
                return uri.Port;
            }

            return null;
        }

        app.UseMiddleware<RequestSecurityMiddleware>(
            tokenProvider,
            new RequestSecurityOptions
            {
                GetBoundPort = GetBoundPort,
                AllowPortlessLoopbackHost = serverOptions.AllowPortlessLoopbackHost
            });

        var startedAtUtc = DateTimeOffset.UtcNow;

        app.MapGet("/api/health", () =>
        {
            var version = typeof(Program).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? typeof(Program).Assembly.GetName().Version?.ToString()
                ?? "0.1.0";

            return Results.Ok(new
            {
                app = "DevCompass",
                version,
                milestone = "M4",
                port = GetBoundPort(),
                dataDirectory = paths.DataDirectory,
                startedAtUtc
            });
        });

        app.MapAppsEndpoints();
        app.MapStateAndTransferEndpoints();
        app.MapLaunchEndpoints();
        app.MapDiscoveryEndpoints();
        app.MapRunsEndpoints();
        app.MapDiagnosticsEndpoints();

        if (serverOptions.UseEmbeddedUi)
        {
            app.UseEmbeddedUi();
        }

        return app;
    }

    public static int GetRequiredBoundPort(WebApplication app)
    {
        var addressesFeature = app.Services
            .GetRequiredService<IServer>()
            .Features
            .Get<IServerAddressesFeature>();

        var firstAddress = addressesFeature?.Addresses.FirstOrDefault();
        if (firstAddress is null || !Uri.TryCreate(firstAddress, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("Kestrel did not report a bound loopback port.");
        }

        return uri.Port;
    }
}
