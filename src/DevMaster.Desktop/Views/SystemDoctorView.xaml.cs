using System.Windows;
using System.Windows.Controls;
using DevMaster.Desktop.ViewModels;

namespace DevMaster.Desktop.Views;

public partial class SystemDoctorView : UserControl
{
    public SystemDoctorView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is SystemDoctorViewModel vm && vm.FilteredTools.Count == 0)
        {
            await vm.ScanCommand.ExecuteAsync(null);
        }
    }
}
