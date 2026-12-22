using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using DevMaster.Application.Analysis;
using DevMaster.Application.Discovery;
using DevMaster.Application.Export;
using DevMaster.Application.History;
using DevMaster.Application.Planning;
using DevMaster.Application.Profiles;
using DevMaster.Application.Projects;
using DevMaster.Application.Runs;
using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Validation;
using DevMaster.Desktop.Services;
using DevMaster.Desktop.ViewModels;
using DevMaster.Infrastructure.Dependencies;
using DevMaster.Infrastructure.Detection;
using DevMaster.Infrastructure.Diagnostics;
using DevMaster.Infrastructure.Feeds;
using DevMaster.Infrastructure.Health;
using DevMaster.Infrastructure.Launch;
using DevMaster.Infrastructure.Logging;
using DevMaster.Infrastructure.Persistence;
using DevMaster.Infrastructure.Runs;
using DevMaster.Infrastructure.WinGet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace DevMaster.Desktop;

public partial class App : System.Windows.Application
{
    private ServiceProvider? _serviceProvider;
    private SingleInstanceManager? _singleInstance;
    private SystemTrayService? _trayService;
    private Serilog.Core.Logger? _serilogLogger;

    public IServiceProvider Services => _serviceProvider
        ?? throw new InvalidOperationException("Application services are not initialized.");

