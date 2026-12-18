using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace DevMaster.Desktop.Controls;

public partial class PathPicker : UserControl
{
    public static readonly DependencyProperty SelectedPathProperty =
        DependencyProperty.Register(
            nameof(SelectedPath),
            typeof(string),
            typeof(PathPicker),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty FilterProperty =
        DependencyProperty.Register(nameof(Filter), typeof(string), typeof(PathPicker), new PropertyMetadata("Executables (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat|All files (*.*)|*.*"));

    public string SelectedPath
    {
        get => (string)GetValue(SelectedPathProperty);
        set => SetValue(SelectedPathProperty, value);
    }

    public string Filter
    {
        get => (string)GetValue(FilterProperty);
        set => SetValue(FilterProperty, value);
    }

    public PathPicker()
    {
        InitializeComponent();
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select File",
            Filter = Filter,
            Multiselect = false
        };
        if (!string.IsNullOrWhiteSpace(SelectedPath))
        {
            var dir = Path.GetDirectoryName(SelectedPath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                dialog.InitialDirectory = dir;
            }
        }
        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FileName))
        {
            SelectedPath = dialog.FileName;
        }
    }
}
