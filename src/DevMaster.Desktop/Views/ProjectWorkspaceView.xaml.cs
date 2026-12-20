using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using DevMaster.Desktop.Services;
using DevMaster.Desktop.ViewModels;

namespace DevMaster.Desktop.Views;

public partial class ProjectWorkspaceView : UserControl
{
    private bool _subscribed;

    public ProjectWorkspaceView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ProjectWorkspaceViewModel vm)
        {
            if (!_subscribed)
            {
                _subscribed = true;
                vm.ReadmeRendered += OnReadmeRendered;
            }
            if (vm.LatestRenderedDocument is not null)
            {
                AttachDocumentSafely(vm.LatestRenderedDocument);
            }
            await vm.LoadActiveProjectCommand.ExecuteAsync(null);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ProjectWorkspaceViewModel vm && _subscribed)
        {
            vm.ReadmeRendered -= OnReadmeRendered;
            _subscribed = false;
        }
        MarkdownScrollViewer.Document = null;
    }

    private void OnReadmeRendered(object? sender, MarkdownRenderOutput output)
    {
        AttachDocumentSafely(output.Document);
    }

    private void AttachDocumentSafely(FlowDocument document)
    {
        try
        {
            if (MarkdownScrollViewer.Document == document)
            {
                return;
            }

            if (LogicalTreeHelper.GetParent(document) is FlowDocumentScrollViewer previousViewer &&
                previousViewer != MarkdownScrollViewer)
            {
                previousViewer.Document = null;
            }

            MarkdownScrollViewer.Document = document;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"README document attachment failed: {ex}");
        }
    }

    private void OnOutlineSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox lb || lb.SelectedItem is not MarkdownOutlineItem item)
        {
            return;
        }

        var doc = MarkdownScrollViewer.Document;
        if (doc is null) return;

        foreach (var block in doc.Blocks)
        {
            if (block is Paragraph p && string.Equals(p.Tag as string, item.ElementTag, StringComparison.Ordinal))
            {
                p.BringIntoView();
                break;
            }
        }
    }
}
