using System.Windows;
using Wpf.Ui.Controls;

namespace DevMaster.Desktop.Controls;

public partial class ApprovalDialog : FluentWindow
{
    public ApprovalDialog(
        string title,
        string description,
        string commandText,
        string workingDirectory,
        string? warningText = null,
        string approveLabel = "Approve & Run")
    {
        InitializeComponent();
        TitleText.Text = title;
        DescriptionText.Text = description;
        PreviewControl.CommandText = commandText;
        PreviewControl.WorkingDirectory = workingDirectory;
        WarningText.Text = warningText ?? string.Empty;
        WarningText.Visibility = string.IsNullOrWhiteSpace(warningText) ? Visibility.Collapsed : Visibility.Visible;
        ApproveBtn.Content = approveLabel;
    }

    private void OnApproveClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
