using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace DevMaster.Desktop.Controls;

[ContentProperty(nameof(LeftContent))]
public partial class FilterBar : UserControl
{
    public static readonly DependencyProperty LeftContentProperty =
        DependencyProperty.Register(nameof(LeftContent), typeof(object), typeof(FilterBar), new PropertyMetadata(null));

    public static readonly DependencyProperty RightContentProperty =
        DependencyProperty.Register(nameof(RightContent), typeof(object), typeof(FilterBar), new PropertyMetadata(null));

    public object? LeftContent
    {
        get => GetValue(LeftContentProperty);
        set => SetValue(LeftContentProperty, value);
    }

    public object? RightContent
    {
        get => GetValue(RightContentProperty);
        set => SetValue(RightContentProperty, value);
    }

    public FilterBar()
    {
        InitializeComponent();
    }
}
