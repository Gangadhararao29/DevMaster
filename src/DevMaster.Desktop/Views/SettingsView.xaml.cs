using System.Windows;
using System.Windows.Controls;
using DevMaster.Desktop.ViewModels;

namespace DevMaster.Desktop.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
        {
            await vm.RefreshCommand.ExecuteAsync(null);
        }
    }
}
