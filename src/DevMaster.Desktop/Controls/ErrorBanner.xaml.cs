using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DevMaster.Core.Enums;

namespace DevMaster.Desktop.Controls;

public partial class ErrorBanner : UserControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(ErrorBanner), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty MessageProperty =
        DependencyProperty.Register(nameof(Message), typeof(string), typeof(ErrorBanner), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ToneProperty =
        DependencyProperty.Register(nameof(Tone), typeof(StatusTone), typeof(ErrorBanner), new PropertyMetadata(StatusTone.Danger));

    public static readonly DependencyProperty CanDismissProperty =
        DependencyProperty.Register(nameof(CanDismiss), typeof(bool), typeof(ErrorBanner), new PropertyMetadata(false));

    public static readonly DependencyProperty DismissCommandProperty =
        DependencyProperty.Register(nameof(DismissCommand), typeof(ICommand), typeof(ErrorBanner), new PropertyMetadata(null));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public StatusTone Tone
    {
        get => (StatusTone)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public bool CanDismiss
    {
        get => (bool)GetValue(CanDismissProperty);
        set => SetValue(CanDismissProperty, value);
    }

    public ICommand? DismissCommand
    {
        get => (ICommand?)GetValue(DismissCommandProperty);
        set => SetValue(DismissCommandProperty, value);
    }

    public ErrorBanner()
    {
        InitializeComponent();
    }
}
