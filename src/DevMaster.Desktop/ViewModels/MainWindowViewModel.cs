using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Common;
using DevMaster.Core.Enums;
using DevMaster.Core.Interfaces;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly INavigationService _navigationService;
    private readonly IThemeService _themeService;
    private readonly INotificationService _notificationService;
    private readonly IDesktopSettingsService _settingsService;
    private readonly IRunTracker _runTracker;
    private readonly IDevMasterStore _store;
    private readonly WorkspaceSessionState _session;
    private readonly UnifiedPaletteProvider _paletteProvider;
    private readonly Func<NavigationPageKey, ObservableObject> _viewModelFactory;

    private DesktopSettings _settings = new();

    [ObservableProperty]
    private ObservableObject? _currentViewModel;

    [ObservableProperty]
    private NavigationPageKey _currentPageKey = NavigationPageKey.Overview;

    [ObservableProperty]
    private string _currentPageTitle = "Overview";

    [ObservableProperty]
    private string _currentPageDescription = string.Empty;

    [ObservableProperty]
    private bool _isNavigationCollapsed;

    [ObservableProperty]
    private bool _isDarkTheme;

    [ObservableProperty]
    private string _statusMessage = "Ready";

    [ObservableProperty]
    private string _currentProjectLabel = "No project selected";

    [ObservableProperty]
    private int _activeProcessCount;

    [ObservableProperty]
    private string _globalSearchQuery = string.Empty;

    [ObservableProperty]
    private bool _hasActiveNotification;

    [ObservableProperty]
    private string _notificationTitle = string.Empty;

    [ObservableProperty]
    private string _notificationText = string.Empty;

    [ObservableProperty]
    private StatusTone _notificationTone = StatusTone.Info;

    [ObservableProperty]
    private int _notificationCount;

    [ObservableProperty]
    private bool _isNotificationHistoryOpen;

    public string AppVersion => $"v{DevMasterInfo.Version}";

    public INotificationService Notifications => _notificationService;

    public event EventHandler? CommandPaletteRequested;

    public MainWindowViewModel(
        INavigationService navigationService,
        IThemeService themeService,
        INotificationService notificationService,
        IDesktopSettingsService settingsService,
        IRunTracker runTracker,
        IDevMasterStore store,
        WorkspaceSessionState session,
        UnifiedPaletteProvider paletteProvider,
        Func<NavigationPageKey, ObservableObject> viewModelFactory)
    {
        _navigationService = navigationService;
        _themeService = themeService;
        _notificationService = notificationService;
        _settingsService = settingsService;
        _runTracker = runTracker;
        _store = store;
        _session = session;
        _paletteProvider = paletteProvider;
        _viewModelFactory = viewModelFactory;

        _navigationService.Navigated += OnNavigated;
        _themeService.ThemeChanged += (_, dark) =>
        {
            IsDarkTheme = dark;
            SyncNotificationBanner();
            OnPropertyChanged(nameof(NotificationTitle));
            OnPropertyChanged(nameof(NotificationText));
            OnPropertyChanged(nameof(NotificationTone));
        };
        _notificationService.BannerChanged += (_, _) => SyncNotificationBanner();
        _runTracker.ActiveRunsChanged += (_, _) =>
        {
            ActiveProcessCount = _runTracker.ActiveRunCount;
            if (!HasActiveNotification)
            {
                StatusMessage = ActiveProcessCount > 0
                    ? $"{ActiveProcessCount} {(ActiveProcessCount == 1 ? "process" : "processes")} running"
                    : "Ready";
            }
        };
        _session.PropertyChanged += async (_, e) =>
        {
            if (e.PropertyName == nameof(WorkspaceSessionState.SelectedProjectId))
            {
                await RefreshCurrentProjectLabelAsync();
            }
        };
    }

    public async Task InitializeAsync(DesktopSettings settings)
    {
        _settings = settings;
        IsNavigationCollapsed = settings.IsNavigationCollapsed;
        _themeService.ApplyTheme(settings.Theme);
        IsDarkTheme = _themeService.IsDarkTheme;
        ActiveProcessCount = _runTracker.ActiveRunCount;

        if (!string.IsNullOrWhiteSpace(settings.LastSelectedProjectId))
        {
            _session.SelectedProjectId = settings.LastSelectedProjectId;
        }
        await _paletteProvider.RefreshProjectsCacheAsync();
        await RefreshCurrentProjectLabelAsync();

        if (string.Equals(settings.StartupPageBehavior, "RestoreLast", StringComparison.OrdinalIgnoreCase) &&
            _navigationService.TryNavigateByName(settings.LastSelectedPage))
        {
            return;
        }

        _navigationService.Navigate(NavigationPageKey.Overview);
        await Task.CompletedTask;
    }

    public async Task SaveShellStateAsync(double width, double height, double left, double top, bool isMaximized)
    {
        _settings.Theme = _themeService.CurrentThemeName;
        _settings.LastSelectedPage = CurrentPageKey.ToString();
        _settings.LastSelectedProjectId = _session.SelectedProjectId;
        _settings.IsNavigationCollapsed = IsNavigationCollapsed;
        _settings.IsMaximized = isMaximized;
        if (!double.IsNaN(width) && !double.IsNaN(height) &&
            !double.IsNaN(left) && !double.IsNaN(top) &&
            width >= 800 && height >= 550)
        {
            _settings.WindowWidth = width;
            _settings.WindowHeight = height;
            _settings.WindowLeft = left;
            _settings.WindowTop = top;
        }

        await _settingsService.SaveAsync(_settings).ConfigureAwait(false);
    }

    [RelayCommand]
    private void Navigate(NavigationPageKey pageKey)
    {
        _navigationService.Navigate(pageKey);
    }

    [RelayCommand]
    private void ToggleNavigation()
    {
        IsNavigationCollapsed = !IsNavigationCollapsed;
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        _themeService.ToggleTheme();
        _settings.Theme = _themeService.CurrentThemeName;
        _ = _settingsService.SaveAsync(_settings);
    }

    [RelayCommand]
    private void OpenCommandPalette()
    {
        CommandPaletteRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void DismissNotification()
    {
        _notificationService.DismissBanner();
    }

    [RelayCommand]
    private void ToggleNotificationHistory()
    {
        IsNotificationHistoryOpen = !IsNotificationHistoryOpen;
    }

    [RelayCommand]
    private void ClearNotificationHistory()
    {
        _notificationService.ClearHistory();
        SyncNotificationBanner();
    }

    [RelayCommand]
    private void OpenCurrentProject()
    {
        _navigationService.Navigate(
            string.IsNullOrWhiteSpace(_session.SelectedProjectId)
                ? NavigationPageKey.Workspaces
                : NavigationPageKey.ProjectWorkspace);
    }

    [RelayCommand]
    private void OpenActiveRuns()
    {
        _navigationService.Navigate(NavigationPageKey.ActiveRuns);
    }

    private void OnNavigated(object? sender, NavigationPageKey pageKey)
    {
        CurrentPageKey = pageKey;
        var descriptor = _navigationService.CurrentDescriptor;
        CurrentPageTitle = descriptor.Title;
        CurrentPageDescription = descriptor.Description;
        CurrentViewModel = _viewModelFactory(pageKey);
        _settings.LastSelectedPage = pageKey.ToString();
    }

    private void SyncNotificationBanner()
    {
        var active = _notificationService.ActiveBanner;
        HasActiveNotification = active is not null;
        NotificationTitle = active?.Title ?? string.Empty;
        NotificationText = active?.Message ?? string.Empty;
        NotificationTone = active?.Tone ?? StatusTone.Info;
        NotificationCount = _notificationService.History.Count;

        if (active is not null)
        {
            StatusMessage = string.IsNullOrWhiteSpace(active.Title) ? active.Message : active.Title;
        }
        else
        {
            StatusMessage = ActiveProcessCount > 0
                ? $"{ActiveProcessCount} {(ActiveProcessCount == 1 ? "process" : "processes")} running"
                : "Ready";
        }
    }

    private async Task RefreshCurrentProjectLabelAsync()
    {
        if (string.IsNullOrWhiteSpace(_session.SelectedProjectId))
        {
            CurrentProjectLabel = "No project selected";
            return;
        }

        try
        {
            var proj = await _store.GetProjectAsync(_session.SelectedProjectId);
            CurrentProjectLabel = proj?.Name ?? "No project selected";
        }
        catch
        {
            CurrentProjectLabel = "No project selected";
        }
    }
}
