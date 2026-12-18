using System.Windows;
using System.Windows.Controls;
using DevMaster.Desktop.ViewModels;

namespace DevMaster.Desktop.Views;

public partial class ProjectDoctorView : UserControl
{
    public ProjectDoctorView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ProjectDoctorViewModel vm && vm.SavedProjects.Count == 0)
        {
            await vm.InitializeCommand.ExecuteAsync(null);
        }
    }
}
