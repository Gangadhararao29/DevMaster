using System.Windows;
using System.Windows.Controls;
using DevMaster.Desktop.ViewModels;

namespace DevMaster.Desktop.Views;

public partial class ProfilesView : UserControl
{
    public ProfilesView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ProfilesViewModel vm && vm.Profiles.Count == 0)
        {
            await vm.LoadProfilesCommand.ExecuteAsync(null);
        }
    }
}
