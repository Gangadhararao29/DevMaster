using System.Windows;
using System.Windows.Controls;
using DevMaster.Desktop.ViewModels;

namespace DevMaster.Desktop.Views;

public partial class WorkspacesView : UserControl
{
    public WorkspacesView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is WorkspacesViewModel vm && vm.FilteredProjects.Count == 0)
        {
            await vm.LoadProjectsCommand.ExecuteAsync(null);
        }
    }
}
