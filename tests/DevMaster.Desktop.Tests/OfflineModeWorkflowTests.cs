using System.Net;
using System.Net.Http;
using DevMaster.Application.Dependencies;
using DevMaster.Core.Common;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Desktop.Services;
using DevMaster.Desktop.ViewModels;
using DevMaster.Infrastructure.Dependencies;
using DevMaster.Infrastructure.Detection;
using DevMaster.Infrastructure.Feeds;
using DevMaster.Infrastructure.Health;
using DevMaster.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace DevMaster.Desktop.Tests;

public sealed class OfflineModeWorkflowTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ServiceProvider _provider;

    public OfflineModeWorkflowTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-offline-{Guid.NewGuid():N}");
        _provider = App.BuildServiceProvider(new AppPaths(_tempDir));
    }

    [Fact]
    public async Task ProfilesCheck_UsesSavedOfflinePreferenceAndDoesNotRequestReleaseFeeds()
    {
        await SetOfflinePreferenceAsync();
        using var requestHandler = new CountingHttpHandler();
        using var httpClient = new HttpClient(requestHandler);
        var scanner = CreateScanner(httpClient);
        var viewModel = new ProfilesViewModel(
            _provider.GetRequiredService<IDevelopmentProfileService>(),
            scanner,
            _provider.GetRequiredService<IOfflineModeProvider>(),
            _provider.GetRequiredService<IFilePicker>(),
            _provider.GetRequiredService<INavigationService>(),
            _provider.GetRequiredService<INotificationService>(),
            _provider.GetRequiredService<WorkspaceSessionState>());

        await viewModel.LoadProfilesAsync();
        await viewModel.CheckWorkstationAsync();

        Assert.NotNull(viewModel.ValidationReport);
        Assert.Equal(0, requestHandler.RequestCount);
    }

    [Fact]
    public async Task ReportGeneration_UsesSavedOfflinePreferenceForFeedsAndPackageMetadata()
    {
        await SetOfflinePreferenceAsync();
        var projectPath = Path.Combine(_tempDir, "offline-project");
        Directory.CreateDirectory(projectPath);
        await File.WriteAllTextAsync(
            Path.Combine(projectPath, "package.json"),
            """{"name":"offline-project","version":"1.0.0","dependencies":{"left-pad":"1.3.0"}}""");

        var store = _provider.GetRequiredService<IDevMasterStore>();
        await store.CreateProjectAsync(new ProjectRecord
        {
            Id = "offline-project",
            Name = "Offline Project",
            RootPath = projectPath
        });

        using var requestHandler = new CountingHttpHandler();
        using var httpClient = new HttpClient(requestHandler);
        var scanner = CreateScanner(httpClient);
        var dependencyAnalyzer = new ProjectDependencyAnalyzer(
            new PackageMetadataService(store, httpClient),
            store,
            new ManifestDependencyParser(),
            new SecurityAuditService());
        var viewModel = new ReportsViewModel(
            scanner,
            _provider.GetRequiredService<IOfflineModeProvider>(),
            _provider.GetRequiredService<IProjectAnalyzer>(),
            dependencyAnalyzer,
            _provider.GetRequiredService<IDevelopmentProfileService>(),
            store,
            _provider.GetRequiredService<IManifestExporter>(),
            _provider.GetRequiredService<IFilePicker>(),
            _provider.GetRequiredService<IClipboardService>(),
            _provider.GetRequiredService<INavigationService>(),
            _provider.GetRequiredService<INotificationService>(),
            _provider.GetRequiredService<AppPaths>());

        await viewModel.InitializeAsync();
        viewModel.SelectedProject = Assert.Single(viewModel.Projects);
        viewModel.IncludeProject = true;
        viewModel.IncludeDependencies = true;
        await viewModel.GeneratePreviewAsync();

        Assert.False(string.IsNullOrWhiteSpace(viewModel.PreviewContent));
        Assert.Equal(0, requestHandler.RequestCount);
    }

    private async Task SetOfflinePreferenceAsync()
    {
        var settings = _provider.GetRequiredService<IDesktopSettingsService>();
        var current = await settings.LoadAsync();
        current.OfflineMode = true;
        await settings.SaveAsync(current);
    }

    private ToolScanner CreateScanner(HttpClient httpClient)
    {
        var store = _provider.GetRequiredService<IDevMasterStore>();
        return new ToolScanner(
            new ToolCatalogue(),
            store,
            new EnvironmentHealthService(),
            new VersionFeedService(store, httpClient));
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private sealed class CountingHttpHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }
}
