using System.Windows;
using System.Windows.Controls;
using DevMaster.Core.Enums;

namespace DevMaster.Desktop.Controls;

public partial class VersionComparison : UserControl
{
    public static readonly DependencyProperty CurrentVersionProperty =
        DependencyProperty.Register(nameof(CurrentVersion), typeof(string), typeof(VersionComparison), new PropertyMetadata("—"));

    public static readonly DependencyProperty TargetVersionProperty =
        DependencyProperty.Register(nameof(TargetVersion), typeof(string), typeof(VersionComparison), new PropertyMetadata("—"));

    public static readonly DependencyProperty CompatibilityLabelProperty =
        DependencyProperty.Register(nameof(CompatibilityLabel), typeof(string), typeof(VersionComparison), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty CompatibilityToneProperty =
        DependencyProperty.Register(nameof(CompatibilityTone), typeof(StatusTone), typeof(VersionComparison), new PropertyMetadata(StatusTone.Neutral));

    public string CurrentVersion
    {
        get => (string)GetValue(CurrentVersionProperty);
        set => SetValue(CurrentVersionProperty, value);
    }

    public string TargetVersion
    {
        get => (string)GetValue(TargetVersionProperty);
        set => SetValue(TargetVersionProperty, value);
    }

    public string CompatibilityLabel
    {
        get => (string)GetValue(CompatibilityLabelProperty);
        set => SetValue(CompatibilityLabelProperty, value);
    }

    public StatusTone CompatibilityTone
    {
        get => (StatusTone)GetValue(CompatibilityToneProperty);
        set => SetValue(CompatibilityToneProperty, value);
    }

    public VersionComparison()
    {
        InitializeComponent();
    }
}
