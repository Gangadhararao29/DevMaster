using System.Windows;
using Wpf.Ui.Controls;

namespace DevMaster.Desktop.Controls;

public partial class IdePickerDialog : FluentWindow
{
    public string SelectedIde { get; private set; } = "vsCode";

    public IdePickerDialog(string repositoryName, string currentIde)
    {
        InitializeComponent();
        HeaderText.Text = $"Open '{repositoryName}' in IDE";

        switch (currentIde?.Trim().ToLowerInvariant())
        {
            case "vs":
            case "visualstudio":
                VsRadio.IsChecked = true;
                break;
            case "terminal":
                TerminalRadio.IsChecked = true;
                break;
            default:
                VsCodeRadio.IsChecked = true;
                break;
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        SelectedIde = VsRadio.IsChecked == true
            ? "visualStudio"
            : TerminalRadio.IsChecked == true
                ? "terminal"
                : "vsCode";

        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
