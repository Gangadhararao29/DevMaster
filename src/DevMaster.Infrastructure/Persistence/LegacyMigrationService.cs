using System.Text.Json;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using Microsoft.Data.Sqlite;

namespace DevMaster.Infrastructure.Persistence;

/// <summary>
/// Imports existing data from DevCompass (%LOCALAPPDATA%\DevCompass) and legacy Dev Doctor SQLite databases
/// without modifying original source files.
/// </summary>
public sealed class LegacyMigrationService : ILegacyMigrationService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly IDevMasterStore _store;

    public LegacyMigrationService(IDevMasterStore store)
    {
        _store = store;
    }

    public async Task<LegacyImportReport> ImportFromDevCompassDirectoryAsync(
        string devCompassDir,
        bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        var configPath = Path.Combine(devCompassDir, "config.json");
        var statePath = Path.Combine(devCompassDir, "state.json");
        var warnings = new List<string>();
        var errors = new List<string>();

        if (!File.Exists(configPath))
        {
            return new LegacyImportReport(
                false, "DevCompass", devCompassDir, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                warnings, [$"DevCompass config.json was not found at '{configPath}'."]);
        }

        var rawConfig = await File.ReadAllTextAsync(configPath, cancellationToken).ConfigureAwait(false);
        var existingProjects = await _store.ListProjectsAsync(cancellationToken).ConfigureAwait(false);
        var preview = ConfigTransferService.BuildImportPreview(rawConfig, existingProjects, merge: true);
        warnings.AddRange(preview.Warnings);

        if (!preview.IsValid || preview.NormalizedConfig is null)
        {
            errors.AddRange(preview.Errors);
            return new LegacyImportReport(
                false, "DevCompass", devCompassDir, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                warnings, errors);
        }

        DevCompassUserState? userState = null;
        if (File.Exists(statePath))
        {
            try
            {
                var rawState = await File.ReadAllTextAsync(statePath, cancellationToken).ConfigureAwait(false);
                userState = JsonSerializer.Deserialize<DevCompassUserState>(rawState, JsonOptions);
                if (userState?.CommandApprovals.Count > 0)
                {
                    warnings.Add(
                        $"Skipped {userState.CommandApprovals.Count} legacy command approval hash(es); fresh command approval is required in DevMaster.");
                }
            }
            catch (JsonException ex)
            {
                warnings.Add($"Could not parse state.json ({ex.Message}); personal overrides were skipped.");
            }
        }

        var config = preview.NormalizedConfig;
        var favSet = new HashSet<string>(userState?.Favourites ?? [], StringComparer.OrdinalIgnoreCase);

        if (dryRun)
        {
            return new LegacyImportReport(
                Succeeded: true,
                SourceKind: "DevCompass",
                SourcePath: devCompassDir,
                ProjectsImported: preview.AddedProjects.Count,
                ProjectsUpdated: preview.UpdatedProjects.Count,
                RepositoriesImported: config.Applications.Sum(a => a.Repositories.Count),
                FoldersImported: config.Applications.Sum(a => a.Folders.Count),
                EnvironmentsImported: config.Applications.Sum(a => a.Environments.Count),
                ResourcesImported: config.Applications.Sum(a => a.Environments.Sum(e => e.Resources.Count)),
                ToolOverridesImported: userState?.ToolPaths.Count(kv => !string.IsNullOrWhiteSpace(kv.Value)) ?? 0,
                RepoOverridesImported: userState?.LocalRepositoryPathOverrides.Count(kv => !string.IsNullOrWhiteSpace(kv.Value)) ?? 0,
                HistoryEntriesImported: 0,
                InstallationsImported: 0,
                ProfilesImported: 0,
                Warnings: warnings,
                Errors: errors);
        }

        var existingById = existingProjects.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var existingByName = existingProjects.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var imported = 0;
        var updated = 0;
        var repos = 0;
        var folders = 0;
        var envs = 0;
        var resources = 0;
        var toolOverridesImported = 0;
        var repoOverridesImported = 0;

        await _store.RunInTransactionAsync(async txCt =>
        {
            foreach (var project in config.Applications)
            {
                if (favSet.Contains(project.Id))
                {
                    project.IsFavourite = true;
                }

                if (existingById.TryGetValue(project.Id, out var match) ||
                    existingByName.TryGetValue(project.Name, out match))
                {
                    project.Id = match.Id;
                    PreserveExistingChildIds(project, match);

                    if (!AreProjectsEquivalent(project, match))
                    {
                        await _store.UpdateProjectAsync(project, match.Revision, txCt).ConfigureAwait(false);
                        updated++;
                    }
                }
                else
                {
                    await _store.CreateProjectAsync(project, txCt).ConfigureAwait(false);
                    imported++;
                }

                repos += project.Repositories.Count;
                folders += project.Folders.Count;
                envs += project.Environments.Count;
                resources += project.Environments.Sum(e => e.Resources.Count);
            }

            if (userState is not null)
            {
                foreach (var kv in userState.ToolPaths)
                {
                    if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                    await _store.SetToolPathOverrideAsync(kv.Key, kv.Value, txCt).ConfigureAwait(false);
                    toolOverridesImported++;
                }

                foreach (var kv in userState.LocalRepositoryPathOverrides)
                {
                    if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                    try
                    {
                        await _store.SetRepositoryPathOverrideAsync(kv.Key, kv.Value, txCt).ConfigureAwait(false);
                        repoOverridesImported++;
                    }
                    catch (DomainValidationException ex)
                    {
                        warnings.Add($"Skipped invalid repository path override for '{kv.Key}': {ex.Message}");
                    }
                }

                if (!string.IsNullOrWhiteSpace(userState.LastSelectedApplicationId))
                {
                    await _store.SaveAppSettingAsync(
                        "lastSelectedProjectId",
                        JsonSerializer.Serialize(userState.LastSelectedApplicationId, JsonOptions),
                        txCt).ConfigureAwait(false);
                }

                if (userState.LastSelectedEnvironmentByApp.Count > 0)
                {
                    await _store.SaveAppSettingAsync(
                        "lastSelectedEnvironmentByProject",
                        JsonSerializer.Serialize(userState.LastSelectedEnvironmentByApp, JsonOptions),
                        txCt).ConfigureAwait(false);
                }
            }
        }, cancellationToken).ConfigureAwait(false);

        return new LegacyImportReport(
            Succeeded: true,
            SourceKind: "DevCompass",
            SourcePath: devCompassDir,
            ProjectsImported: imported,
            ProjectsUpdated: updated,
            RepositoriesImported: repos,
            FoldersImported: folders,
            EnvironmentsImported: envs,
            ResourcesImported: resources,
            ToolOverridesImported: toolOverridesImported,
            RepoOverridesImported: repoOverridesImported,
            HistoryEntriesImported: 0,
            InstallationsImported: 0,
            ProfilesImported: 0,
            Warnings: warnings,
            Errors: errors);
    }

    public async Task<LegacyImportReport> ImportFromDevDoctorDatabaseAsync(
        string sqliteDbPath,
        bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        var warnings = new List<string>();
        var errors = new List<string>();

        if (!File.Exists(sqliteDbPath))
        {
            return new LegacyImportReport(
                false, "DevDoctor", sqliteDbPath, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                warnings, [$"Dev Doctor SQLite database was not found at '{sqliteDbPath}'."]);
        }

        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = sqliteDbPath,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString();

        var scanEntries = new List<ScanHistoryEntry>();
        var installEntries = new List<InstallationHistoryEntry>();
        var profiles = new List<DevelopmentProfile>();
        var feedEntries = new List<(string ToolId, string Payload, string FetchedAt)>();
        var metaEntries = new List<(string Key, string Eco, string Pkg, string Payload, string FetchedAt)>();

        try
        {
            using var src = new SqliteConnection(cs);
            await src.OpenAsync(cancellationToken).ConfigureAwait(false);

            var tables = GetTableNames(src);
            if (tables.Contains("scan_history"))
            {
                using var cmd = src.CreateCommand();
                cmd.CommandText = "SELECT id, scanned_at, kind, project_path, project_name, ready, summary, payload_json FROM scan_history;";
                using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    scanEntries.Add(new ScanHistoryEntry(
                        r.GetString(0),
                        r.GetString(1),
                        r.GetString(2),
                        r.IsDBNull(3) ? null : r.GetString(3),
                        r.IsDBNull(4) ? null : r.GetString(4),
                        r.IsDBNull(5) ? null : r.GetInt32(5) == 1,
                        r.GetString(6),
                        r.GetString(7)));
                }
            }

            if (tables.Contains("installation_history"))
            {
                using var cmd = src.CreateCommand();
                cmd.CommandText = "SELECT id, executed_at, plan_id, action_id, tool_id, package_id, target_version, status, summary, logs_json FROM installation_history;";
                using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    installEntries.Add(new InstallationHistoryEntry(
                        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                        r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9)));
                }
            }

            if (tables.Contains("custom_profiles"))
            {
                using var cmd = src.CreateCommand();
                cmd.CommandText = "SELECT payload_json FROM custom_profiles;";
                using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var raw = r.GetString(0);
                    try
                    {
                        var profile = JsonSerializer.Deserialize<DevelopmentProfile>(raw, JsonOptions);
                        if (profile is not null && !string.IsNullOrWhiteSpace(profile.Id) && profile.Rules.Count > 0)
                        {
                            profiles.Add(profile with { IsBuiltIn = false });
                        }
                    }
                    catch (JsonException)
                    {
                        warnings.Add("Skipped malformed custom profile JSON row in legacy Dev Doctor database.");
                    }
                }
            }

            if (tables.Contains("feed_cache"))
            {
                using var cmd = src.CreateCommand();
                cmd.CommandText = "SELECT tool_id, payload_json, fetched_at FROM feed_cache;";
                using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    feedEntries.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
                }
            }

            if (tables.Contains("package_metadata_cache"))
            {
                using var cmd = src.CreateCommand();
                cmd.CommandText = "SELECT cache_key, ecosystem, package_name, payload_json, fetched_at FROM package_metadata_cache;";
                using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    metaEntries.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)));
                }
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            errors.Add($"Failed reading legacy Dev Doctor database: {ex.Message}");
            return new LegacyImportReport(
                false, "DevDoctor", sqliteDbPath, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                warnings, errors);
        }

        if (!dryRun)
        {
            await _store.RunInTransactionAsync(async txCt =>
            {
                foreach (var scan in scanEntries)
                {
                    await _store.InsertScanHistoryAsync(scan, txCt).ConfigureAwait(false);
                }
                foreach (var inst in installEntries)
                {
                    await _store.InsertInstallationHistoryAsync(inst, txCt).ConfigureAwait(false);
                }
                foreach (var profile in profiles)
                {
                    await _store.SaveCustomProfileAsync(profile, txCt).ConfigureAwait(false);
                }
                foreach (var feed in feedEntries)
                {
                    await _store.SaveFeedCacheAsync(feed.ToolId, feed.Payload, feed.FetchedAt, txCt).ConfigureAwait(false);
                }
                foreach (var meta in metaEntries)
                {
                    await _store.SavePackageMetadataCacheAsync(meta.Key, meta.Eco, meta.Pkg, meta.Payload, meta.FetchedAt, txCt).ConfigureAwait(false);
                }
            }, cancellationToken).ConfigureAwait(false);
        }

        return new LegacyImportReport(
            Succeeded: true,
            SourceKind: "DevDoctor",
            SourcePath: sqliteDbPath,
            ProjectsImported: 0,
            ProjectsUpdated: 0,
            RepositoriesImported: 0,
            FoldersImported: 0,
            EnvironmentsImported: 0,
            ResourcesImported: 0,
            ToolOverridesImported: 0,
            RepoOverridesImported: 0,
            HistoryEntriesImported: scanEntries.Count,
            InstallationsImported: installEntries.Count,
            ProfilesImported: profiles.Count,
            Warnings: warnings,
            Errors: errors);
    }

    private static void PreserveExistingChildIds(ProjectRecord incoming, ProjectRecord existing)
    {
        foreach (var repo in incoming.Repositories)
        {
            var matchRepo = existing.Repositories.FirstOrDefault(r =>
                r.Id.Equals(repo.Id, StringComparison.OrdinalIgnoreCase) ||
                r.Name.Equals(repo.Name, StringComparison.OrdinalIgnoreCase));
            if (matchRepo is not null)
            {
                repo.Id = matchRepo.Id;
            }
        }

        foreach (var folder in incoming.Folders)
        {
            var matchFolder = existing.Folders.FirstOrDefault(f =>
                f.Id.Equals(folder.Id, StringComparison.OrdinalIgnoreCase) ||
                f.Name.Equals(folder.Name, StringComparison.OrdinalIgnoreCase));
            if (matchFolder is not null)
            {
                folder.Id = matchFolder.Id;
            }
        }

        foreach (var env in incoming.Environments)
        {
            var matchEnv = existing.Environments.FirstOrDefault(e =>
                e.Id.Equals(env.Id, StringComparison.OrdinalIgnoreCase) ||
                e.Name.Equals(env.Name, StringComparison.OrdinalIgnoreCase));
            if (matchEnv is not null)
            {
                env.Id = matchEnv.Id;
                foreach (var res in env.Resources)
                {
                    var matchRes = matchEnv.Resources.FirstOrDefault(r =>
                        r.Id.Equals(res.Id, StringComparison.OrdinalIgnoreCase) ||
                        r.Label.Equals(res.Label, StringComparison.OrdinalIgnoreCase));
                    if (matchRes is not null)
                    {
                        res.Id = matchRes.Id;
                    }
                }
            }
        }
    }

    private static bool AreProjectsEquivalent(ProjectRecord incoming, ProjectRecord existing)
    {
        var incomingCopy = JsonSerializer.Deserialize<ProjectRecord>(JsonSerializer.Serialize(incoming, JsonOptions), JsonOptions);
        var existingCopy = JsonSerializer.Deserialize<ProjectRecord>(JsonSerializer.Serialize(existing, JsonOptions), JsonOptions);
        if (incomingCopy is null || existingCopy is null) return false;

        incomingCopy.Revision = existingCopy.Revision;

        return JsonSerializer.Serialize(incomingCopy, JsonOptions) ==
               JsonSerializer.Serialize(existingCopy, JsonOptions);
    }

    private static HashSet<string> GetTableNames(SqliteConnection conn)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table';";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            names.Add(r.GetString(0));
        }
        return names;
    }
}
