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
        UpdateResponsiveLayout(ProjectsScrollViewer.ActualWidth);
        if (DataContext is WorkspacesViewModel vm && vm.FilteredProjects.Count == 0)
        {
            await vm.LoadProjectsCommand.ExecuteAsync(null);
        }
    }

    private void OnProjectsGridLoaded(object sender, RoutedEventArgs e)
    {
        _projectsGrid = sender as UniformGrid;
        UpdateResponsiveLayout(ProjectsScrollViewer.ActualWidth);
    }

    private void OnProjectsAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
    }

    private void OnProjectRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsWithinButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (DataContext is WorkspacesViewModel vm && vm.SelectedProject is not null)
        {
            vm.OpenWorkspaceCommand.Execute(vm.SelectedProject);
        }
    }

    private void OnMoreActionsClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu is not null)
        {
            btn.ContextMenu.DataContext = btn.DataContext;
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.IsOpen = true;
        }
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
                Visual or Visual3D => VisualTreeHelper.GetParent(source),
                FrameworkContentElement contentElement => contentElement.Parent,
                ContentElement contentElement => ContentOperations.GetParent(contentElement),
                _ => LogicalTreeHelper.GetParent(source)
            };
        }

        return false;
    }

    private void UpdateResponsiveLayout(double availableWidth)
    {
        if (availableWidth <= 0)
        {
            return;
        }

        LastOpenedColumn.Visibility = availableWidth >= 820 ? Visibility.Visible : Visibility.Collapsed;
        TechColumn.Visibility = availableWidth >= 700 ? Visibility.Visible : Visibility.Collapsed;

        if (_projectsGrid is not null)
        {
            _projectsGrid.Columns = availableWidth switch
            {
                >= 1120 => 3,
                >= 700 => 2,
                _ => 1
            };
        }
    }
}
