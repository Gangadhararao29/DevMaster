using System.Text.Json;
using DevCompass.App.Host;

namespace DevCompass.App.Features.Storage;

public sealed class StorageConflictException : Exception
{
    public StorageConflictException(string message) : base(message) { }
}

public sealed class StorageValidationException : Exception
{
    public IReadOnlyList<string> Errors { get; }

    public StorageValidationException(IReadOnlyList<string> errors)
        : base(string.Join(" ", errors))
    {
        Errors = errors;
    }
}

public sealed class StorageNotFoundException : Exception
{
    public StorageNotFoundException(string message) : base(message) { }
}

public sealed class StorageService : IDisposable
{
    public const int MaxConfigBackups = 10;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly AppPaths _paths;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public StorageService(AppPaths paths)
    {
        _paths = paths;
        _paths.EnsureCreated();
    }

    public async Task<ConfigLoadResult> GetConfigAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadConfigCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<AppConfig> CreateApplicationAsync(
        int expectedRevision,
        ApplicationRecord application,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await RequireValidConfigAsync(cancellationToken).ConfigureAwait(false);
            VerifyRevision(expectedRevision, current.Revision);

            application.Id = string.IsNullOrWhiteSpace(application.Id)
                ? Guid.NewGuid().ToString("D")
                : application.Id.Trim();

            var errors = ConfigValidator.NormalizeAndValidateApplication(application, requireRootPath: true);
            if (current.Applications.Any(a => string.Equals(a.Id, application.Id, StringComparison.OrdinalIgnoreCase)))
            {
                errors = [.. errors, $"An application with id '{application.Id}' already exists."];
            }
            if (current.Applications.Any(a => string.Equals(a.Name, application.Name, StringComparison.OrdinalIgnoreCase)))
            {
                errors = [.. errors, $"An application named '{application.Name}' already exists."];
            }

            if (errors.Count > 0)
            {
                throw new StorageValidationException(errors);
            }

            current.Applications.Add(application);
            return await BackupAndSaveConfigAsync(current, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<AppConfig> UpdateApplicationAsync(
        string id,
        int expectedRevision,
        ApplicationRecord updated,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await RequireValidConfigAsync(cancellationToken).ConfigureAwait(false);
            VerifyRevision(expectedRevision, current.Revision);

            var index = current.Applications.FindIndex(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                throw new StorageNotFoundException($"Application '{id}' was not found.");
            }

            var existing = current.Applications[index];
            updated.Id = existing.Id;
            var requireRootPath = !string.IsNullOrWhiteSpace(existing.RootPath);
            var errors = ConfigValidator.NormalizeAndValidateApplication(updated, requireRootPath: requireRootPath);
            if (current.Applications.Where((_, i) => i != index)
                .Any(a => string.Equals(a.Name, updated.Name, StringComparison.OrdinalIgnoreCase)))
            {
                errors = [.. errors, $"Another application named '{updated.Name}' already exists."];
            }

            if (errors.Count > 0)
            {
                throw new StorageValidationException(errors);
            }

            current.Applications[index] = updated;
            return await BackupAndSaveConfigAsync(current, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<AppConfig> DeleteApplicationAsync(
        string id,
        int expectedRevision,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await RequireValidConfigAsync(cancellationToken).ConfigureAwait(false);
            VerifyRevision(expectedRevision, current.Revision);

            var index = current.Applications.FindIndex(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                throw new StorageNotFoundException($"Application '{id}' was not found.");
            }

            var removed = current.Applications[index];
            current.Applications.RemoveAt(index);

            var saved = await BackupAndSaveConfigAsync(current, cancellationToken).ConfigureAwait(false);

            var state = await ReadStateCoreAsync(cancellationToken).ConfigureAwait(false);
            var changedState = state.Favourites.RemoveAll(f => string.Equals(f, removed.Id, StringComparison.OrdinalIgnoreCase)) > 0;
            changedState |= state.RecentApplicationIds.RemoveAll(r => string.Equals(r, removed.Id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (string.Equals(state.LastSelectedApplicationId, removed.Id, StringComparison.OrdinalIgnoreCase))
            {
                state.LastSelectedApplicationId = null;
                changedState = true;
            }
            if (state.LastSelectedEnvironmentByApp.Remove(removed.Id))
            {
                changedState = true;
            }

            if (changedState)
            {
                await SaveStateCoreAsync(state, cancellationToken).ConfigureAwait(false);
            }

            return saved;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<AppConfig> RecoverFromBackupAsync(
        string? backupFileName,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var backups = ListBackupsCore();
            if (backups.Count == 0)
            {
                throw new StorageNotFoundException("No backups are available to restore.");
            }

            var chosenName = string.IsNullOrWhiteSpace(backupFileName)
                ? backups[0].FileName
                : Path.GetFileName(backupFileName);

            var match = backups.FirstOrDefault(b => string.Equals(b.FileName, chosenName, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                throw new StorageNotFoundException($"Backup '{chosenName}' was not found.");
            }

            var backupPath = Path.Combine(_paths.BackupsDirectory, match.FileName);
            var backupJson = await File.ReadAllTextAsync(backupPath, cancellationToken).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize<AppConfig>(backupJson, JsonOptions)
                ?? throw new StorageValidationException(["Selected backup is empty or invalid."]);

            ConfigMigrator.MigrateInPlace(parsed);
            var errors = ConfigValidator.NormalizeAndValidateConfig(parsed);
            if (errors.Count > 0)
            {
                throw new StorageValidationException(errors);
            }

            if (File.Exists(_paths.ConfigFilePath))
            {
                var quarantineName = $"config.corrupt.{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}.json";
                var quarantinePath = Path.Combine(_paths.DataDirectory, quarantineName);
                File.Copy(_paths.ConfigFilePath, quarantinePath, overwrite: false);
            }

            var serialized = JsonSerializer.Serialize(parsed, JsonOptions);
            await AtomicFileWriter.WriteAllTextAtomicAsync(_paths.ConfigFilePath, serialized, cancellationToken)
                .ConfigureAwait(false);

            return parsed;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<ImportPreviewResult> PreviewImportAsync(
        string rawJson,
        bool merge = false,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var currentResult = await ReadConfigCoreAsync(cancellationToken).ConfigureAwait(false);
            var existingApps = currentResult.Config?.Applications ?? [];
            return BuildImportPreview(rawJson, existingApps, merge);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<AppConfig> ApplyImportAsync(
        string rawJson,
        int? expectedRevision,
        bool merge = false,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var currentResult = await ReadConfigCoreAsync(cancellationToken).ConfigureAwait(false);
            if (currentResult.IsCorrupt)
            {
                throw new StorageConflictException("config.json is currently corrupt. Recover or fix it before importing.");
            }

            var current = currentResult.Config ?? new AppConfig();
            if (expectedRevision.HasValue)
            {
                VerifyRevision(expectedRevision.Value, current.Revision);
            }

            var preview = BuildImportPreview(rawJson, current.Applications, merge);
            if (!preview.IsValid || preview.NormalizedConfig is null)
            {
                throw new StorageValidationException(preview.Errors);
            }

            var imported = preview.NormalizedConfig;
            if (merge)
            {
                var mergedApps = current.Applications.ToList();
                foreach (var incoming in imported.Applications)
                {
                    var idx = mergedApps.FindIndex(a =>
                        string.Equals(a.Id, incoming.Id, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a.Name, incoming.Name, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0)
                    {
                        incoming.Id = mergedApps[idx].Id;
                        mergedApps[idx] = incoming;
                    }
                    else
                    {
                        mergedApps.Add(incoming);
                    }
                }
                imported = new AppConfig
                {
                    SchemaVersion = 1,
                    Revision = current.Revision,
                    Applications = mergedApps
                };
            }
            else
            {
                imported.Revision = current.Revision;
            }

            var saved = await BackupAndSaveConfigAsync(imported, cancellationToken).ConfigureAwait(false);

            // Section 8: Clear all command approvals on import.
            var state = await ReadStateCoreAsync(cancellationToken).ConfigureAwait(false);
            if (state.CommandApprovals.Count > 0)
            {
                state.CommandApprovals.Clear();
                await SaveStateCoreAsync(state, cancellationToken).ConfigureAwait(false);
            }

            return saved;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<string> ExportConfigJsonAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var config = await RequireValidConfigAsync(cancellationToken).ConfigureAwait(false);
            var sanitized = ConfigValidator.SanitizeConfigForExport(config);
            return JsonSerializer.Serialize(sanitized, JsonOptions);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<BackupEntry>> GetBackupsAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ListBackupsCore();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<UserState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadStateCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task<UserState> SaveStateAsync(UserState state, CancellationToken cancellationToken = default)
    {
        return SaveStateAsync(state, validateRepoOverrides: false, cancellationToken);
    }

    public async Task<UserState> SaveStateAsync(
        UserState state,
        bool validateRepoOverrides,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            NormalizeState(state);

            if (validateRepoOverrides)
            {
                var configResult = await ReadConfigCoreAsync(cancellationToken).ConfigureAwait(false);
                if (!configResult.IsCorrupt && configResult.Config is not null)
                {
                    var errors = ValidateRepositoryOverrides(state, configResult.Config);
                    if (errors.Count > 0)
                    {
                        throw new StorageValidationException(errors);
                    }
                }
            }

            await SaveStateCoreAsync(state, cancellationToken).ConfigureAwait(false);
            return state;
        }
        finally
        {
            _lock.Release();
        }
    }

    private static List<string> ValidateRepositoryOverrides(UserState state, AppConfig config)
    {
        var errors = new List<string>();
        var repoLookup = new Dictionary<string, (ApplicationRecord App, RepositoryRecord Repo)>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in config.Applications)
        {
            foreach (var repo in app.Repositories)
            {
                repoLookup.TryAdd(repo.Id, (app, repo));
            }
        }

        var cleaned = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kvp in state.LocalRepositoryPathOverrides)
        {
            var repoId = kvp.Key?.Trim() ?? string.Empty;
            var rawPath = kvp.Value?.Trim().Trim('"') ?? string.Empty;
            if (string.IsNullOrEmpty(repoId) || string.IsNullOrEmpty(rawPath))
            {
                continue;
            }

            if (repoLookup.TryGetValue(repoId, out var match))
            {
                if (!string.IsNullOrWhiteSpace(match.App.RootPath))
                {
                    if (!PathGuard.TryResolveInsideRoot(match.App.RootPath, rawPath, out var resolved, out var pathError))
                    {
                        errors.Add($"Local override for '{match.Repo.Name}' in '{match.App.Name}': {pathError}");
                        continue;
                    }
                    cleaned[repoId] = Path.IsPathFullyQualified(rawPath) ? resolved : rawPath;
                }
                else if (!PathGuard.TryNormalizeRootPath(rawPath, out var normalized, out var pathError))
                {
                    errors.Add($"Local override for '{match.Repo.Name}' in '{match.App.Name}': {pathError}");
                    continue;
                }
                else
                {
                    cleaned[repoId] = normalized;
                }
            }
            else
            {
                cleaned[repoId] = rawPath;
            }
        }

        state.LocalRepositoryPathOverrides = cleaned;
        return errors;
    }

    private async Task<ConfigLoadResult> ReadConfigCoreAsync(CancellationToken cancellationToken)
    {
        var backups = ListBackupsCore();
        if (!File.Exists(_paths.ConfigFilePath))
        {
            var initial = new AppConfig();
            return new ConfigLoadResult(false, null, initial, backups);
        }

        try
        {
            var json = await File.ReadAllTextAsync(_paths.ConfigFilePath, cancellationToken).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (parsed is null)
            {
                return new ConfigLoadResult(true, "config.json deserialized to null.", null, backups);
            }

            parsed.Applications ??= [];
            ConfigMigrator.MigrateInPlace(parsed);
            return new ConfigLoadResult(false, null, parsed, backups);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new ConfigLoadResult(true, ex.Message, null, backups);
        }
    }

    private async Task<AppConfig> RequireValidConfigAsync(CancellationToken cancellationToken)
    {
        var result = await ReadConfigCoreAsync(cancellationToken).ConfigureAwait(false);
        if (result.IsCorrupt || result.Config is null)
        {
            throw new StorageConflictException(
                "config.json is corrupt and cannot be modified until restored from backup or fixed.");
        }

        return result.Config;
    }

    private async Task<AppConfig> BackupAndSaveConfigAsync(AppConfig config, CancellationToken cancellationToken)
    {
        _paths.EnsureCreated();

        if (File.Exists(_paths.ConfigFilePath))
        {
            var backupName = $"config-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}.json";
            var backupPath = Path.Combine(_paths.BackupsDirectory, backupName);
            File.Copy(_paths.ConfigFilePath, backupPath, overwrite: false);
            PruneBackupsCore();
        }

        config.Revision = Math.Max(1, config.Revision + 1);
        var serialized = JsonSerializer.Serialize(config, JsonOptions);
        await AtomicFileWriter.WriteAllTextAtomicAsync(_paths.ConfigFilePath, serialized, cancellationToken)
            .ConfigureAwait(false);

        return config;
    }

    private IReadOnlyList<BackupEntry> ListBackupsCore()
    {
        if (!Directory.Exists(_paths.BackupsDirectory))
        {
            return [];
        }

        return Directory.EnumerateFiles(_paths.BackupsDirectory, "config-*.json")
            .Select(path => new FileInfo(path))
            .OrderByDescending(fi => fi.CreationTimeUtc)
            .ThenByDescending(fi => fi.Name, StringComparer.Ordinal)
            .Select(fi => new BackupEntry(fi.Name, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero), fi.Length))
            .ToList();
    }

    private void PruneBackupsCore()
    {
        var files = Directory.EnumerateFiles(_paths.BackupsDirectory, "config-*.json")
            .Select(path => new FileInfo(path))
            .OrderByDescending(fi => fi.CreationTimeUtc)
            .ThenByDescending(fi => fi.Name, StringComparer.Ordinal)
            .Skip(MaxConfigBackups)
            .ToList();

        foreach (var stale in files)
        {
            try
            {
                stale.Delete();
            }
            catch
            {
                // Best effort pruning.
            }
        }
    }

    private async Task<UserState> ReadStateCoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_paths.StateFilePath))
        {
            return new UserState();
        }

        try
        {
            var json = await File.ReadAllTextAsync(_paths.StateFilePath, cancellationToken).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize<UserState>(json, JsonOptions) ?? new UserState();
            NormalizeState(parsed);
            return parsed;
        }
        catch (JsonException)
        {
            var corruptCopy = Path.Combine(
                _paths.DataDirectory,
                $"state.corrupt.{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}.json");
            File.Copy(_paths.StateFilePath, corruptCopy, overwrite: false);
            return new UserState();
        }
    }

    private async Task SaveStateCoreAsync(UserState state, CancellationToken cancellationToken)
    {
        _paths.EnsureCreated();
        var serialized = JsonSerializer.Serialize(state, JsonOptions);
        await AtomicFileWriter.WriteAllTextAtomicAsync(_paths.StateFilePath, serialized, cancellationToken)
            .ConfigureAwait(false);
    }

    private static void NormalizeState(UserState state)
    {
        state.Favourites = (state.Favourites ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        state.RecentApplicationIds = (state.RecentApplicationIds ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();
        state.LastSelectedEnvironmentByApp ??= new Dictionary<string, string>(StringComparer.Ordinal);
        state.Theme = string.Equals(state.Theme, "dark", StringComparison.OrdinalIgnoreCase) ? "dark" : "light";
        state.ToolPaths ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        state.LocalRepositoryPathOverrides ??= new Dictionary<string, string>(StringComparer.Ordinal);
        state.CommandApprovals ??= new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private static void VerifyRevision(int expectedRevision, int actualRevision)
    {
        if (expectedRevision != actualRevision)
        {
            throw new StorageConflictException(
                $"Configuration was modified elsewhere (expected revision {expectedRevision}, current revision {actualRevision}). Reload and try again.");
        }
    }

    private static ImportPreviewResult BuildImportPreview(
        string rawJson,
        IReadOnlyList<ApplicationRecord> existingApps,
        bool merge)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return new ImportPreviewResult(false, ["Import JSON is empty."], [], [], [], 0, null);
        }

        AppConfig? parsed = null;
        var warnings = new List<string>();

        if (PrototypeImporter.TryConvertPrototypeAppsJson(rawJson, out var converted, out var protoWarnings, out var protoErrors))
        {
            warnings.AddRange(protoWarnings);
            if (protoErrors.Count > 0)
            {
                return new ImportPreviewResult(false, protoErrors, warnings, [], [], 0, null);
            }
            parsed = converted;
        }
        else
        {
            try
            {
                parsed = JsonSerializer.Deserialize<AppConfig>(rawJson, JsonOptions);
            }
            catch (JsonException ex)
            {
                return new ImportPreviewResult(false, [$"Invalid JSON: {ex.Message}"], [], [], [], 0, null);
            }
        }

        if (parsed is null)
        {
            return new ImportPreviewResult(false, ["Import JSON deserialized to null."], [], [], [], 0, null);
        }

        if (ConfigMigrator.MigrateInPlace(parsed))
        {
            warnings.Add("Migrated legacy configuration fields (empty placeholder repositories / project root metadata).");
        }

        var errors = ConfigValidator.NormalizeAndValidateConfig(parsed);
        if (errors.Count > 0)
        {
            return new ImportPreviewResult(false, errors, warnings, [], [], 0, null);
        }

        var existingById = existingApps.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        var existingByName = existingApps.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);

        var added = new List<string>();
        var updated = new List<string>();
        var unchanged = 0;

        foreach (var app in parsed.Applications)
        {
            if (existingById.TryGetValue(app.Id, out var match) ||
                existingByName.TryGetValue(app.Name, out match))
            {
                var incomingJson = JsonSerializer.Serialize(app, JsonOptions);
                var existingJson = JsonSerializer.Serialize(match, JsonOptions);
                if (string.Equals(incomingJson, existingJson, StringComparison.Ordinal))
                {
                    unchanged++;
                }
                else
                {
                    updated.Add(app.Name);
                }
            }
            else
            {
                added.Add(app.Name);
            }
        }

        warnings.Add(merge
            ? "Applying a merge import adds/updates matching applications (a backup is created first) and clears all saved command approvals."
            : "Applying an import replaces the current application configuration (a backup is created first) and clears all saved command approvals.");

        return new ImportPreviewResult(true, [], warnings, added, updated, unchanged, parsed);
    }

    public void Dispose()
    {
        _lock.Dispose();
    }
}
