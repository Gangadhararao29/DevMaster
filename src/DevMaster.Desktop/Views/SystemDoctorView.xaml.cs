using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DevMaster.Desktop.ViewModels;

namespace DevMaster.Desktop.Views;

public partial class SystemDoctorView : UserControl
{
    private UniformGrid? _toolsGrid;

    public SystemDoctorView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateResponsiveLayout(RootScrollViewer.ActualWidth);
        if (DataContext is SystemDoctorViewModel vm && vm.FilteredTools.Count == 0)
        {
            await vm.ScanCommand.ExecuteAsync(null);
        }
    }

    private void OnToolsGridLoaded(object sender, RoutedEventArgs e)
    {
        _toolsGrid = sender as UniformGrid;
        UpdateResponsiveLayout(RootScrollViewer.ActualWidth);
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
    }

    private void UpdateResponsiveLayout(double availableWidth)
    {
        if (availableWidth <= 0)
        {
            return;
        }

        MetricsGrid.Columns = availableWidth >= 900 ? 4 : 2;

        if (availableWidth < 860)
        {
            HealthCol.Width = new GridLength(1, GridUnitType.Star);
            SplitSpacerCol.Width = new GridLength(0);
            PathCol.Width = new GridLength(0);
            SplitSpacerRow.Height = new GridLength(12);
            Grid.SetColumn(PathCard, 0);
            Grid.SetRow(PathCard, 2);
            Grid.SetColumnSpan(PathCard, 3);
        }
        else
        {
            HealthCol.Width = new GridLength(1, GridUnitType.Star);
            SplitSpacerCol.Width = new GridLength(12);
            PathCol.Width = new GridLength(1, GridUnitType.Star);
            SplitSpacerRow.Height = new GridLength(0);
            Grid.SetColumn(PathCard, 2);
            Grid.SetRow(PathCard, 0);
            Grid.SetColumnSpan(PathCard, 1);
        }

        if (_toolsGrid is not null)
        {
            _toolsGrid.Columns = availableWidth switch
            {
                >= 1120 => 3,
                >= 700 => 2,
                _ => 1
            };
        }
    }
}
