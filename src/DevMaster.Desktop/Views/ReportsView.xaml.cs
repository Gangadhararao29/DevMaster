using System.Windows;
using System.Windows.Controls;
using DevMaster.Desktop.ViewModels;

namespace DevMaster.Desktop.Views;

public partial class ReportsView : UserControl
{
    public ReportsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ReportsViewModel vm)
        {
            await vm.InitializeCommand.ExecuteAsync(null);
        }
    }
}
