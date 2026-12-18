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

public sealed partial class SystemDoctorViewModel : ObservableObject;
public sealed partial class ProjectDoctorViewModel : ObservableObject;
public sealed partial class SetupAssistantViewModel : ObservableObject;
public sealed partial class ProfilesViewModel : ObservableObject;
public sealed partial class HistoryViewModel : ObservableObject;
public sealed partial class ReportsViewModel : ObservableObject;
