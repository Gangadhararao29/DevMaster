using System.Text.Json;

namespace DevCompass.App.Features.Storage;

public static class PrototypeImporter
{
    private static readonly HashSet<string> KnownEnvironmentFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "url", "iisServer", "sqlServer", "database"
    };

    public static bool TryConvertPrototypeAppsJson(
        string rawJson,
        out AppConfig? convertedConfig,
        out List<string> warnings,
        out List<string> errors)
    {
        convertedConfig = null;
        warnings = [];
        errors = [];

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawJson);
        }
        catch
        {
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("applications", out _))
            {
                return false;
            }

            if (!root.TryGetProperty("apps", out var appsElement) || appsElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            warnings.Add("Detected DevApps.ps1 prototype format (apps.json); converted to DevCompass configuration.");

            var config = new AppConfig
            {
                SchemaVersion = 1,
                Revision = 1,
                Applications = []
            };

            var index = 0;
            foreach (var appEl in appsElement.EnumerateArray())
            {
                if (appEl.ValueKind != JsonValueKind.Object)
                {
                    errors.Add($"apps[{index}] must be a JSON object.");
                    index++;
                    continue;
                }

                var appName = appEl.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                    ? nameEl.GetString()?.Trim() ?? string.Empty
                    : string.Empty;

                if (string.IsNullOrWhiteSpace(appName))
                {
                    errors.Add($"apps[{index}] is missing a non-empty name.");
                    index++;
                    continue;
                }

                var app = new ApplicationRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = appName,
                    Description = "Imported from DevApps.ps1 apps.json",
                    Tags = ["imported"],
                    Repositories = [],
                    Environments = []
                };

                if (appEl.TryGetProperty("repos", out var reposEl) && reposEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in reposEl.EnumerateObject())
                    {
                        var pathValue = prop.Value.ValueKind == JsonValueKind.String
                            ? prop.Value.GetString()?.Trim().Trim('"') ?? string.Empty
                            : string.Empty;

                        if (string.IsNullOrWhiteSpace(pathValue))
                        {
                            continue;
                        }

                        var key = prop.Name.Trim();
                        var (repoType, displayName, ide) = MapRepoKey(key);
                        app.Repositories.Add(new RepositoryRecord
                        {
                            Id = Guid.NewGuid().ToString("D"),
                            Name = displayName,
                            Type = repoType,
                            DefaultBranch = "main",
                            LocalPath = pathValue,
                            Ide = ide
                        });
                    }
                }

                if (appEl.TryGetProperty("environments", out var envsEl) && envsEl.ValueKind == JsonValueKind.Object)
                {
                    var envOrder = 1;
                    var preferredOrder = new[] { "dev", "qa", "prod" };
                    var envProps = envsEl.EnumerateObject().ToList();
                    var orderedProps = envProps
                        .OrderBy(p =>
                        {
                            var idx = Array.FindIndex(preferredOrder, k => k.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
                            return idx >= 0 ? idx : 100;
                        })
                        .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase);

                    foreach (var envProp in orderedProps)
                    {
                        if (envProp.Value.ValueKind != JsonValueKind.Object) continue;

                        var envName = envProp.Name.Trim().ToUpperInvariant();
                        var isProd = envName.Equals("PROD", StringComparison.OrdinalIgnoreCase) ||
                                     envName.Equals("PRODUCTION", StringComparison.OrdinalIgnoreCase);

                        var env = new EnvironmentRecord
                        {
                            Id = Guid.NewGuid().ToString("D"),
                            Name = envName,
                            Order = envOrder++,
                            IsProduction = isProd,
                            Resources = []
                        };

                        var rawFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var f in envProp.Value.EnumerateObject())
                        {
                            var val = f.Value.ValueKind switch
                            {
                                JsonValueKind.String => f.Value.GetString()?.Trim() ?? string.Empty,
                                JsonValueKind.Number => f.Value.GetRawText(),
                                JsonValueKind.True => "true",
                                JsonValueKind.False => "false",
                                _ => string.Empty
                            };

                            if (!string.IsNullOrWhiteSpace(val))
                            {
                                rawFields[f.Name.Trim()] = val;
                            }
                        }

                        if (rawFields.TryGetValue("url", out var urlValue))
                        {
                            env.Resources.Add(new ResourceRecord
                            {
                                Id = Guid.NewGuid().ToString("D"),
                                Kind = "url",
                                Label = "Web URL",
                                Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                                {
                                    ["url"] = urlValue,
                                    ["role"] = "site"
                                }
                            });
                        }

                        if (rawFields.TryGetValue("iisServer", out var iisServer))
                        {
                            env.Resources.Add(new ResourceRecord
                            {
                                Id = Guid.NewGuid().ToString("D"),
                                Kind = "server",
                                Label = "IIS Server",
                                Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                                {
                                    ["host"] = iisServer
                                }
                            });
                        }

                        rawFields.TryGetValue("sqlServer", out var sqlServer);
                        rawFields.TryGetValue("database", out var database);
                        if (!string.IsNullOrWhiteSpace(sqlServer) || !string.IsNullOrWhiteSpace(database))
                        {
                            var sqlFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            if (!string.IsNullOrWhiteSpace(sqlServer)) sqlFields["server"] = sqlServer;
                            if (!string.IsNullOrWhiteSpace(database)) sqlFields["database"] = database;
                            sqlFields["auth"] = "windows";

                            env.Resources.Add(new ResourceRecord
                            {
                                Id = Guid.NewGuid().ToString("D"),
                                Kind = "sql",
                                Label = "SQL Database",
                                Fields = sqlFields
                            });
                        }

                        var otherFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var kvp in rawFields)
                        {
                            if (KnownEnvironmentFields.Contains(kvp.Key)) continue;
                            if (ConfigValidator.IsSecretFieldName(kvp.Key))
                            {
                                warnings.Add($"Skipped secret-named field '{kvp.Key}' in '{appName}' ({envName}).");
                                continue;
                            }
                            if (ConfigValidator.HasSecretLikeValue(kvp.Value, out _))
                            {
                                warnings.Add($"Skipped secret-bearing value in field '{kvp.Key}' in '{appName}' ({envName}).");
                                continue;
                            }
                            otherFields[kvp.Key] = kvp.Value;
                        }

                        if (otherFields.Count > 0)
                        {
                            env.Resources.Add(new ResourceRecord
                            {
                                Id = Guid.NewGuid().ToString("D"),
                                Kind = "other",
                                Label = "Other Settings",
                                Fields = otherFields
                            });
                        }

                        app.Environments.Add(env);
                    }
                }

                config.Applications.Add(app);
                index++;
            }

            convertedConfig = config;
            return true;
        }
    }

    private static (string RepoType, string DisplayName, string Ide) MapRepoKey(string key)
    {
        return key.ToLowerInvariant() switch
        {
            "backend" or "api" => ("backend", "Backend", "visualStudio"),
            "frontend" or "ui" => ("frontend", "Frontend", "vsCode"),
            "sql" or "db" or "database" => ("sql", "SQL", "ssms"),
            _ => ("other", key, "vsCode")
        };
    }
}
