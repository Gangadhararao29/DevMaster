using System.Windows;
using System.Windows.Controls;
using DevMaster.Desktop.ViewModels;

namespace DevMaster.Desktop.Views;

public partial class ActiveRunsView : UserControl
{
    public ActiveRunsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ActiveRunsViewModel vm)
        {
            vm.RefreshRunsCommand.Execute(null);
        }
    }
}
