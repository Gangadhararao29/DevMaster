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
        UpdateResponsiveLayout(LayoutGrid.ActualWidth);
        if (DataContext is ProfilesViewModel vm && vm.Profiles.Count == 0)
        {
            await vm.LoadProfilesCommand.ExecuteAsync(null);
        }
    }

    private void OnLayoutSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
    }

    private void UpdateResponsiveLayout(double availableWidth)
    {
        if (availableWidth <= 0)
        {
            return;
        }

        var isStacked = availableWidth < 820;
        if (isStacked)
        {
            LeftColumn.Width = new GridLength(1, GridUnitType.Star);
            MiddleColumn.Width = new GridLength(0);
            RightColumn.Width = new GridLength(0);

            TopRow.Height = GridLength.Auto;
            SpacerRow.Height = new GridLength(12);
            BottomRow.Height = new GridLength(1, GridUnitType.Star);

            ProfilesListContainer.MaxHeight = 230;
            Grid.SetColumn(DetailScrollViewer, 0);
            Grid.SetRow(DetailScrollViewer, 2);
            Grid.SetColumnSpan(DetailScrollViewer, 3);
        }
        else
        {
            LeftColumn.Width = new GridLength(300);
            MiddleColumn.Width = new GridLength(12);
            RightColumn.Width = new GridLength(1, GridUnitType.Star);

            TopRow.Height = new GridLength(1, GridUnitType.Star);
            SpacerRow.Height = new GridLength(0);
            BottomRow.Height = GridLength.Auto;

            ProfilesListContainer.MaxHeight = double.PositiveInfinity;
            Grid.SetColumn(DetailScrollViewer, 2);
            Grid.SetRow(DetailScrollViewer, 0);
            Grid.SetColumnSpan(DetailScrollViewer, 1);
        }
    }
}
