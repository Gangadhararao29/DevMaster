using System.Windows;
using System.Windows.Controls;
using DevMaster.Desktop.ViewModels;

namespace DevMaster.Desktop.Views;

public partial class ProjectEditorView : UserControl
{
    public ProjectEditorView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ProjectEditorViewModel vm)
        {
            await vm.LoadCommand.ExecuteAsync(null);
        }
    }
}
