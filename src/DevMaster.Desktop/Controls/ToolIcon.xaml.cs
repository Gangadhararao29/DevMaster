using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;

namespace DevMaster.Desktop.Controls;

public partial class ToolIcon : UserControl
{
    public static readonly DependencyProperty ToolIdProperty =
        DependencyProperty.Register(nameof(ToolId), typeof(string), typeof(ToolIcon), new PropertyMetadata(string.Empty, OnToolIdChanged));

    public string ToolId
    {
        get => (string)GetValue(ToolIdProperty);
        set => SetValue(ToolIdProperty, value);
    }

    public ToolIcon()
    {
        InitializeComponent();
    }

    private static void OnToolIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ToolIcon control)
        {
            return;
        }

        var id = (e.NewValue as string ?? string.Empty).Trim().ToLowerInvariant();
        control.IconGlyph.Symbol = id switch
        {
            "dotnet" => SymbolRegular.Code20,
            "nodejs" or "node" => SymbolRegular.Javascript20,
            "npm" or "pnpm" or "yarn" => SymbolRegular.Box20,
            "git" => SymbolRegular.Branch20,
            "vscode" or "visualstudio" => SymbolRegular.WindowDevTools20,
            "python" => SymbolRegular.WindowConsole20,
            "docker" => SymbolRegular.Cube20,
            "angular-cli" => SymbolRegular.Apps20,
            "ssms" => SymbolRegular.Database20,
            "terminal" => SymbolRegular.WindowConsole20,
            "remotedesktop" => SymbolRegular.Desktop20,
            "iismanager" => SymbolRegular.Server20,
            _ => SymbolRegular.Wrench20
        };
    }
}
