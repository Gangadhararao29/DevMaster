using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DevMaster.Desktop.Controls;

public sealed record TerminalLineViewItem(string Stream, string Text)
{
    public Brush ForegroundBrush => Stream.ToLowerInvariant() switch
    {
        "stderr" => System.Windows.Application.Current?.TryFindResource("TerminalErrorBrush") as Brush ?? Brushes.Salmon,
        "system" => System.Windows.Application.Current?.TryFindResource("TerminalSystemBrush") as Brush ?? Brushes.LightSkyBlue,
        _ => System.Windows.Application.Current?.TryFindResource("TerminalForegroundBrush") as Brush ?? Brushes.WhiteSmoke
    };
}

public partial class TerminalOutput : UserControl
{
    public static readonly DependencyProperty LinesProperty =
        DependencyProperty.Register(nameof(Lines), typeof(IEnumerable), typeof(TerminalOutput), new PropertyMetadata(null, OnLinesChanged));

    public static readonly DependencyProperty AutoScrollProperty =
        DependencyProperty.Register(nameof(AutoScroll), typeof(bool), typeof(TerminalOutput), new PropertyMetadata(true));

    public static readonly DependencyProperty SearchQueryProperty =
        DependencyProperty.Register(nameof(SearchQuery), typeof(string), typeof(TerminalOutput), new PropertyMetadata(string.Empty, OnFilterChanged));

    private readonly List<TerminalLineViewItem> _visibleItems = [];
    private INotifyCollectionChanged? _observableSource;
    private int _clearedOffset;

    public IEnumerable? Lines
    {
        get => (IEnumerable?)GetValue(LinesProperty);
        set => SetValue(LinesProperty, value);
    }

    public bool AutoScroll
    {
        get => (bool)GetValue(AutoScrollProperty);
        set => SetValue(AutoScrollProperty, value);
    }

    public string SearchQuery
    {
        get => (string)GetValue(SearchQueryProperty);
        set => SetValue(SearchQueryProperty, value);
    }

    public TerminalOutput()
    {
        InitializeComponent();
    }

    private static void OnLinesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TerminalOutput control) return;
        if (control._observableSource is not null)
        {
            control._observableSource.CollectionChanged -= control.OnSourceCollectionChanged;
            control._observableSource = null;
        }

        control._clearedOffset = 0;
        if (e.NewValue is INotifyCollectionChanged incc)
        {
            control._observableSource = incc;
            incc.CollectionChanged += control.OnSourceCollectionChanged;
        }
        control.RefreshView();
    }

    private static void OnFilterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TerminalOutput control)
        {
            control.RefreshView();
        }
    }

    private void OnSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _clearedOffset = 0;
        }
        RefreshView();
    }

    private void RefreshView()
    {
        _visibleItems.Clear();
        if (Lines is not null)
        {
            var query = SearchQuery?.Trim();
            var idx = 0;
            foreach (var obj in Lines)
            {
                if (idx++ < _clearedOffset) continue;
                var item = obj as TerminalLineViewItem ?? new TerminalLineViewItem("stdout", obj?.ToString() ?? string.Empty);
                if (string.IsNullOrEmpty(query) || item.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    _visibleItems.Add(item);
                }
            }
        }

        OutputList.ItemsSource = null;
        OutputList.ItemsSource = _visibleItems;

        if (AutoScroll && _visibleItems.Count > 0)
        {
            OutputList.ScrollIntoView(_visibleItems[^1]);
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (_visibleItems.Count == 0) return;
        try
        {
            System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, _visibleItems.Select(l => l.Text)));
            CopyBtn.Content = "Copied";
        }
        catch
        {
            // Clipboard unavailable.
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (Lines is null) return;
        var count = 0;
        foreach (var _ in Lines) count++;
        _clearedOffset = count;
        RefreshView();
    }
}
