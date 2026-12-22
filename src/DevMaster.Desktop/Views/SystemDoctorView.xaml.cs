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
        UpdateResponsiveLayout(RootScrollViewer.ActualWidth);
        if (DataContext is SystemDoctorViewModel vm && vm.FilteredTools.Count == 0)
        {
            await vm.ScanCommand.ExecuteAsync(null);
        }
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

        // Hide lower-priority DataGrid columns on narrow viewports
        var showSecondaryColumns = availableWidth >= 880;
        SourceColumn.Visibility = showSecondaryColumns ? Visibility.Visible : Visibility.Collapsed;
        LocationColumn.Visibility = availableWidth >= 740 ? Visibility.Visible : Visibility.Collapsed;

        if (availableWidth < 860)
        {
            HealthCol.Width = new GridLength(1, GridUnitType.Star);
            SplitSpacerCol.Width = new GridLength(0);
            PathCol.Width = new GridLength(0);
            SplitSpacerRow.Height = new GridLength(16);
            Grid.SetColumn(PathCard, 0);
            Grid.SetRow(PathCard, 2);
            Grid.SetColumnSpan(PathCard, 3);
        }
        else
        {
            HealthCol.Width = new GridLength(1, GridUnitType.Star);
            SplitSpacerCol.Width = new GridLength(16);
            PathCol.Width = new GridLength(1, GridUnitType.Star);
            SplitSpacerRow.Height = new GridLength(0);
            Grid.SetColumn(PathCard, 2);
            Grid.SetRow(PathCard, 0);
            Grid.SetColumnSpan(PathCard, 1);
        }
    }
}
