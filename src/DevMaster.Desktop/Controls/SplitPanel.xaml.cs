using System.Windows;
using System.Windows.Controls;

namespace DevMaster.Desktop.Controls;

public partial class SplitPanel : UserControl
{
    public static readonly DependencyProperty LeftContentProperty =
        DependencyProperty.Register(nameof(LeftContent), typeof(object), typeof(SplitPanel), new PropertyMetadata(null));

    public static readonly DependencyProperty RightContentProperty =
        DependencyProperty.Register(nameof(RightContent), typeof(object), typeof(SplitPanel), new PropertyMetadata(null));

    public static readonly DependencyProperty LeftWidthProperty =
        DependencyProperty.Register(nameof(LeftWidth), typeof(GridLength), typeof(SplitPanel), new PropertyMetadata(new GridLength(1, GridUnitType.Star)));

    public static readonly DependencyProperty RightWidthProperty =
        DependencyProperty.Register(nameof(RightWidth), typeof(GridLength), typeof(SplitPanel), new PropertyMetadata(new GridLength(1, GridUnitType.Star)));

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

    public GridLength LeftWidth
    {
        get => (GridLength)GetValue(LeftWidthProperty);
        set => SetValue(LeftWidthProperty, value);
    }

    public GridLength RightWidth
    {
        get => (GridLength)GetValue(RightWidthProperty);
        set => SetValue(RightWidthProperty, value);
    }

    public SplitPanel()
    {
        InitializeComponent();
    }
}
