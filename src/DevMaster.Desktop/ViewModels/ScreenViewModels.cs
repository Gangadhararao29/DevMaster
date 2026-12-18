using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMaster.Core.Enums;
using DevMaster.Desktop.Services;

namespace DevMaster.Desktop.ViewModels;

public sealed partial class OverviewViewModel : ObservableObject
{
    private readonly INavigationService _navigation;
    public OverviewViewModel(INavigationService navigation) => _navigation = navigation;

    [RelayCommand]
    private void OpenWorkspaces() => _navigation.Navigate(NavigationPageKey.Workspaces);

    [RelayCommand]
    private void OpenSystemDoctor() => _navigation.Navigate(NavigationPageKey.SystemDoctor);

    [RelayCommand]
    private void OpenProjectDoctor() => _navigation.Navigate(NavigationPageKey.ProjectDoctor);

    [RelayCommand]
    private void OpenSetupAssistant() => _navigation.Navigate(NavigationPageKey.SetupAssistant);
}

public sealed partial class WorkspacesViewModel : ObservableObject
{
    private readonly INavigationService _navigation;
    public WorkspacesViewModel(INavigationService navigation) => _navigation = navigation;

    [RelayCommand]
    private void OpenProjectWorkspace() => _navigation.Navigate(NavigationPageKey.ProjectWorkspace);

    [RelayCommand]
    private void OpenProjectEditor() => _navigation.Navigate(NavigationPageKey.ProjectEditor);
}

public sealed partial class ProjectWorkspaceViewModel : ObservableObject
{
    private readonly INavigationService _navigation;
    public ProjectWorkspaceViewModel(INavigationService navigation) => _navigation = navigation;

    [RelayCommand]
    private void OpenProjectEditor() => _navigation.Navigate(NavigationPageKey.ProjectEditor);

    [RelayCommand]
    private void OpenProjectDoctor() => _navigation.Navigate(NavigationPageKey.ProjectDoctor);
}

public sealed partial class ProjectEditorViewModel : ObservableObject;
public sealed partial class ActiveRunsViewModel : ObservableObject;
public sealed partial class SystemDoctorViewModel : ObservableObject;
public sealed partial class ProjectDoctorViewModel : ObservableObject;
public sealed partial class SetupAssistantViewModel : ObservableObject;
public sealed partial class ProfilesViewModel : ObservableObject;
public sealed partial class HistoryViewModel : ObservableObject;
public sealed partial class ReportsViewModel : ObservableObject;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IThemeService _themeService;
    private readonly INotificationService _notificationService;

    [ObservableProperty]
    private bool _isDarkTheme;

    public SettingsViewModel(IThemeService themeService, INotificationService notificationService)
    {
        _themeService = themeService;
        _notificationService = notificationService;
        _isDarkTheme = themeService.IsDarkTheme;
        _themeService.ThemeChanged += (_, dark) => IsDarkTheme = dark;
    }

    [RelayCommand]
    private void SetLightTheme()
    {
        _themeService.ApplyTheme("Light");
        _notificationService.Notify("Theme updated", "Switched to Light theme.", StatusTone.Success);
    }

    [RelayCommand]
    private void SetDarkTheme()
    {
        _themeService.ApplyTheme("Dark");
        _notificationService.Notify("Theme updated", "Switched to Dark theme.", StatusTone.Success);
    }
}
