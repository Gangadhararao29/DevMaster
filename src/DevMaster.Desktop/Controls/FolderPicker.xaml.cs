using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace DevMaster.Desktop.Controls;

public partial class FolderPicker : UserControl
{
    public static readonly DependencyProperty SelectedPathProperty =
        DependencyProperty.Register(
            nameof(SelectedPath),
            typeof(string),
            typeof(FolderPicker),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty DialogTitleProperty =
        DependencyProperty.Register(nameof(DialogTitle), typeof(string), typeof(FolderPicker), new PropertyMetadata("Select Folder"));

    public string SelectedPath
    {
        get => (string)GetValue(SelectedPathProperty);
        set => SetValue(SelectedPathProperty, value);
    }

    public string DialogTitle
    {
        get => (string)GetValue(DialogTitleProperty);
        set => SetValue(DialogTitleProperty, value);
    }

    public FolderPicker()
    {
        InitializeComponent();
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = DialogTitle,
            Multiselect = false
        };
        if (!string.IsNullOrWhiteSpace(SelectedPath) && Directory.Exists(SelectedPath))
        {
            dialog.InitialDirectory = Path.GetFullPath(SelectedPath);
        }
        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            SelectedPath = dialog.FolderName;
        }
    }
}
