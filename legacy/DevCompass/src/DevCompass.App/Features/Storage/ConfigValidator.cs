using System.Text;
using System.Text.RegularExpressions;

namespace DevCompass.App.Features.Storage;

public static partial class ConfigValidator
{
    private static readonly HashSet<string> AllowedRepoTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "ui", "api", "database", "worker", "shared-library", "shared", "other",
        "backend", "frontend", "sql"
    };

    private static readonly HashSet<string> AllowedIdeValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "visualStudio", "vsCode", "ssms", "none"
    };

    private static readonly HashSet<string> AllowedFolderKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "folder", "docs", "scripts", "config", "other"
    };

    private static readonly HashSet<string> AllowedResourceKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "url", "sql", "server", "folder", "cloud", "other"
    };

    private static readonly HashSet<string> ExactSecretCompactNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "passwd", "pwd", "pass", "passphrase",
        "secret", "secrets", "clientsecret", "appsecret", "webhooksecret", "sharedsecret", "signingsecret",
        "token", "accesstoken", "refreshtoken", "idtoken", "authtoken", "bearertoken", "sastoken",
        "pat", "personalaccesstoken", "oauthtoken", "jwt", "sessiontoken",
        "apikey", "xapikey", "subscriptionkey", "masterkey", "secretkey", "signingkey",
        "encryptionkey", "privatekey", "sshkey", "pgpkey", "rsakey", "clientkey", "accesskey",
        "connectionstring", "connstring", "connstr", "dbconnectionstring", "sqlconnectionstring",
        "credential", "credentials", "clientcredentials"
    };

    private static readonly HashSet<string> SecretTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "passwd", "pwd", "pass", "passphrase",
        "secret", "secrets",
        "token", "tokens",
        "credential", "credentials",
        "jwt", "pat"
    };

    public static IReadOnlyList<string> NormalizeAndValidateConfig(AppConfig config)
    {
        var errors = new List<string>();

        if (config.SchemaVersion != 1)
        {
            errors.Add($"Unsupported schemaVersion '{config.SchemaVersion}'. Expected 1.");
        }

        if (config.Revision < 1)
        {
            config.Revision = 1;
        }

        config.Applications ??= [];

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < config.Applications.Count; i++)
        {
            var app = config.Applications[i];
            var appErrors = NormalizeAndValidateApplication(app, $"applications[{i}]");
            errors.AddRange(appErrors);

            if (!string.IsNullOrEmpty(app.Id) && !seenIds.Add(app.Id))
            {
                errors.Add($"Duplicate application id '{app.Id}'.");
            }

            if (!string.IsNullOrWhiteSpace(app.Name) && !seenNames.Add(app.Name.Trim()))
            {
                errors.Add($"Duplicate application name '{app.Name.Trim()}'.");
            }
        }

        return errors;
    }

    public static IReadOnlyList<string> NormalizeAndValidateApplication(
        ApplicationRecord app,
        string prefix = "application",
        bool requireRootPath = false)
    {
        var errors = new List<string>();

        app.Id = string.IsNullOrWhiteSpace(app.Id) ? Guid.NewGuid().ToString("D") : app.Id.Trim();
        app.Name = app.Name?.Trim() ?? string.Empty;
        app.Description = app.Description?.Trim() ?? string.Empty;
        app.Notes = app.Notes?.Trim() ?? string.Empty;
        app.RootPath = app.RootPath?.Trim().Trim('"') ?? string.Empty;
        app.Tags = (app.Tags ?? [])
            .Select(t => t?.Trim() ?? string.Empty)
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        app.Repositories ??= [];
        app.Folders ??= [];
        app.Environments ??= [];

        if (string.IsNullOrWhiteSpace(app.Name))
        {
            errors.Add($"{prefix}: Application name is required.");
        }

        string? validRootPath = null;
        if (string.IsNullOrWhiteSpace(app.RootPath))
        {
            if (requireRootPath)
            {
                errors.Add($"{prefix}: Project root folder is required.");
            }
        }
        else if (PathGuard.TryNormalizeRootPath(app.RootPath, out var normalizedRoot, out var rootError))
        {
            app.RootPath = normalizedRoot;
            validRootPath = normalizedRoot;
        }
        else
        {
            errors.Add($"{prefix}: {rootError}");
        }

        var seenRepoIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var repo in app.Repositories)
        {
            repo.Id = string.IsNullOrWhiteSpace(repo.Id) ? Guid.NewGuid().ToString("D") : repo.Id.Trim();
            repo.Name = repo.Name?.Trim() ?? string.Empty;
            repo.Type = NormalizeRepoType(repo.Type);
            repo.GitHubUrl = repo.GitHubUrl?.Trim() ?? string.Empty;
            repo.DefaultBranch = repo.DefaultBranch?.Trim() ?? string.Empty;
            repo.LocalPath = repo.LocalPath?.Trim().Trim('"') ?? string.Empty;
            repo.Ide = repo.Ide?.Trim() ?? string.Empty;
            repo.Commands ??= [];

            if (!seenRepoIds.Add(repo.Id))
            {
                errors.Add($"{prefix}: Duplicate repository id '{repo.Id}'.");
            }

            if (string.IsNullOrWhiteSpace(repo.Name))
            {
                errors.Add($"{prefix}: Repository name is required.");
            }

            if (!AllowedRepoTypes.Contains(repo.Type))
            {
                errors.Add($"{prefix}: Repository '{repo.Name}' has unsupported type '{repo.Type}'.");
            }

            if (!AllowedIdeValues.Contains(repo.Ide))
            {
                errors.Add($"{prefix}: Repository '{repo.Name}' has unsupported IDE '{repo.Ide}'.");
            }

            if (!string.IsNullOrEmpty(repo.GitHubUrl))
            {
                if (!IsHttpOrHttpsUrl(repo.GitHubUrl))
                {
                    errors.Add($"{prefix}: Repository '{repo.Name}' gitHubUrl must use http or https.");
                }
                else if (HasUrlCredentials(repo.GitHubUrl))
                {
                    errors.Add($"{prefix}: Repository '{repo.Name}' gitHubUrl cannot contain embedded credentials.");
                }
            }

            string? resolvedRepoRoot = null;
            if (string.IsNullOrWhiteSpace(repo.LocalPath))
            {
                errors.Add($"{prefix}: Repository '{repo.Name}' local folder path is required.");
            }
            else if (validRootPath is not null)
            {
                if (PathGuard.TryResolveInsideRoot(validRootPath, repo.LocalPath, out var resolvedRepoPath, out var pathError))
                {
                    resolvedRepoRoot = resolvedRepoPath;
                    if (Path.IsPathFullyQualified(repo.LocalPath))
                    {
                        repo.LocalPath = resolvedRepoPath;
                    }
                }
                else
                {
                    errors.Add($"{prefix}: Repository '{repo.Name}': {pathError}");
                }
            }
            else if (!Path.IsPathFullyQualified(repo.LocalPath))
            {
                errors.Add($"{prefix}: Repository '{repo.Name}' local folder path '{repo.LocalPath}' must be a fully qualified path when project root folder is not set.");
            }
            else if (PathGuard.TryNormalizeRootPath(repo.LocalPath, out var normalizedRepoPath, out var repoPathError))
            {
                repo.LocalPath = normalizedRepoPath;
                resolvedRepoRoot = normalizedRepoPath;
            }
            else
            {
                errors.Add($"{prefix}: Repository '{repo.Name}': {repoPathError}");
            }

            var seenCmdIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cmd in repo.Commands)
            {
                cmd.Id = string.IsNullOrWhiteSpace(cmd.Id) ? Guid.NewGuid().ToString("D") : cmd.Id.Trim();
                cmd.Label = cmd.Label?.Trim() ?? string.Empty;
                cmd.Executable = cmd.Executable?.Trim() ?? string.Empty;
                cmd.WorkingDirectory = cmd.WorkingDirectory?.Trim().Trim('"') ?? string.Empty;
                cmd.Arguments = (cmd.Arguments ?? [])
                    .Select(a => a ?? string.Empty)
                    .ToList();

                if (!seenCmdIds.Add(cmd.Id))
                {
                    errors.Add($"{prefix}: Duplicate command id '{cmd.Id}' in repository '{repo.Name}'.");
                }

                if (string.IsNullOrWhiteSpace(cmd.Label))
                {
                    errors.Add($"{prefix}: Command label in repository '{repo.Name}' is required.");
                }

                if (!string.IsNullOrWhiteSpace(cmd.WorkingDirectory))
                {
                    var allowedWdBase = resolvedRepoRoot ?? validRootPath;
                    if (allowedWdBase is not null)
                    {
                        if (!PathGuard.TryResolveInsideRoot(allowedWdBase, cmd.WorkingDirectory, out var resolvedWd, out var wdError))
                        {
                            errors.Add($"{prefix}: Command '{cmd.Label}' in repository '{repo.Name}': {wdError}");
                        }
                        else if (validRootPath is not null &&
                                 !PathGuard.TryResolveInsideRoot(validRootPath, resolvedWd, out _, out var rootWdError))
                        {
                            errors.Add($"{prefix}: Command '{cmd.Label}' in repository '{repo.Name}': {rootWdError}");
                        }
                        else if (Path.IsPathFullyQualified(cmd.WorkingDirectory))
                        {
                            cmd.WorkingDirectory = resolvedWd;
                        }
                    }
                    else if (Path.IsPathRooted(cmd.WorkingDirectory) && !Path.IsPathFullyQualified(cmd.WorkingDirectory))
                    {
                        errors.Add($"{prefix}: Command '{cmd.Label}' working directory '{cmd.WorkingDirectory}' is invalid.");
                    }
                    else if (Path.IsPathFullyQualified(cmd.WorkingDirectory) &&
                             !PathGuard.TryNormalizeRootPath(cmd.WorkingDirectory, out _, out var wdNormError))
                    {
                        errors.Add($"{prefix}: Command '{cmd.Label}' in repository '{repo.Name}': {wdNormError}");
                    }
                }
            }
        }

        var seenFolderIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in app.Folders)
        {
            folder.Id = string.IsNullOrWhiteSpace(folder.Id) ? Guid.NewGuid().ToString("D") : folder.Id.Trim();
            folder.Name = folder.Name?.Trim() ?? string.Empty;
            folder.LocalPath = folder.LocalPath?.Trim().Trim('"') ?? string.Empty;
            folder.Kind = string.IsNullOrWhiteSpace(folder.Kind) ? "folder" : folder.Kind.Trim().ToLowerInvariant();
            folder.Notes = folder.Notes?.Trim() ?? string.Empty;

            if (!seenFolderIds.Add(folder.Id))
            {
                errors.Add($"{prefix}: Duplicate project folder id '{folder.Id}'.");
            }

            if (string.IsNullOrWhiteSpace(folder.Name))
            {
                errors.Add($"{prefix}: Project folder name is required.");
            }

            if (!AllowedFolderKinds.Contains(folder.Kind))
            {
                errors.Add($"{prefix}: Project folder '{folder.Name}' has unsupported kind '{folder.Kind}'.");
            }

            if (string.IsNullOrWhiteSpace(folder.LocalPath))
            {
                errors.Add($"{prefix}: Project folder '{folder.Name}' local folder path is required.");
            }
            else if (validRootPath is not null)
            {
                if (PathGuard.TryResolveInsideRoot(validRootPath, folder.LocalPath, out var resolvedFolderPath, out var folderError))
                {
                    if (Path.IsPathFullyQualified(folder.LocalPath))
                    {
                        folder.LocalPath = resolvedFolderPath;
                    }
                }
                else
                {
                    errors.Add($"{prefix}: Project folder '{folder.Name}': {folderError}");
                }
            }
            else if (!Path.IsPathFullyQualified(folder.LocalPath))
            {
                errors.Add($"{prefix}: Project folder '{folder.Name}' local folder path '{folder.LocalPath}' must be a fully qualified path when project root folder is not set.");
            }
            else if (PathGuard.TryNormalizeRootPath(folder.LocalPath, out var normalizedFolderPath, out var folderPathError))
            {
                folder.LocalPath = normalizedFolderPath;
            }
            else
            {
                errors.Add($"{prefix}: Project folder '{folder.Name}': {folderPathError}");
            }
        }

        var envIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var envNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < app.Environments.Count; i++)
        {
            var env = app.Environments[i];
            env.Id = string.IsNullOrWhiteSpace(env.Id) ? Guid.NewGuid().ToString("D") : env.Id.Trim();
            env.Name = env.Name?.Trim() ?? string.Empty;
            if (env.Order == 0)
            {
                env.Order = i + 1;
            }
            env.Resources ??= [];

            if (!envIds.Add(env.Id))
            {
                errors.Add($"{prefix}: Duplicate environment id '{env.Id}'.");
            }

            if (string.IsNullOrWhiteSpace(env.Name))
            {
                errors.Add($"{prefix}: Environment name is required.");
            }
            else if (!envNames.Add(env.Name))
            {
                errors.Add($"{prefix}: Duplicate environment name '{env.Name}'.");
            }

            var seenResIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var res in env.Resources)
            {
                res.Id = string.IsNullOrWhiteSpace(res.Id) ? Guid.NewGuid().ToString("D") : res.Id.Trim();
                res.Kind = string.IsNullOrWhiteSpace(res.Kind) ? "other" : res.Kind.Trim().ToLowerInvariant();
                res.Label = res.Label?.Trim() ?? string.Empty;
                res.Notes = res.Notes?.Trim() ?? string.Empty;

                if (!seenResIds.Add(res.Id))
                {
                    errors.Add($"{prefix}: Duplicate resource id '{res.Id}' in environment '{env.Name}'.");
                }

                var normalizedFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (res.Fields is not null)
                {
                    foreach (var kvp in res.Fields)
                    {
                        var key = kvp.Key?.Trim() ?? string.Empty;
                        if (string.IsNullOrEmpty(key))
                        {
                            continue;
                        }

                        if (IsSecretFieldName(key))
                        {
                            errors.Add($"{prefix}: Resource '{res.Label}' cannot store secret field '{key}' in config.json.");
                            continue;
                        }

                        var value = kvp.Value?.Trim() ?? string.Empty;
                        if (HasSecretLikeValue(value, out var secretValueReason))
                        {
                            errors.Add($"{prefix}: Resource '{res.Label}' field '{key}' {secretValueReason}");
                            continue;
                        }

                        normalizedFields[key] = value;
                    }
                }
                res.Fields = normalizedFields;

                if (HasSecretLikeValue(res.Notes, out var notesSecretReason))
                {
                    errors.Add($"{prefix}: Resource '{res.Label}' notes {notesSecretReason}");
                }

                if (string.IsNullOrWhiteSpace(res.Label))
                {
                    errors.Add($"{prefix}: Resource label in environment '{env.Name}' is required.");
                }

                if (!AllowedResourceKinds.Contains(res.Kind))
                {
                    errors.Add($"{prefix}: Resource '{res.Label}' has unsupported kind '{res.Kind}'.");
                }

                if (string.Equals(res.Kind, "url", StringComparison.OrdinalIgnoreCase) &&
                    res.Fields.TryGetValue("url", out var urlValue) &&
                    !string.IsNullOrEmpty(urlValue) &&
                    !IsHttpOrHttpsUrl(urlValue))
                {
                    errors.Add($"{prefix}: Resource '{res.Label}' url must use http or https.");
                }

                if (string.Equals(res.Kind, "cloud", StringComparison.OrdinalIgnoreCase) &&
                    res.Fields.TryGetValue("portalUrl", out var portalUrl) &&
                    !string.IsNullOrEmpty(portalUrl) &&
                    !IsHttpOrHttpsUrl(portalUrl))
                {
                    errors.Add($"{prefix}: Resource '{res.Label}' portalUrl must use http or https.");
                }
            }
        }

        if (HasSecretLikeValue(app.Notes, out var appNotesSecretReason))
        {
            errors.Add($"{prefix}: Application notes {appNotesSecretReason}");
        }

        return errors;
    }

    public static bool IsSecretFieldName(string? rawFieldName)
    {
        if (string.IsNullOrWhiteSpace(rawFieldName))
        {
            return false;
        }

        var tokens = TokenizeFieldName(rawFieldName);
        if (tokens.Count == 0)
        {
            return false;
        }

        var compact = string.Concat(tokens);
        if (ExactSecretCompactNames.Contains(compact))
        {
            return true;
        }

        if (tokens.Any(t => SecretTokens.Contains(t)))
        {
            return true;
        }

        for (var i = 0; i < tokens.Count - 1; i++)
        {
            var pair = $"{tokens[i]}_{tokens[i + 1]}";
            if (pair is "api_key" or "private_key" or "secret_key" or "signing_key" or "encryption_key" or
                "master_key" or "ssh_key" or "pgp_key" or "rsa_key" or "client_key" or "access_key" or
                "subscription_key" or "account_key" or "connection_string" or "conn_str" or "conn_string" or
                "client_secret" or "access_token" or "refresh_token" or "auth_token" or "bearer_token" or
                "sas_token" or "id_token" or "oauth_token")
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasSecretLikeValue(string? value, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (PrivateKeyBlockRegex().IsMatch(value))
        {
            reason = "cannot contain a private key block in config.json.";
            return true;
        }

        if (HasUrlCredentials(value))
        {
            reason = "cannot contain embedded URL credentials in config.json.";
            return true;
        }

        if (ConnectionStringSecretRegex().IsMatch(value))
        {
            reason = "cannot contain connection string credentials in config.json.";
            return true;
        }

        if (BearerOrKnownTokenValueRegex().IsMatch(value))
        {
            reason = "cannot contain token credentials in config.json.";
            return true;
        }

        return false;
    }

    public static AppConfig SanitizeConfigForExport(AppConfig source)
    {
        var sanitized = new AppConfig
        {
            SchemaVersion = source.SchemaVersion,
            Revision = source.Revision,
            Applications = []
        };

        foreach (var app in source.Applications ?? [])
        {
            var cleanApp = new ApplicationRecord
            {
                Id = app.Id,
                Name = app.Name,
                Description = app.Description,
                Tags = [.. app.Tags ?? []],
                Notes = HasSecretLikeValue(app.Notes, out _) ? string.Empty : app.Notes,
                RootPath = app.RootPath,
                Repositories = (app.Repositories ?? []).Select(r => new RepositoryRecord
                {
                    Id = r.Id,
                    Name = r.Name,
                    Type = r.Type,
                    GitHubUrl = StripUrlCredentials(r.GitHubUrl),
                    DefaultBranch = r.DefaultBranch,
                    LocalPath = r.LocalPath,
                    Ide = r.Ide,
                    Commands = (r.Commands ?? []).Select(c => new CommandRecord
                    {
                        Id = c.Id,
                        Label = c.Label,
                        Executable = c.Executable,
                        Arguments = [.. c.Arguments ?? []],
                        WorkingDirectory = c.WorkingDirectory
                    }).ToList()
                }).ToList(),
                Folders = (app.Folders ?? []).Select(f => new ProjectFolderRecord
                {
                    Id = f.Id,
                    Name = f.Name,
                    LocalPath = f.LocalPath,
                    Kind = f.Kind,
                    Notes = f.Notes
                }).ToList(),
                Environments = (app.Environments ?? []).Select(e => new EnvironmentRecord
                {
                    Id = e.Id,
                    Name = e.Name,
                    Order = e.Order,
                    IsProduction = e.IsProduction,
                    Resources = (e.Resources ?? []).Select(res =>
                    {
                        var cleanFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var kvp in res.Fields ?? [])
                        {
                            if (IsSecretFieldName(kvp.Key))
                            {
                                continue;
                            }

                            var val = kvp.Value ?? string.Empty;
                            if (HasUrlCredentials(val))
                            {
                                val = StripUrlCredentials(val);
                            }
                            else if (HasSecretLikeValue(val, out _))
                            {
                                continue;
                            }

                            cleanFields[kvp.Key] = val;
                        }

                        return new ResourceRecord
                        {
                            Id = res.Id,
                            Kind = res.Kind,
                            Label = res.Label,
                            Fields = cleanFields,
                            Notes = HasSecretLikeValue(res.Notes, out _) ? string.Empty : res.Notes
                        };
                    }).ToList()
                }).ToList()
            };

            sanitized.Applications.Add(cleanApp);
        }

        return sanitized;
    }

    private static List<string> TokenizeFieldName(string rawFieldName)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder();

        void Flush()
        {
            if (sb.Length > 0)
            {
                tokens.Add(sb.ToString().ToLowerInvariant());
                sb.Clear();
            }
        }

        for (var i = 0; i < rawFieldName.Length; i++)
        {
            var c = rawFieldName[i];
            if (!char.IsLetterOrDigit(c))
            {
                Flush();
                continue;
            }

            if (sb.Length > 0 && char.IsUpper(c))
            {
                var prev = rawFieldName[i - 1];
                var nextIsLower = i + 1 < rawFieldName.Length && char.IsLower(rawFieldName[i + 1]);
                if (char.IsLower(prev) || char.IsDigit(prev) || (char.IsUpper(prev) && nextIsLower))
                {
                    Flush();
                }
            }

            sb.Append(c);
        }

        Flush();
        return tokens;
    }

    private static bool HasUrlCredentials(string value)
    {
        return Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
               (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) &&
               !string.IsNullOrEmpty(uri.UserInfo);
    }

    private static string StripUrlCredentials(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !HasUrlCredentials(value))
        {
            return value;
        }

        if (Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
        {
            var builder = new UriBuilder(uri)
            {
                UserName = string.Empty,
                Password = string.Empty
            };
            return builder.Uri.ToString();
        }

        return string.Empty;
    }

    [GeneratedRegex(@"-----BEGIN\s+[A-Z0-9\s]*PRIVATE KEY-----", RegexOptions.IgnoreCase)]
    private static partial Regex PrivateKeyBlockRegex();

    [GeneratedRegex(@"(?:^|;)\s*(?:Password|Pwd|AccountKey|SharedAccessKey|SharedAccessSignature)\s*=\s*[^;\s][^;]*", RegexOptions.IgnoreCase)]
    private static partial Regex ConnectionStringSecretRegex();

    [GeneratedRegex(@"^(?:Bearer\s+\S{8,}|(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|glpat-[A-Za-z0-9\-_]{16,}|AKIA[0-9A-Z]{16})$", RegexOptions.IgnoreCase)]
    private static partial Regex BearerOrKnownTokenValueRegex();

    public static bool IsHttpOrHttpsUrl(string value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeRepoType(string? rawType)
    {
        var trimmed = rawType?.Trim().ToLowerInvariant() ?? string.Empty;
        return trimmed switch
        {
            "shared library" or "shared_library" => "shared-library",
            "db" => "database",
            _ => trimmed
        };
    }
}
