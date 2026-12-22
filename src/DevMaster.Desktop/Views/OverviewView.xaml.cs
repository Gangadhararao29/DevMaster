using System.Windows;
using System.Windows.Controls;
using DevMaster.Desktop.ViewModels;

namespace DevMaster.Desktop.Views;

public partial class OverviewView : UserControl
{
    public OverviewView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is OverviewViewModel vm)
        {
            await vm.LoadDashboardCommand.ExecuteAsync(null);
        }
    }

    private void OnViewSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < 760;
        KpiGrid.Columns = compact ? 2 : 4;

        if (compact)
        {
            ContentSpacerCol.Width = new GridLength(0);
            ContentRightCol.Width = new GridLength(0);
            Grid.SetColumn(RightColumnPanel, 0);
            Grid.SetRow(RightColumnPanel, 1);
            RightColumnPanel.Margin = new Thickness(0, 16, 0, 0);
        }
        else
        {
            ContentSpacerCol.Width = new GridLength(16);
            ContentRightCol.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(RightColumnPanel, 2);
            Grid.SetRow(RightColumnPanel, 0);
            RightColumnPanel.Margin = new Thickness(0);
        }
    }
}
