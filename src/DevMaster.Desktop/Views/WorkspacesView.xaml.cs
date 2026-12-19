using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DevMaster.Desktop.ViewModels;

namespace DevMaster.Desktop.Views;

public partial class WorkspacesView : UserControl
{
    private UniformGrid? _projectsGrid;

    public WorkspacesView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateGridColumns(ProjectsScrollViewer.ActualWidth);
        if (DataContext is WorkspacesViewModel vm && vm.FilteredProjects.Count == 0)
        {
            await vm.LoadProjectsCommand.ExecuteAsync(null);
        }
    }

    private void OnProjectsGridLoaded(object sender, RoutedEventArgs e)
    {
        _projectsGrid = sender as UniformGrid;
        UpdateGridColumns(ProjectsScrollViewer.ActualWidth);
    }

    private void OnProjectsAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateGridColumns(e.NewSize.Width);
    }

    private void UpdateGridColumns(double availableWidth)
    {
        if (_projectsGrid is null || availableWidth <= 0)
        {
            return;
        }

        _projectsGrid.Columns = availableWidth switch
        {
            >= 1120 => 3,
            >= 700 => 2,
            _ => 1
        };
    }
}
