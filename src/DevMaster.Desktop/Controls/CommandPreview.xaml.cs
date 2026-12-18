using System.Windows;
using System.Windows.Controls;

namespace DevMaster.Desktop.Controls;

public partial class CommandPreview : UserControl
{
    public static readonly DependencyProperty CommandTextProperty =
        DependencyProperty.Register(nameof(CommandText), typeof(string), typeof(CommandPreview), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty WorkingDirectoryProperty =
        DependencyProperty.Register(nameof(WorkingDirectory), typeof(string), typeof(CommandPreview), new PropertyMetadata(string.Empty));

    public string CommandText
    {
        get => (string)GetValue(CommandTextProperty);
        set => SetValue(CommandTextProperty, value);
    }

    public string WorkingDirectory
    {
        get => (string)GetValue(WorkingDirectoryProperty);
        set => SetValue(WorkingDirectoryProperty, value);
    }

    public CommandPreview()
    {
        InitializeComponent();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(CommandText))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(CommandText);
            CopyButton.Content = "Copied";
        }
        catch
        {
            // Clipboard access may fail in locked sessions.
        }
    }
}
