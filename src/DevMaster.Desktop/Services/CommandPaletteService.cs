using DevMaster.Core.Enums;

namespace DevMaster.Desktop.Services;

public sealed record CommandPaletteItem(
    string Id,
    string Category,
    string Title,
    string Subtitle,
    string Keywords,
    Action Execute);

public interface ICommandPaletteService
{
    void RegisterDynamicProvider(Func<IEnumerable<CommandPaletteItem>> provider);
    IReadOnlyList<CommandPaletteItem> Search(string? query, int limit = 30);
}

/// <summary>
/// Provides global search and command palette actions across screens, settings, projects, and tools.
/// </summary>
public sealed class CommandPaletteService : ICommandPaletteService
{
    private readonly INavigationService _navigation;
    private readonly IThemeService _themeService;
    private readonly List<Func<IEnumerable<CommandPaletteItem>>> _providers = [];

    public CommandPaletteService(INavigationService navigation, IThemeService themeService)
    {
        _navigation = navigation;
        _themeService = themeService;
    }

    public void RegisterDynamicProvider(Func<IEnumerable<CommandPaletteItem>> provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _providers.Add(provider);
    }

    public IReadOnlyList<CommandPaletteItem> Search(string? query, int limit = 30)
    {
        var items = new List<CommandPaletteItem>();

        foreach (var page in _navigation.Pages)
        {
            items.Add(new CommandPaletteItem(
                Id: $"nav:{page.Key}",
                Category: "Navigation",
                Title: $"Go to {page.Title}",
                Subtitle: page.Description,
                Keywords: $"{page.Title} {page.Group} {page.Key}",
                Execute: () => _navigation.Navigate(page.Key)));
        }

        items.Add(new CommandPaletteItem(
            Id: "action:toggle-theme",
            Category: "Appearance",
            Title: $"Switch to {(_themeService.IsDarkTheme ? "Light" : "Dark")} Theme",
            Subtitle: "Toggle application light/dark appearance",
            Keywords: "theme light dark appearance mode",
            Execute: () => _themeService.ToggleTheme()));

        foreach (var provider in _providers)
        {
            try
            {
                items.AddRange(provider());
            }
            catch
            {
                // Ignore provider errors so palette stays responsive.
            }
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return items.Take(limit).ToList();
        }

        var tokens = query.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return items
            .Where(item =>
            {
                var haystack = $"{item.Category} {item.Title} {item.Subtitle} {item.Keywords}";
                return tokens.All(t => haystack.Contains(t, StringComparison.OrdinalIgnoreCase));
            })
            .Take(limit)
            .ToList();
    }
}
