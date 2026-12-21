using System.Windows;
using Wpf.Ui.Appearance;

namespace DevMaster.Desktop.Services;

public interface IThemeService
{
    bool IsDarkTheme { get; }
    string CurrentThemeName { get; }
    event EventHandler<bool>? ThemeChanged;
    void ApplyTheme(string themeName);
    void ToggleTheme();
}

/// <summary>
/// Manages runtime Light/Dark theme switching across both WPF-UI and custom DevMaster dictionaries.
/// </summary>
public sealed class ThemeService : IThemeService
{
    private const string LightUri = "/DevMaster;component/Themes/Themes/Light.xaml";
    private const string DarkUri = "/DevMaster;component/Themes/Themes/Dark.xaml";

    public bool IsDarkTheme { get; private set; }
    public string CurrentThemeName => IsDarkTheme ? "Dark" : "Light";

    public event EventHandler<bool>? ThemeChanged;

    public void ApplyTheme(string themeName)
    {
        var useDark = string.Equals(themeName, "Dark", StringComparison.OrdinalIgnoreCase);
        IsDarkTheme = useDark;

        var app = System.Windows.Application.Current;
        if (app is not null)
        {
            ApplicationThemeManager.Apply(useDark ? ApplicationTheme.Dark : ApplicationTheme.Light);

            var targetSource = new Uri(useDark ? DarkUri : LightUri, UriKind.Relative);
            var dictionaries = app.Resources.MergedDictionaries;
            ResourceDictionary? existing = null;

            foreach (var dict in dictionaries)
            {
                var src = dict.Source?.OriginalString;
                if (src is not null &&
                    (src.EndsWith("Themes/Themes/Light.xaml", StringComparison.OrdinalIgnoreCase) ||
                     src.EndsWith("Themes/Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    existing = dict;
                    break;
                }
            }

            var replacement = new ResourceDictionary { Source = targetSource };
            if (existing is not null)
            {
                var idx = dictionaries.IndexOf(existing);
                dictionaries[idx] = replacement;
            }
            else
            {
                dictionaries.Insert(0, replacement);
            }

            app.Dispatcher.Invoke(() =>
            {
                foreach (Window window in app.Windows)
                {
                    window.InvalidateVisual();
                    window.UpdateLayout();
                }
            });
        }

        ThemeChanged?.Invoke(this, useDark);
    }

    public void ToggleTheme()
    {
        ApplyTheme(IsDarkTheme ? "Light" : "Dark");
    }
}
