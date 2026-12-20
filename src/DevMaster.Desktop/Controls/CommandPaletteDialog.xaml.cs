using System.Windows;
using System.Windows.Input;
using DevMaster.Desktop.Services;
using Wpf.Ui.Controls;

namespace DevMaster.Desktop.Controls;

public partial class CommandPaletteDialog : FluentWindow
{
    private readonly ICommandPaletteService _paletteService;
    private IReadOnlyList<CommandPaletteItem> _items = [];
    private Window? _ownerWindow;
    private bool _isClosing;

    public CommandPaletteItem? SelectedCommand { get; private set; }

    public CommandPaletteDialog(ICommandPaletteService paletteService, string? initialQuery = null)
    {
        _paletteService = paletteService;
        InitializeComponent();

        if (!string.IsNullOrWhiteSpace(initialQuery))
        {
            QueryBox.Text = initialQuery;
        }

        // Hook TextBox text changes via SearchBox's InputBox.
        QueryBox.InputBox.TextChanged += (_, _) => RefreshResults();
        Loaded += (_, _) =>
        {
            RefreshResults();
            QueryBox.InputBox.Focus();
            QueryBox.InputBox.SelectAll();
        };
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);

        if (Owner is not null && !ReferenceEquals(_ownerWindow, Owner))
        {
            if (_ownerWindow is not null)
            {
                _ownerWindow.RemoveHandler(
                    System.Windows.UIElement.PreviewMouseDownEvent,
                    new MouseButtonEventHandler(OnOwnerPreviewMouseDown));
            }

            _ownerWindow = Owner;
            _ownerWindow.AddHandler(
                System.Windows.UIElement.PreviewMouseDownEvent,
                new MouseButtonEventHandler(OnOwnerPreviewMouseDown),
                handledEventsToo: true);
        }
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        CloseFromOutsideClick();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_ownerWindow is not null)
        {
            _ownerWindow.RemoveHandler(
                System.Windows.UIElement.PreviewMouseDownEvent,
                new MouseButtonEventHandler(OnOwnerPreviewMouseDown));
            _ownerWindow = null;
        }

        base.OnClosed(e);
    }

    private void OnOwnerPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        CloseFromOutsideClick();
    }

    private void CloseFromOutsideClick()
    {
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        DialogResult = false;
        Close();
    }

    private void RefreshResults()
    {
        _items = _paletteService.Search(QueryBox.Text);
        ResultsList.ItemsSource = _items;
        if (_items.Count > 0)
        {
            ResultsList.SelectedIndex = 0;
        }
    }

    private void OnQueryPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && _items.Count > 0)
        {
            e.Handled = true;
            var next = Math.Min(_items.Count - 1, ResultsList.SelectedIndex + 1);
            ResultsList.SelectedIndex = next;
            ResultsList.ScrollIntoView(_items[next]);
        }
        else if (e.Key == Key.Up && _items.Count > 0)
        {
            e.Handled = true;
            var prev = Math.Max(0, ResultsList.SelectedIndex - 1);
            ResultsList.SelectedIndex = prev;
            ResultsList.ScrollIntoView(_items[prev]);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            AcceptCurrentSelection();
        }
    }

    private void OnResultsPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            AcceptCurrentSelection();
        }
    }

    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        AcceptCurrentSelection();
    }

    private void AcceptCurrentSelection()
    {
        if (ResultsList.SelectedItem is CommandPaletteItem item)
        {
            SelectedCommand = item;
            _isClosing = true;
            DialogResult = true;
            Close();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        _isClosing = true;
        DialogResult = false;
        Close();
    }
}
