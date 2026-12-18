using System.Windows;
using Wpf.Ui.Controls;

namespace DevMaster.Desktop.Controls;

public partial class ConfirmDialog : FluentWindow
{
    public string DialogTitle { get; }
    public bool IsDangerous { get; }

    public ConfirmDialog(string title, string message, string confirmLabel = "Confirm", bool isDangerous = false)
    {
        DialogTitle = title;
        IsDangerous = isDangerous;
        DataContext = this;
        InitializeComponent();

        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmBtn.Content = confirmLabel;
        ConfirmBtn.Style = (Style)FindResource(isDangerous ? "DestructiveButtonStyle" : "PrimaryButtonStyle");
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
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
