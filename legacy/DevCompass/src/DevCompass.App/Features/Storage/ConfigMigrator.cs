namespace DevCompass.App.Features.Storage;

public static class ConfigMigrator
{
    private const string AutoDiscoveredPrefix = "Auto-discovered from ";

    public static bool MigrateInPlace(AppConfig config)
    {
        var changed = false;
        config.Applications ??= [];

        foreach (var app in config.Applications)
        {
            if (app.RootPath is null)
            {
                app.RootPath = string.Empty;
                changed = true;
            }

            if (app.Folders is null)
            {
                app.Folders = [];
                changed = true;
            }

            if (app.Repositories is null)
            {
                app.Repositories = [];
                changed = true;
            }

            if (app.Environments is null)
            {
                app.Environments = [];
                changed = true;
            }

            // Infer rootPath for legacy MasterFolderScan apps when all populated repo paths stay under that folder.
            if (string.IsNullOrWhiteSpace(app.RootPath) &&
                !string.IsNullOrWhiteSpace(app.Description) &&
                app.Description.StartsWith(AutoDiscoveredPrefix, StringComparison.Ordinal))
            {
                var candidateRoot = app.Description[AutoDiscoveredPrefix.Length..].Trim();
                if (PathGuard.TryNormalizeRootPath(candidateRoot, out var normalizedRoot, out _))
                {
                    var populatedPaths = app.Repositories
                        .Select(r => r.LocalPath?.Trim().Trim('"') ?? string.Empty)
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .ToList();

                    if (populatedPaths.All(p => PathGuard.IsPathInside(p, normalizedRoot)))
                    {
                        app.RootPath = normalizedRoot;
                        changed = true;
                    }
                }
            }

            // Remove empty unconfigured placeholder repository slots created by older MasterFolderScan runs
            // (keep any repository that has a localPath, gitHubUrl, or saved commands).
            var removedEmptyPlaceholders = app.Repositories.RemoveAll(r =>
                string.IsNullOrWhiteSpace(r.LocalPath) &&
                string.IsNullOrWhiteSpace(r.GitHubUrl) &&
                (r.Commands is null || r.Commands.Count == 0));

            if (removedEmptyPlaceholders > 0)
            {
                changed = true;
            }
        }

        return changed;
    }
}
