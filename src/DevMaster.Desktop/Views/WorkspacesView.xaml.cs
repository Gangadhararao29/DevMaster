using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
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

    private void OnProjectCardMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border card)
        {
            return;
        }

        if (IsWithinButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (DataContext is WorkspacesViewModel vm)
        {
            vm.OpenWorkspaceCommand.Execute(card.DataContext);
        }
    }

    private static bool IsWithinButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is Button)
            {
                return true;
            }

            source = source switch
            {
                System.Windows.Media.Visual or Visual3D => VisualTreeHelper.GetParent(source),
                FrameworkContentElement contentElement => contentElement.Parent,
                System.Windows.ContentElement contentElement => System.Windows.ContentOperations.GetParent(contentElement),
                _ => LogicalTreeHelper.GetParent(source)
            };
        }

        return false;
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
