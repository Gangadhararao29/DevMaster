using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace DevMaster.Desktop.Controls;

public partial class TagControl : UserControl
{
    public static readonly DependencyProperty TagsProperty =
        DependencyProperty.Register(nameof(Tags), typeof(IEnumerable), typeof(TagControl), new PropertyMetadata(null));

    public IEnumerable? Tags
    {
        get => (IEnumerable?)GetValue(TagsProperty);
        set => SetValue(TagsProperty, value);
    }

    public TagControl()
    {
        InitializeComponent();
    }
}