    public static ServiceProvider BuildServiceProvider(AppPaths? pathsOverride = null)
    {
        var services = new ServiceCollection();
        var paths = pathsOverride ?? new AppPaths();
        paths.EnsureCreated();

        var serilogLogger = LoggingSetup.CreateFileLogger(paths);
        services.AddSingleton(serilogLogger);
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddSerilog(serilogLogger, dispose: false);
        });

        services.AddSingleton(paths);
        services.AddSingleton<IDesktopSettingsService, DesktopSettingsService>();
        services.AddSingleton<IOfflineModeProvider, SavedOfflineModeProvider>();
        services.AddSingleton<IDevMasterStore, DevMasterSqliteStore>();
        services.AddSingleton<IConfigTransferService, ConfigTransferService>();

        services.AddSingleton<IProjectDiscoveryService, ProjectDiscoveryService>();
        services.AddSingleton<IRepositoryReadmeService, RepositoryReadmeService>();
        services.AddSingleton<IRunCommandBuilder, RunCommandBuilder>();
        services.AddSingleton<ISampleProjectService, SampleProjectService>();
        services.AddSingleton<ILaunchToolDetector, LaunchToolDetector>();
        services.AddSingleton<ILaunchService, LaunchService>();
        services.AddSingleton<RunManager>();
        services.AddSingleton<IRunManager>(sp => sp.GetRequiredService<RunManager>());
        services.AddSingleton<IRunTracker>(sp => sp.GetRequiredService<RunManager>());
        services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
        services.AddSingleton<SystemTrayService>();

        // Phase 5 Dev Doctor Services
        services.AddSingleton<IToolCatalogue, ToolCatalogue>();
        services.AddSingleton<IVersionFeedService, VersionFeedService>();
        services.AddSingleton<IVersionCatalogProvider, VersionCatalogService>();
        services.AddSingleton<IDiagnosticCommandService, DiagnosticCommandService>();
        services.AddSingleton<IEnvironmentHealthService, EnvironmentHealthService>();
        services.AddSingleton<IToolScanner, ToolScanner>();
        services.AddSingleton<IWorkstationScanService, WorkstationScanService>();
        services.AddSingleton<IProjectAnalyzer, ProjectAnalyzer>();
        services.AddSingleton<IPackageMetadataService, PackageMetadataService>();
        services.AddSingleton<IManifestDependencyParser, DevMaster.Application.Dependencies.ManifestDependencyParser>();
        services.AddSingleton<ISecurityAuditService, SecurityAuditService>();
        services.AddSingleton<IProjectDependencyAnalyzer, ProjectDependencyAnalyzer>();
        services.AddSingleton<IDependencyExecutionService, DependencyExecutionService>();
        services.AddSingleton<IPlanGenerator, PlanGenerator>();
        services.AddSingleton<IWinGetActionExecutor, WinGetActionExecutor>();
        services.AddSingleton<IDevelopmentProfileService, DevelopmentProfileService>();
        services.AddSingleton<IManifestExporter, ManifestExporter>();
        services.AddSingleton<IScanComparisonService, ScanComparisonService>();

        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<INotificationService, NotificationService>();
        services.AddSingleton<ICommandPaletteService, CommandPaletteService>();
        services.AddSingleton<WpfDialogPickerService>();
        services.AddSingleton<IFolderPicker>(sp => sp.GetRequiredService<WpfDialogPickerService>());
        services.AddSingleton<IFilePicker>(sp => sp.GetRequiredService<WpfDialogPickerService>());
        services.AddSingleton<IClipboardService, WpfClipboardService>();
        services.AddSingleton<IDialogService, WpfDialogService>();
        services.AddSingleton<WorkspaceSessionState>();
        services.AddSingleton<UnifiedPaletteProvider>();

        services.AddSingleton<OverviewViewModel>();
        services.AddSingleton<WorkspacesViewModel>();
        services.AddSingleton<ProjectWorkspaceViewModel>();
        services.AddSingleton<ProjectEditorViewModel>();
        services.AddSingleton<ActiveRunsViewModel>();
        services.AddSingleton<SystemDoctorViewModel>();
        services.AddSingleton<ProjectDoctorViewModel>();
        services.AddSingleton<SetupAssistantViewModel>();
        services.AddSingleton<ProfilesViewModel>();
        services.AddSingleton<HistoryViewModel>();
        services.AddSingleton<ReportsViewModel>();
        services.AddSingleton<SettingsViewModel>();

        services.AddSingleton<Func<NavigationPageKey, ObservableObject>>(sp => key => key switch
        {
            NavigationPageKey.Overview => sp.GetRequiredService<OverviewViewModel>(),
            NavigationPageKey.Workspaces => sp.GetRequiredService<WorkspacesViewModel>(),
            NavigationPageKey.ProjectWorkspace => sp.GetRequiredService<ProjectWorkspaceViewModel>(),
            NavigationPageKey.ProjectEditor => sp.GetRequiredService<ProjectEditorViewModel>(),
            NavigationPageKey.ActiveRuns => sp.GetRequiredService<ActiveRunsViewModel>(),
            NavigationPageKey.SystemDoctor => sp.GetRequiredService<SystemDoctorViewModel>(),
            NavigationPageKey.ProjectDoctor => sp.GetRequiredService<ProjectDoctorViewModel>(),
            NavigationPageKey.SetupAssistant => sp.GetRequiredService<SetupAssistantViewModel>(),
            NavigationPageKey.Profiles => sp.GetRequiredService<ProfilesViewModel>(),
            NavigationPageKey.History => sp.GetRequiredService<HistoryViewModel>(),
            NavigationPageKey.Reports => sp.GetRequiredService<ReportsViewModel>(),
            NavigationPageKey.Settings => sp.GetRequiredService<SettingsViewModel>(),
            _ => sp.GetRequiredService<OverviewViewModel>()
        });

        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnCurrentDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        _singleInstance = new SingleInstanceManager();
        if (!_singleInstance.TryAcquireOrNotifyExisting())
        {
            Shutdown(0);
            return;
        }

        try
        {
            _serviceProvider = BuildServiceProvider();
            _serilogLogger = _serviceProvider.GetRequiredService<Serilog.Core.Logger>();
            _serilogLogger.Information("DevMaster startup beginning; version {Version}", DevMasterInfo.Version);

            var settingsService = _serviceProvider.GetRequiredService<IDesktopSettingsService>();
            var settings = await settingsService.LoadAsync();

            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.RestoreBoundsFromSettings(settings);

            var viewModel = _serviceProvider.GetRequiredService<MainWindowViewModel>();
            await viewModel.InitializeAsync(settings);

            _singleInstance.StartPipeServer(() =>
            {
                Dispatcher.Invoke(() => mainWindow.ActivateFromTrayOrExternal());
            });

            _trayService = _serviceProvider.GetRequiredService<SystemTrayService>();
            _trayService.Initialize(mainWindow, async () =>
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    mainWindow.Close();
                    if (!mainWindow.IsVisible || ShutdownMode == ShutdownMode.OnExplicitShutdown)
                    {
                        Shutdown();
                    }
                });
            });

            mainWindow.Show();
            _serilogLogger.Information("DevMaster main window started successfully.");
        }
        catch (Exception ex)
        {
            _serilogLogger?.Fatal(ex, "DevMaster failed during startup.");
            System.Windows.MessageBox.Show(
                $"DevMaster could not start: {ex.Message}",
                "DevMaster",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        _serilogLogger?.Fatal(e.Exception, "DevMaster encountered an unhandled UI exception.");
    }

    private void OnCurrentDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            _serilogLogger?.Fatal(ex, "DevMaster encountered an unhandled process exception.");
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _serilogLogger?.Fatal(e.Exception, "DevMaster encountered an unhandled task exception.");
        e.SetObserved();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        try
        {
            if (_serviceProvider is not null)
            {
                var runTracker = _serviceProvider.GetService<IRunTracker>();
                if (runTracker is not null && runTracker.ActiveRunCount > 0)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await runTracker.StopAllAsync(cts.Token);
                }

                _serilogLogger?.Information("DevMaster shutdown completed.");
                await _serviceProvider.DisposeAsync();
            }
        }
        catch
        {
            // Best-effort shutdown cleanup.
        }
        finally
        {
            _trayService?.Dispose();
            _singleInstance?.Dispose();
            _serilogLogger?.Dispose();
            base.OnExit(e);
        }
    }
}
