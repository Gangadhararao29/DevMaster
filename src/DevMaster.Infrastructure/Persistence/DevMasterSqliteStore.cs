using System.Text.Json;
using DevMaster.Core.Common;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using Microsoft.Data.Sqlite;

namespace DevMaster.Infrastructure.Persistence;

/// <summary>
/// Thread-safe parameterized SQLite persistence store for DevMaster operational data.
/// </summary>
public sealed class DevMasterSqliteStore : IDevMasterStore, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _dbPath;
    private readonly string? _backupsDir;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly AsyncLocal<(SqliteConnection Conn, SqliteTransaction Tx)?> _ambientTx = new();
    private SqliteConnection? _sharedMemoryConnection;

    public DevMasterSqliteStore(AppPaths paths)
        : this(paths.DatabasePath, paths.BackupsDirectory)
    {
    }

    public DevMasterSqliteStore(string dbPath, string? backupsDirectory = null)
    {
        _dbPath = dbPath;
        _backupsDir = backupsDirectory;

        if (string.Equals(_dbPath, ":memory:", StringComparison.OrdinalIgnoreCase))
        {
            _sharedMemoryConnection = DatabaseMigrator.OpenConfiguredConnection(":memory:");
            ApplyMigrationsOnConnection(_sharedMemoryConnection);
        }
        else
        {
            DatabaseMigrator.ApplyPendingMigrations(_dbPath, _backupsDir);
        }
    }

    public int GetSchemaVersion()
    {
        _gate.Wait();
        try
        {
            return ExecuteWithConnection(DatabaseMigrator.GetCurrentSchemaVersion);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ProjectRecord>> ListProjectsAsync(CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection<IReadOnlyList<ProjectRecord>>(conn => ReadAllProjects(conn));
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public Task ResetAllDataAsync(CancellationToken cancellationToken = default) =>
        ResetAllDataAsync(10, cancellationToken);

    public async Task ResetAllDataAsync(int retentionCount, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", retentionCount);
            }

            ExecuteWithConnection(conn =>
            {
                var (tx, ownsTx) = BeginOrReuseTransaction(conn);
                try
                {
                    string[] tables =
                    [
                        "saved_commands",
                        "resources",
                        "environments",
                        "project_folders",
                        "repositories",
                        "projects",
                        "tool_detections",
                        "tool_definitions",
                        "profile_rules",
                        "development_profiles",
                        "scan_history",
                        "project_analysis_history",
                        "remediation_actions",
                        "remediation_plans",
                        "installation_history",
                        "application_settings",
                        "tool_path_overrides",
                        "repository_path_overrides",
                        "command_approvals",
                        "feed_cache",
                        "package_metadata_cache"
                    ];

                    foreach (var table in tables)
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.Transaction = tx;
                        cmd.CommandText = $"DELETE FROM {table};";
                        cmd.ExecuteNonQuery();
                    }

                    if (ownsTx) tx.Commit();
                    return 0;
                }
                finally
                {
                    if (ownsTx) tx.Dispose();
                }
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<ProjectRecord?> GetProjectAsync(string projectId, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection(conn =>
            {
                var all = ReadAllProjects(conn, projectId);
                return all.FirstOrDefault();
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<ProjectRecord> CreateProjectAsync(ProjectRecord project, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        var errors = ProjectValidator.NormalizeAndValidateProject(project, requireRootPath: !string.IsNullOrWhiteSpace(project.RootPath));
        if (errors.Count > 0)
        {
            throw new DomainValidationException(errors);
        }

        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection(conn =>
            {
                if (ProjectExistsByIdOrName(conn, project.Id, project.Name, excludeId: null, out var dupError))
                {
                    throw new DomainValidationException([dupError!]);
                }

                project.Revision = 1;
                var (tx, ownsTx) = BeginOrReuseTransaction(conn);
                try
                {
                    InsertProjectCore(conn, tx, project);
                    if (ownsTx) tx.Commit();
                    return project;
                }
                finally
                {
                    if (ownsTx) tx.Dispose();
                }
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<ProjectRecord> UpdateProjectAsync(
        ProjectRecord project,
        int expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection(conn =>
            {
                var existing = ReadAllProjects(conn, project.Id).FirstOrDefault()
                    ?? throw new DomainNotFoundException($"Project '{project.Id}' was not found.");

                if (existing.Revision != expectedRevision)
                {
                    throw new DomainConflictException(
                        $"Project '{existing.Name}' was modified elsewhere (expected revision {expectedRevision}, current {existing.Revision}).");
                }

                project.Id = existing.Id;
                var requireRoot = !string.IsNullOrWhiteSpace(existing.RootPath);
                var errors = ProjectValidator.NormalizeAndValidateProject(project, requireRootPath: requireRoot);
                if (errors.Count > 0)
                {
                    throw new DomainValidationException(errors);
                }

                if (ProjectExistsByIdOrName(conn, project.Id, project.Name, excludeId: existing.Id, out var dupError))
                {
                    throw new DomainValidationException([dupError!]);
                }

                project.Revision = existing.Revision + 1;

                var (tx, ownsTx) = BeginOrReuseTransaction(conn);
                try
                {
                    DeleteProjectChildren(conn, tx, existing.Id);
                    UpdateProjectHeader(conn, tx, project);
                    InsertProjectChildren(conn, tx, project);
                    if (ownsTx) tx.Commit();
                    return project;
                }
                finally
                {
                    if (ownsTx) tx.Dispose();
                }
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task DeleteProjectAsync(string projectId, int expectedRevision, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                var existing = ReadAllProjects(conn, projectId).FirstOrDefault()
                    ?? throw new DomainNotFoundException($"Project '{projectId}' was not found.");

                if (existing.Revision != expectedRevision)
                {
                    throw new DomainConflictException(
                        $"Project '{existing.Name}' was modified elsewhere (expected revision {expectedRevision}, current {existing.Revision}).");
                }

                var (tx, ownsTx) = BeginOrReuseTransaction(conn);
                try
                {
                    foreach (var repo in existing.Repositories)
                    {
                        using var delOverride = CreateCommand(conn);
                        delOverride.Transaction = tx;
                        delOverride.CommandText = "DELETE FROM repository_path_overrides WHERE repository_id = $repoId;";
                        delOverride.Parameters.AddWithValue("$repoId", repo.Id);
                        delOverride.ExecuteNonQuery();
                    }

                    using var delProj = CreateCommand(conn);
                    delProj.Transaction = tx;
                    delProj.CommandText = "DELETE FROM projects WHERE id = $id;";
                    delProj.Parameters.AddWithValue("$id", existing.Id);
                    delProj.ExecuteNonQuery();

                    if (ownsTx) tx.Commit();
                    return 0;
                }
                finally
                {
                    if (ownsTx) tx.Dispose();
                }
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task SetProjectFavouriteAsync(string projectId, bool isFavourite, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = "UPDATE projects SET is_favourite = $fav, updated_at = $now WHERE id = $id;";
                cmd.Parameters.AddWithValue("$fav", isFavourite ? 1 : 0);
                cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
                cmd.Parameters.AddWithValue("$id", projectId);
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task TouchProjectOpenedAsync(string projectId, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = "UPDATE projects SET last_opened_at = $now WHERE id = $id;";
                cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
                cmd.Parameters.AddWithValue("$id", projectId);
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<IReadOnlyDictionary<string, string>> GetToolPathOverridesAsync(CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection(conn =>
            {
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                using var cmd = CreateCommand(conn);
                cmd.CommandText = "SELECT tool_id, executable_path FROM tool_path_overrides;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    map[reader.GetString(0)] = reader.GetString(1);
                }
                return map;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task SetToolPathOverrideAsync(string toolId, string? executablePath, CancellationToken cancellationToken = default)
    {
        var normalizedId = ProjectValidator.NormalizeToolId(toolId);
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                if (string.IsNullOrWhiteSpace(executablePath))
                {
                    cmd.CommandText = "DELETE FROM tool_path_overrides WHERE tool_id = $id;";
                    cmd.Parameters.AddWithValue("$id", normalizedId);
                }
                else
                {
                    cmd.CommandText = """
                        INSERT INTO tool_path_overrides (tool_id, executable_path, updated_at)
                        VALUES ($id, $path, $now)
                        ON CONFLICT(tool_id) DO UPDATE SET executable_path = excluded.executable_path, updated_at = excluded.updated_at;
                        """;
                    cmd.Parameters.AddWithValue("$id", normalizedId);
                    cmd.Parameters.AddWithValue("$path", executablePath.Trim().Trim('"'));
                    cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
                }
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<IReadOnlyDictionary<string, string>> GetRepositoryPathOverridesAsync(CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection(conn =>
            {
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                using var cmd = CreateCommand(conn);
                cmd.CommandText = "SELECT repository_id, local_path FROM repository_path_overrides;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    map[reader.GetString(0)] = reader.GetString(1);
                }
                return map;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task SetRepositoryPathOverrideAsync(string repositoryId, string? localPath, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                var trimmed = localPath?.Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(trimmed))
                {
                    var ownerProject = FindProjectByRepositoryId(conn, repositoryId);
                    if (ownerProject is not null && !string.IsNullOrWhiteSpace(ownerProject.RootPath))
                    {
                        if (!PathGuard.TryResolveInsideRoot(ownerProject.RootPath, trimmed, out var resolved, out var err))
                        {
                            throw new DomainValidationException([err ?? $"Override escapes project root '{ownerProject.RootPath}'."]);
                        }
                        if (Path.IsPathFullyQualified(trimmed))
                        {
                            trimmed = resolved;
                        }
                    }
                    else if (!PathGuard.TryNormalizeRootPath(trimmed, out var normalized, out var normErr))
                    {
                        throw new DomainValidationException([normErr ?? "Repository override path is invalid."]);
                    }
                    else
                    {
                        trimmed = normalized;
                    }
                }

                using var cmd = CreateCommand(conn);
                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    cmd.CommandText = "DELETE FROM repository_path_overrides WHERE repository_id = $id;";
                    cmd.Parameters.AddWithValue("$id", repositoryId);
                }
                else
                {
                    cmd.CommandText = """
                        INSERT INTO repository_path_overrides (repository_id, local_path, updated_at)
                        VALUES ($id, $path, $now)
                        ON CONFLICT(repository_id) DO UPDATE SET local_path = excluded.local_path, updated_at = excluded.updated_at;
                        """;
                    cmd.Parameters.AddWithValue("$id", repositoryId);
                    cmd.Parameters.AddWithValue("$path", trimmed);
                    cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
                }
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<CommandApprovalRecord?> GetCommandApprovalAsync(string approvalKey, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = """
                    SELECT approval_key, fingerprint_sha256, executable, arguments_json, working_directory, approved_at
                    FROM command_approvals WHERE approval_key = $key;
                    """;
                cmd.Parameters.AddWithValue("$key", approvalKey);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) return null;
                var args = JsonSerializer.Deserialize<List<string>>(r.GetString(3), JsonOptions) ?? [];
                return new CommandApprovalRecord(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetString(2),
                    args,
                    r.GetString(4),
                    r.GetString(5));
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task SaveCommandApprovalAsync(CommandApprovalRecord approval, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = """
                    INSERT INTO command_approvals (approval_key, fingerprint_sha256, executable, arguments_json, working_directory, approved_at)
                    VALUES ($key, $hash, $exe, $args, $wd, $at)
                    ON CONFLICT(approval_key) DO UPDATE SET
                        fingerprint_sha256 = excluded.fingerprint_sha256,
                        executable = excluded.executable,
                        arguments_json = excluded.arguments_json,
                        working_directory = excluded.working_directory,
                        approved_at = excluded.approved_at;
                    """;
                cmd.Parameters.AddWithValue("$key", approval.ApprovalKey);
                cmd.Parameters.AddWithValue("$hash", approval.FingerprintSha256);
                cmd.Parameters.AddWithValue("$exe", approval.Executable);
                cmd.Parameters.AddWithValue("$args", JsonSerializer.Serialize(approval.Arguments, JsonOptions));
                cmd.Parameters.AddWithValue("$wd", approval.WorkingDirectory);
                cmd.Parameters.AddWithValue("$at", approval.ApprovedAt);
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task ClearCommandApprovalsAsync(CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = "DELETE FROM command_approvals;";
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<IReadOnlyList<DevelopmentProfile>> ListCustomProfilesAsync(CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection(conn =>
            {
                var list = new List<DevelopmentProfile>();
                using var cmd = CreateCommand(conn);
                cmd.CommandText = "SELECT payload_json FROM development_profiles ORDER BY name ASC;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    try
                    {
                        var profile = JsonSerializer.Deserialize<DevelopmentProfile>(r.GetString(0), JsonOptions);
                        if (profile is not null) list.Add(profile);
                    }
                    catch
                    {
                        // Skip corrupt profile row.
                    }
                }
                return list;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task SaveCustomProfileAsync(DevelopmentProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                var (tx, ownsTx) = BeginOrReuseTransaction(conn);
                try
                {
                    var payload = JsonSerializer.Serialize(profile, JsonOptions);
                var now = DateTimeOffset.UtcNow.ToString("O");

                using (var cmd = CreateCommand(conn))
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO development_profiles (id, name, description, is_built_in, payload_json, updated_at)
                        VALUES ($id, $name, $desc, $builtIn, $payload, $now)
                        ON CONFLICT(id) DO UPDATE SET
                            name = excluded.name,
                            description = excluded.description,
                            payload_json = excluded.payload_json,
                            updated_at = excluded.updated_at;
                        """;
                    cmd.Parameters.AddWithValue("$id", profile.Id);
                    cmd.Parameters.AddWithValue("$name", profile.Name);
                    cmd.Parameters.AddWithValue("$desc", profile.Description);
                    cmd.Parameters.AddWithValue("$builtIn", profile.IsBuiltIn ? 1 : 0);
                    cmd.Parameters.AddWithValue("$payload", payload);
                    cmd.Parameters.AddWithValue("$now", now);
                    cmd.ExecuteNonQuery();
                }

                using (var delRules = CreateCommand(conn))
                {
                    delRules.Transaction = tx;
                    delRules.CommandText = "DELETE FROM profile_rules WHERE profile_id = $pid;";
                    delRules.Parameters.AddWithValue("$pid", profile.Id);
                    delRules.ExecuteNonQuery();
                }

                foreach (var rule in profile.Rules)
                {
                    using var insRule = CreateCommand(conn);
                    insRule.Transaction = tx;
                    insRule.CommandText = """
                        INSERT INTO profile_rules (id, profile_id, tool_id, required, compatible_range, recommended_version, validation_rule)
                        VALUES ($id, $pid, $tid, $req, $compat, $rec, $valRule);
                        """;
                    insRule.Parameters.AddWithValue("$id", $"{profile.Id}:{rule.ToolId}");
                    insRule.Parameters.AddWithValue("$pid", profile.Id);
                    insRule.Parameters.AddWithValue("$tid", rule.ToolId);
                    insRule.Parameters.AddWithValue("$req", rule.Required ? 1 : 0);
                    insRule.Parameters.AddWithValue("$compat", rule.CompatibleRange);
                    insRule.Parameters.AddWithValue("$rec", rule.RecommendedVersion);
                    insRule.Parameters.AddWithValue("$valRule", (object?)rule.ValidationRule ?? DBNull.Value);
                    insRule.ExecuteNonQuery();
                }

                    if (ownsTx) tx.Commit();
                    return 0;
                }
                finally
                {
                    if (ownsTx) tx.Dispose();
                }
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task DeleteCustomProfileAsync(string profileId, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = "DELETE FROM development_profiles WHERE id = $id AND is_built_in = 0;";
                cmd.Parameters.AddWithValue("$id", profileId);
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task InsertScanHistoryAsync(ScanHistoryEntry entry, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = """
                    INSERT OR IGNORE INTO scan_history (id, scanned_at, kind, project_id, project_path, project_name, ready, summary, payload_json, duration_ms)
                    VALUES ($id, $at, $kind, $pid, $ppath, $pname, $ready, $summary, $payload, $dur);
                    """;
                cmd.Parameters.AddWithValue("$id", entry.Id);
                cmd.Parameters.AddWithValue("$at", entry.ScannedAt);
                cmd.Parameters.AddWithValue("$kind", entry.Kind);
                cmd.Parameters.AddWithValue("$pid", (object?)entry.ProjectId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$ppath", (object?)entry.ProjectPath ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$pname", (object?)entry.ProjectName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$ready", entry.Ready.HasValue ? (entry.Ready.Value ? 1 : 0) : DBNull.Value);
                cmd.Parameters.AddWithValue("$summary", entry.Summary);
                cmd.Parameters.AddWithValue("$payload", entry.PayloadJson);
                cmd.Parameters.AddWithValue("$dur", (object?)entry.DurationMs ?? DBNull.Value);
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ScanHistoryEntry>> ListScanHistoryAsync(
        int limit = 50,
        string? kindFilter = null,
        CancellationToken cancellationToken = default)
    {
        var safeLimit = Math.Clamp(limit, 1, 500);
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection(conn =>
            {
                var list = new List<ScanHistoryEntry>();
                using var cmd = CreateCommand(conn);
                cmd.CommandText = string.IsNullOrWhiteSpace(kindFilter)
                    ? """
                      SELECT id, scanned_at, kind, project_path, project_name, ready, summary, payload_json, project_id, duration_ms
                      FROM scan_history
                      ORDER BY scanned_at DESC
                      LIMIT $limit;
                      """
                    : """
                      SELECT id, scanned_at, kind, project_path, project_name, ready, summary, payload_json, project_id, duration_ms
                      FROM scan_history
                      WHERE kind = $kind
                      ORDER BY scanned_at DESC
                      LIMIT $limit;
                      """;
                if (!string.IsNullOrWhiteSpace(kindFilter))
                {
                    cmd.Parameters.AddWithValue("$kind", kindFilter);
                }
                cmd.Parameters.AddWithValue("$limit", safeLimit);

                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new ScanHistoryEntry(
                        Id: r.GetString(0),
                        ScannedAt: r.GetString(1),
                        Kind: r.GetString(2),
                        ProjectPath: r.IsDBNull(3) ? null : r.GetString(3),
                        ProjectName: r.IsDBNull(4) ? null : r.GetString(4),
                        Ready: r.IsDBNull(5) ? null : r.GetInt32(5) == 1,
                        Summary: r.GetString(6),
                        PayloadJson: r.GetString(7),
                        ProjectId: r.IsDBNull(8) ? null : r.GetString(8),
                        DurationMs: r.IsDBNull(9) ? null : r.GetInt64(9)));
                }
                return list;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task InsertInstallationHistoryAsync(InstallationHistoryEntry entry, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = """
                    INSERT OR IGNORE INTO installation_history (id, executed_at, plan_id, action_id, tool_id, package_id, target_version, status, summary, logs_json)
                    VALUES ($id, $at, $planId, $actId, $toolId, $pkgId, $ver, $status, $summary, $logs);
                    """;
                cmd.Parameters.AddWithValue("$id", entry.Id);
                cmd.Parameters.AddWithValue("$at", entry.ExecutedAt);
                cmd.Parameters.AddWithValue("$planId", entry.PlanId);
                cmd.Parameters.AddWithValue("$actId", entry.ActionId);
                cmd.Parameters.AddWithValue("$toolId", entry.ToolId);
                cmd.Parameters.AddWithValue("$pkgId", entry.PackageId);
                cmd.Parameters.AddWithValue("$ver", entry.TargetVersion);
                cmd.Parameters.AddWithValue("$status", entry.Status);
                cmd.Parameters.AddWithValue("$summary", entry.Summary);
                cmd.Parameters.AddWithValue("$logs", entry.LogsJson);
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<IReadOnlyList<InstallationHistoryEntry>> ListInstallationHistoryAsync(int limit = 50, CancellationToken cancellationToken = default)
    {
        var safeLimit = Math.Clamp(limit, 1, 500);
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection(conn =>
            {
                var list = new List<InstallationHistoryEntry>();
                using var cmd = CreateCommand(conn);
                cmd.CommandText = """
                    SELECT id, executed_at, plan_id, action_id, tool_id, package_id, target_version, status, summary, logs_json
                    FROM installation_history
                    ORDER BY executed_at DESC
                    LIMIT $limit;
                    """;
                cmd.Parameters.AddWithValue("$limit", safeLimit);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new InstallationHistoryEntry(
                        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                        r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9)));
                }
                return list;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<(string PayloadJson, string FetchedAt)?> GetFeedCacheAsync(string toolId, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection<(string, string)?>(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = "SELECT payload_json, fetched_at FROM feed_cache WHERE tool_id = $id;";
                cmd.Parameters.AddWithValue("$id", toolId);
                using var r = cmd.ExecuteReader();
                return r.Read() ? (r.GetString(0), r.GetString(1)) : null;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task SaveFeedCacheAsync(string toolId, string payloadJson, string fetchedAt, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = """
                    INSERT INTO feed_cache (tool_id, payload_json, fetched_at)
                    VALUES ($id, $payload, $at)
                    ON CONFLICT(tool_id) DO UPDATE SET payload_json = excluded.payload_json, fetched_at = excluded.fetched_at;
                    """;
                cmd.Parameters.AddWithValue("$id", toolId);
                cmd.Parameters.AddWithValue("$payload", payloadJson);
                cmd.Parameters.AddWithValue("$at", fetchedAt);
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<(string PayloadJson, string FetchedAt)?> GetPackageMetadataCacheAsync(string cacheKey, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection<(string, string)?>(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = "SELECT payload_json, fetched_at FROM package_metadata_cache WHERE cache_key = $key;";
                cmd.Parameters.AddWithValue("$key", cacheKey);
                using var r = cmd.ExecuteReader();
                return r.Read() ? (r.GetString(0), r.GetString(1)) : null;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task SavePackageMetadataCacheAsync(
        string cacheKey,
        string ecosystem,
        string packageName,
        string payloadJson,
        string fetchedAt,
        CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = """
                    INSERT INTO package_metadata_cache (cache_key, ecosystem, package_name, payload_json, fetched_at)
                    VALUES ($key, $eco, $pkg, $payload, $at)
                    ON CONFLICT(cache_key) DO UPDATE SET payload_json = excluded.payload_json, fetched_at = excluded.fetched_at;
                    """;
                cmd.Parameters.AddWithValue("$key", cacheKey);
                cmd.Parameters.AddWithValue("$eco", ecosystem);
                cmd.Parameters.AddWithValue("$pkg", packageName);
                cmd.Parameters.AddWithValue("$payload", payloadJson);
                cmd.Parameters.AddWithValue("$at", fetchedAt);
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<string?> GetAppSettingAsync(string key, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = "SELECT value_json FROM application_settings WHERE key = $key;";
                cmd.Parameters.AddWithValue("$key", key);
                return cmd.ExecuteScalar() as string;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task SaveAppSettingAsync(string key, string valueJson, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = """
                    INSERT INTO application_settings (key, value_json, updated_at)
                    VALUES ($key, $val, $now)
                    ON CONFLICT(key) DO UPDATE SET value_json = excluded.value_json, updated_at = excluded.updated_at;
                    """;
                cmd.Parameters.AddWithValue("$key", key);
                cmd.Parameters.AddWithValue("$val", valueJson);
                cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task SaveToolDetectionsAsync(IReadOnlyList<DetectionResult> detections, string scannedAt, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                var (tx, ownsTx) = BeginOrReuseTransaction(conn);
                try
                {
                    foreach (var det in detections)
                    {
                        using var cmd = CreateCommand(conn);
                        cmd.Transaction = tx;
                        cmd.CommandText = """
                            INSERT INTO tool_detections (tool_id, status, active_version, active_path, payload_json, scanned_at)
                            VALUES ($id, $status, $ver, $path, $payload, $at)
                            ON CONFLICT(tool_id) DO UPDATE SET
                                status = excluded.status,
                                active_version = excluded.active_version,
                                active_path = excluded.active_path,
                                payload_json = excluded.payload_json,
                                scanned_at = excluded.scanned_at;
                            """;
                        cmd.Parameters.AddWithValue("$id", det.ToolId);
                        cmd.Parameters.AddWithValue("$status", det.Status.ToString());
                        cmd.Parameters.AddWithValue("$ver", (object?)det.ActiveVersion ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("$path", (object?)det.ActivePath ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(det, JsonOptions));
                        cmd.Parameters.AddWithValue("$at", scannedAt);
                        cmd.ExecuteNonQuery();
                    }
                    if (ownsTx) tx.Commit();
                    return 0;
                }
                finally
                {
                    if (ownsTx) tx.Dispose();
                }
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task<IReadOnlyList<DetectionResult>> GetLatestToolDetectionsAsync(CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteWithConnection(conn =>
            {
                var list = new List<DetectionResult>();
                using var cmd = CreateCommand(conn);
                cmd.CommandText = "SELECT payload_json FROM tool_detections ORDER BY tool_id ASC;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    try
                    {
                        var item = JsonSerializer.Deserialize<DetectionResult>(r.GetString(0), JsonOptions);
                        if (item is not null) list.Add(item);
                    }
                    catch
                    {
                        // Ignore malformed cache row.
                    }
                }
                return list;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task SaveRemediationPlanAsync(RemediationPlan plan, string planKind, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                var (tx, ownsTx) = BeginOrReuseTransaction(conn);
                try
                {
                    using (var cmd = CreateCommand(conn))
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = """
                            INSERT INTO remediation_plans (plan_id, plan_kind, project_path, created_at, expires_at, payload_json)
                            VALUES ($pid, $kind, $ppath, $cat, $eat, $payload)
                            ON CONFLICT(plan_id) DO UPDATE SET payload_json = excluded.payload_json;
                            """;
                        cmd.Parameters.AddWithValue("$pid", plan.PlanId);
                        cmd.Parameters.AddWithValue("$kind", planKind);
                        cmd.Parameters.AddWithValue("$ppath", plan.ProjectPath);
                        cmd.Parameters.AddWithValue("$cat", plan.CreatedAt);
                        cmd.Parameters.AddWithValue("$eat", plan.ExpiresAt);
                        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(plan, JsonOptions));
                        cmd.ExecuteNonQuery();
                    }

                    foreach (var act in plan.Actions)
                    {
                        using var actCmd = CreateCommand(conn);
                        actCmd.Transaction = tx;
                        actCmd.CommandText = """
                            INSERT INTO remediation_actions (action_id, plan_id, tool_or_pkg_id, action_kind, status, target_version, logs_json)
                            VALUES ($aid, $pid, $tid, $akind, $status, $ver, $logs)
                            ON CONFLICT(action_id) DO UPDATE SET status = excluded.status, logs_json = excluded.logs_json;
                            """;
                        actCmd.Parameters.AddWithValue("$aid", act.ActionId);
                        actCmd.Parameters.AddWithValue("$pid", plan.PlanId);
                        actCmd.Parameters.AddWithValue("$tid", act.ToolId);
                        actCmd.Parameters.AddWithValue("$akind", act.ActionKind);
                        actCmd.Parameters.AddWithValue("$status", act.Status.ToString());
                        actCmd.Parameters.AddWithValue("$ver", act.TargetVersion);
                        actCmd.Parameters.AddWithValue("$logs", JsonSerializer.Serialize(act.Logs, JsonOptions));
                        actCmd.ExecuteNonQuery();
                    }

                    if (ownsTx) tx.Commit();
                    return 0;
                }
                finally
                {
                    if (ownsTx) tx.Dispose();
                }
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task UpdateRemediationActionAsync(string planId, PlanAction action, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ambientTx.Value is null)
            {
                CreateBackupCore("pre-reset", 10);
            }

            ExecuteWithConnection(conn =>
            {
                using var cmd = CreateCommand(conn);
                cmd.CommandText = """
                    UPDATE remediation_actions
                    SET status = $status, logs_json = $logs
                    WHERE action_id = $aid AND plan_id = $pid;
                    """;
                cmd.Parameters.AddWithValue("$status", action.Status.ToString());
                cmd.Parameters.AddWithValue("$logs", JsonSerializer.Serialize(action.Logs, JsonOptions));
                cmd.Parameters.AddWithValue("$aid", action.ActionId);
                cmd.Parameters.AddWithValue("$pid", planId);
                cmd.ExecuteNonQuery();
                return 0;
            });
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public async Task RunInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_ambientTx.Value is not null)
        {
            await action(cancellationToken).ConfigureAwait(false);
            return;
        }

        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_sharedMemoryConnection is not null)
            {
                using var tx = _sharedMemoryConnection.BeginTransaction();
                _ambientTx.Value = (_sharedMemoryConnection, tx);
                try
                {
                    await action(cancellationToken).ConfigureAwait(false);
                    tx.Commit();
                }
                catch
                {
                    tx.Rollback();
                    throw;
                }
                finally
                {
                    _ambientTx.Value = null;
                }
            }
            else
            {
                using var conn = DatabaseMigrator.OpenConfiguredConnection(_dbPath);
                using var tx = conn.BeginTransaction();
                _ambientTx.Value = (conn, tx);
                try
                {
                    await action(cancellationToken).ConfigureAwait(false);
                    tx.Commit();
                }
                catch
                {
                    tx.Rollback();
                    throw;
                }
                finally
                {
                    _ambientTx.Value = null;
                }
            }
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    private async Task<bool> AcquireGateAsync(CancellationToken ct)
    {
        if (_ambientTx.Value is not null) return false;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        return true;
    }

    private (SqliteTransaction Tx, bool OwnsTx) BeginOrReuseTransaction(SqliteConnection conn)
    {
        if (_ambientTx.Value is { } active)
        {
            return (active.Tx, false);
        }
        return (conn.BeginTransaction(), true);
    }

    private SqliteCommand CreateCommand(SqliteConnection conn, SqliteTransaction? tx = null)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx ?? _ambientTx.Value?.Tx;
        return cmd;
    }

    internal T ExecuteWithConnection<T>(Func<SqliteConnection, T> action)
    {
        if (_ambientTx.Value is { } active)
        {
            return action(active.Conn);
        }

        if (_sharedMemoryConnection is not null)
        {
            return action(_sharedMemoryConnection);
        }

        using var conn = DatabaseMigrator.OpenConfiguredConnection(_dbPath);
        return action(conn);
    }

    private static void ApplyMigrationsOnConnection(SqliteConnection conn)
    {
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    version INTEGER PRIMARY KEY,
                    applied_at TEXT NOT NULL,
                    description TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }

        foreach (var migration in DatabaseMigrator.Migrations)
        {
            using var tx = conn.BeginTransaction();
            using (var exec = conn.CreateCommand())
            {
                exec.Transaction = tx;
                exec.CommandText = migration.Sql;
                exec.ExecuteNonQuery();
            }
            using (var rec = conn.CreateCommand())
            {
                rec.Transaction = tx;
                rec.CommandText = """
                    INSERT INTO schema_migrations (version, applied_at, description)
                    VALUES ($v, $at, $desc);
                    """;
                rec.Parameters.AddWithValue("$v", migration.Version);
                rec.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
                rec.Parameters.AddWithValue("$desc", migration.Description);
                rec.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    private bool ProjectExistsByIdOrName(
        SqliteConnection conn,
        string id,
        string name,
        string? excludeId,
        out string? error)
    {
        error = null;
        using var idCmd = CreateCommand(conn);
        idCmd.CommandText = excludeId is null
            ? "SELECT COUNT(1) FROM projects WHERE id = $id;"
            : "SELECT COUNT(1) FROM projects WHERE id = $id AND id <> $ex;";
        idCmd.Parameters.AddWithValue("$id", id);
        if (excludeId is not null) idCmd.Parameters.AddWithValue("$ex", excludeId);
        if (Convert.ToInt64(idCmd.ExecuteScalar()) > 0)
        {
            error = $"A project with id '{id}' already exists.";
            return true;
        }

        using var nameCmd = CreateCommand(conn);
        nameCmd.CommandText = excludeId is null
            ? "SELECT COUNT(1) FROM projects WHERE name = $name COLLATE NOCASE;"
            : "SELECT COUNT(1) FROM projects WHERE name = $name COLLATE NOCASE AND id <> $ex;";
        nameCmd.Parameters.AddWithValue("$name", name.Trim());
        if (excludeId is not null) nameCmd.Parameters.AddWithValue("$ex", excludeId);
        if (Convert.ToInt64(nameCmd.ExecuteScalar()) > 0)
        {
            error = $"A project named '{name.Trim()}' already exists.";
            return true;
        }

        return false;
    }

    private ProjectRecord? FindProjectByRepositoryId(SqliteConnection conn, string repositoryId)
    {
        using var cmd = CreateCommand(conn);
        cmd.CommandText = "SELECT project_id FROM repositories WHERE id = $rid;";
        cmd.Parameters.AddWithValue("$rid", repositoryId);
        var projectId = cmd.ExecuteScalar() as string;
        return string.IsNullOrWhiteSpace(projectId) ? null : ReadAllProjects(conn, projectId).FirstOrDefault();
    }

    private static void InsertProjectCore(SqliteConnection conn, SqliteTransaction tx, ProjectRecord project)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO projects (id, name, description, tags_json, notes, root_path, is_favourite, last_opened_at, revision, created_at, updated_at)
                VALUES ($id, $name, $desc, $tags, $notes, $root, $fav, $opened, $rev, $created, $updated);
                """;
            cmd.Parameters.AddWithValue("$id", project.Id);
            cmd.Parameters.AddWithValue("$name", project.Name);
            cmd.Parameters.AddWithValue("$desc", project.Description);
            cmd.Parameters.AddWithValue("$tags", JsonSerializer.Serialize(project.Tags, JsonOptions));
            cmd.Parameters.AddWithValue("$notes", project.Notes);
            cmd.Parameters.AddWithValue("$root", project.RootPath);
            cmd.Parameters.AddWithValue("$fav", project.IsFavourite ? 1 : 0);
            cmd.Parameters.AddWithValue("$opened", (object?)project.LastOpenedAtUtc?.ToString("O") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$rev", project.Revision);
            cmd.Parameters.AddWithValue("$created", now);
            cmd.Parameters.AddWithValue("$updated", now);
            cmd.ExecuteNonQuery();
        }

        InsertProjectChildren(conn, tx, project);
    }

    private static void UpdateProjectHeader(SqliteConnection conn, SqliteTransaction tx, ProjectRecord project)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE projects
            SET name = $name,
                description = $desc,
                tags_json = $tags,
                notes = $notes,
                root_path = $root,
                is_favourite = $fav,
                last_opened_at = COALESCE($opened, last_opened_at),
                revision = $rev,
                updated_at = $updated
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", project.Id);
        cmd.Parameters.AddWithValue("$name", project.Name);
        cmd.Parameters.AddWithValue("$desc", project.Description);
        cmd.Parameters.AddWithValue("$tags", JsonSerializer.Serialize(project.Tags, JsonOptions));
        cmd.Parameters.AddWithValue("$notes", project.Notes);
        cmd.Parameters.AddWithValue("$root", project.RootPath);
        cmd.Parameters.AddWithValue("$fav", project.IsFavourite ? 1 : 0);
        cmd.Parameters.AddWithValue("$opened", (object?)project.LastOpenedAtUtc?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rev", project.Revision);
        cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    private static void DeleteProjectChildren(SqliteConnection conn, SqliteTransaction tx, string projectId)
    {
        foreach (var table in new[] { "repositories", "project_folders", "environments" })
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM {table} WHERE project_id = $pid;";
            cmd.Parameters.AddWithValue("$pid", projectId);
            cmd.ExecuteNonQuery();
        }
    }

    private static void InsertProjectChildren(SqliteConnection conn, SqliteTransaction tx, ProjectRecord project)
    {
        for (var i = 0; i < project.Repositories.Count; i++)
        {
            var repo = project.Repositories[i];
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO repositories (id, project_id, name, role, github_url, default_branch, local_path, preferred_ide, sort_order)
                    VALUES ($id, $pid, $name, $role, $gh, $branch, $path, $ide, $ord);
                    """;
                cmd.Parameters.AddWithValue("$id", repo.Id);
                cmd.Parameters.AddWithValue("$pid", project.Id);
                cmd.Parameters.AddWithValue("$name", repo.Name);
                cmd.Parameters.AddWithValue("$role", repo.Type);
                cmd.Parameters.AddWithValue("$gh", repo.GitHubUrl);
                cmd.Parameters.AddWithValue("$branch", repo.DefaultBranch);
                cmd.Parameters.AddWithValue("$path", repo.LocalPath);
                cmd.Parameters.AddWithValue("$ide", repo.Ide);
                cmd.Parameters.AddWithValue("$ord", i);
                cmd.ExecuteNonQuery();
            }

            foreach (var c in repo.Commands)
            {
                using var cmdRec = conn.CreateCommand();
                cmdRec.Transaction = tx;
                cmdRec.CommandText = """
                    INSERT INTO saved_commands (id, repository_id, label, executable, arguments_json, working_directory)
                    VALUES ($id, $rid, $label, $exe, $args, $wd);
                    """;
                cmdRec.Parameters.AddWithValue("$id", c.Id);
                cmdRec.Parameters.AddWithValue("$rid", repo.Id);
                cmdRec.Parameters.AddWithValue("$label", c.Label);
                cmdRec.Parameters.AddWithValue("$exe", c.Executable);
                cmdRec.Parameters.AddWithValue("$args", JsonSerializer.Serialize(c.Arguments, JsonOptions));
                cmdRec.Parameters.AddWithValue("$wd", c.WorkingDirectory);
                cmdRec.ExecuteNonQuery();
            }
        }

        foreach (var folder in project.Folders)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO project_folders (id, project_id, name, local_path, kind, notes)
                VALUES ($id, $pid, $name, $path, $kind, $notes);
                """;
            cmd.Parameters.AddWithValue("$id", folder.Id);
            cmd.Parameters.AddWithValue("$pid", project.Id);
            cmd.Parameters.AddWithValue("$name", folder.Name);
            cmd.Parameters.AddWithValue("$path", folder.LocalPath);
            cmd.Parameters.AddWithValue("$kind", folder.Kind);
            cmd.Parameters.AddWithValue("$notes", folder.Notes);
            cmd.ExecuteNonQuery();
        }

        foreach (var env in project.Environments)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO environments (id, project_id, name, sort_order, is_production)
                    VALUES ($id, $pid, $name, $ord, $prod);
                    """;
                cmd.Parameters.AddWithValue("$id", env.Id);
                cmd.Parameters.AddWithValue("$pid", project.Id);
                cmd.Parameters.AddWithValue("$name", env.Name);
                cmd.Parameters.AddWithValue("$ord", env.Order);
                cmd.Parameters.AddWithValue("$prod", env.IsProduction ? 1 : 0);
                cmd.ExecuteNonQuery();
            }

            foreach (var res in env.Resources)
            {
                using var resCmd = conn.CreateCommand();
                resCmd.Transaction = tx;
                resCmd.CommandText = """
                    INSERT INTO resources (id, environment_id, kind, label, fields_json, notes)
                    VALUES ($id, $eid, $kind, $label, $fields, $notes);
                    """;
                resCmd.Parameters.AddWithValue("$id", res.Id);
                resCmd.Parameters.AddWithValue("$eid", env.Id);
                resCmd.Parameters.AddWithValue("$kind", res.Kind);
                resCmd.Parameters.AddWithValue("$label", res.Label);
                resCmd.Parameters.AddWithValue("$fields", JsonSerializer.Serialize(res.Fields, JsonOptions));
                resCmd.Parameters.AddWithValue("$notes", res.Notes);
                resCmd.ExecuteNonQuery();
            }
        }
    }

    private List<ProjectRecord> ReadAllProjects(SqliteConnection conn, string? filterProjectId = null)
    {
        var projects = new List<ProjectRecord>();
        var byId = new Dictionary<string, ProjectRecord>(StringComparer.OrdinalIgnoreCase);

        using (var cmd = CreateCommand(conn))
        {
            cmd.CommandText = filterProjectId is null
                ? "SELECT id, name, description, tags_json, notes, root_path, is_favourite, last_opened_at, revision FROM projects ORDER BY name COLLATE NOCASE ASC;"
                : "SELECT id, name, description, tags_json, notes, root_path, is_favourite, last_opened_at, revision FROM projects WHERE id = $pid;";
            if (filterProjectId is not null) cmd.Parameters.AddWithValue("$pid", filterProjectId);

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var p = new ProjectRecord
                {
                    Id = r.GetString(0),
                    Name = r.GetString(1),
                    Description = r.GetString(2),
                    Tags = JsonSerializer.Deserialize<List<string>>(r.GetString(3), JsonOptions) ?? [],
                    Notes = r.GetString(4),
                    RootPath = r.GetString(5),
                    IsFavourite = r.GetInt32(6) == 1,
                    LastOpenedAtUtc = r.IsDBNull(7) ? null : DateTimeOffset.Parse(r.GetString(7)),
                    Revision = r.GetInt32(8)
                };
                projects.Add(p);
                byId[p.Id] = p;
            }
        }

        if (projects.Count == 0)
        {
            return projects;
        }

        var reposById = new Dictionary<string, RepositoryRecord>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = CreateCommand(conn))
        {
            cmd.CommandText = filterProjectId is null
                ? "SELECT id, project_id, name, role, github_url, default_branch, local_path, preferred_ide FROM repositories ORDER BY sort_order ASC;"
                : "SELECT id, project_id, name, role, github_url, default_branch, local_path, preferred_ide FROM repositories WHERE project_id = $pid ORDER BY sort_order ASC;";
            if (filterProjectId is not null) cmd.Parameters.AddWithValue("$pid", filterProjectId);

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var projId = r.GetString(1);
                if (!byId.TryGetValue(projId, out var proj)) continue;
                var repo = new RepositoryRecord
                {
                    Id = r.GetString(0),
                    Name = r.GetString(2),
                    Type = r.GetString(3),
                    GitHubUrl = r.GetString(4),
                    DefaultBranch = r.GetString(5),
                    LocalPath = r.GetString(6),
                    Ide = r.GetString(7)
                };
                proj.Repositories.Add(repo);
                reposById[repo.Id] = repo;
            }
        }

        if (reposById.Count > 0)
        {
            using var cmd = CreateCommand(conn);
            cmd.CommandText = "SELECT id, repository_id, label, executable, arguments_json, working_directory FROM saved_commands;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var repoId = r.GetString(1);
                if (!reposById.TryGetValue(repoId, out var repo)) continue;
                repo.Commands.Add(new CommandRecord
                {
                    Id = r.GetString(0),
                    Label = r.GetString(2),
                    Executable = r.GetString(3),
                    Arguments = JsonSerializer.Deserialize<List<string>>(r.GetString(4), JsonOptions) ?? [],
                    WorkingDirectory = r.GetString(5)
                });
            }
        }

        using (var cmd = CreateCommand(conn))
        {
            cmd.CommandText = filterProjectId is null
                ? "SELECT id, project_id, name, local_path, kind, notes FROM project_folders ORDER BY name COLLATE NOCASE ASC;"
                : "SELECT id, project_id, name, local_path, kind, notes FROM project_folders WHERE project_id = $pid ORDER BY name COLLATE NOCASE ASC;";
            if (filterProjectId is not null) cmd.Parameters.AddWithValue("$pid", filterProjectId);

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!byId.TryGetValue(r.GetString(1), out var proj)) continue;
                proj.Folders.Add(new ProjectFolderRecord
                {
                    Id = r.GetString(0),
                    Name = r.GetString(2),
                    LocalPath = r.GetString(3),
                    Kind = r.GetString(4),
                    Notes = r.GetString(5)
                });
            }
        }

        var envsById = new Dictionary<string, EnvironmentRecord>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = CreateCommand(conn))
        {
            cmd.CommandText = filterProjectId is null
                ? "SELECT id, project_id, name, sort_order, is_production FROM environments ORDER BY sort_order ASC;"
                : "SELECT id, project_id, name, sort_order, is_production FROM environments WHERE project_id = $pid ORDER BY sort_order ASC;";
            if (filterProjectId is not null) cmd.Parameters.AddWithValue("$pid", filterProjectId);

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!byId.TryGetValue(r.GetString(1), out var proj)) continue;
                var env = new EnvironmentRecord
                {
                    Id = r.GetString(0),
                    Name = r.GetString(2),
                    Order = r.GetInt32(3),
                    IsProduction = r.GetInt32(4) == 1
                };
                proj.Environments.Add(env);
                envsById[env.Id] = env;
            }
        }

        if (envsById.Count > 0)
        {
            using var cmd = CreateCommand(conn);
            cmd.CommandText = "SELECT id, environment_id, kind, label, fields_json, notes FROM resources;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!envsById.TryGetValue(r.GetString(1), out var env)) continue;
                var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(4), JsonOptions)
                             ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                env.Resources.Add(new ResourceRecord
                {
                    Id = r.GetString(0),
                    Kind = r.GetString(2),
                    Label = r.GetString(3),
                    Fields = new Dictionary<string, string>(fields, StringComparer.OrdinalIgnoreCase),
                    Notes = r.GetString(5)
                });
            }
        }

        return projects;
    }

    public async Task<string?> CreateBackupAsync(string reason = "manual", int retentionCount = 10, CancellationToken cancellationToken = default)
    {
        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return CreateBackupCore(reason, retentionCount);
        }
        finally
        {
            if (gateAcquired) _gate.Release();
        }
    }

    public Task<IReadOnlyList<DatabaseBackupInfo>> ListBackupsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(_backupsDir) || !Directory.Exists(_backupsDir))
        {
            return Task.FromResult<IReadOnlyList<DatabaseBackupInfo>>([]);
        }

        var list = Directory.EnumerateFiles(_backupsDir, "DevMaster.*.db")
            .Select(path => new FileInfo(path))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new DatabaseBackupInfo(
                FileName: f.Name,
                FullPath: f.FullName,
                SizeBytes: f.Length,
                CreatedAt: f.LastWriteTimeUtc.ToString("O")))
            .ToList();

        return Task.FromResult<IReadOnlyList<DatabaseBackupInfo>>(list);
    }

    public Task<BackupVerificationResult> VerifyBackupAsync(string backupFilePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(VerifyBackupCore(backupFilePath));
    }

    public async Task RestoreFromBackupAsync(string backupFilePath, int retentionCount = 10, CancellationToken cancellationToken = default)
    {
        if (string.Equals(_dbPath, ":memory:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Cannot restore a file backup into an in-memory database.");
        }

        var verification = VerifyBackupCore(backupFilePath);
        if (!verification.IsValid)
        {
            throw new InvalidOperationException($"Backup verification failed: {verification.Error ?? verification.Summary}");
        }

        var gateAcquired = await AcquireGateAsync(cancellationToken).ConfigureAwait(false);
        string? preservedSource = null;
        try
        {
            var sourceFullPath = Path.GetFullPath(backupFilePath);
            var backupsFullPath = !string.IsNullOrWhiteSpace(_backupsDir)
                ? Path.GetFullPath(_backupsDir)
                : null;
            if (backupsFullPath is not null &&
                sourceFullPath.StartsWith(backupsFullPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                preservedSource = Path.Combine(Path.GetTempPath(), $"devmaster-restore-{Guid.NewGuid():N}.db");
                File.Copy(sourceFullPath, preservedSource, overwrite: true);
            }

            CreateBackupCore("pre-restore", retentionCount);

            SqliteConnection.ClearAllPools();
            DeleteSidecarIfExists(_dbPath + "-wal");
            DeleteSidecarIfExists(_dbPath + "-shm");

            var dir = Path.GetDirectoryName(_dbPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.Copy(preservedSource ?? backupFilePath, _dbPath, overwrite: true);
            DatabaseMigrator.ApplyPendingMigrations(_dbPath, _backupsDir);
        }
        finally
        {
            if (preservedSource is not null)
            {
                try { File.Delete(preservedSource); } catch { }
            }
            if (gateAcquired) _gate.Release();
        }
    }

    private string? CreateBackupCore(string reason, int retentionCount)
    {
        if (string.Equals(_dbPath, ":memory:", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(_backupsDir) ||
            !File.Exists(_dbPath) ||
            new FileInfo(_dbPath).Length == 0)
        {
            return null;
        }

        Directory.CreateDirectory(_backupsDir);
        var safeReason = new string((string.IsNullOrWhiteSpace(reason) ? "manual" : reason.Trim())
            .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '-')
            .ToArray()).Trim('-');
        if (string.IsNullOrWhiteSpace(safeReason)) safeReason = "manual";

        var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        var backupPath = Path.Combine(_backupsDir, $"DevMaster.backup-{safeReason}-{timestamp}.db");
        var suffix = 1;
        while (File.Exists(backupPath))
        {
            backupPath = Path.Combine(_backupsDir, $"DevMaster.backup-{safeReason}-{timestamp}-{suffix++}.db");
        }

        using (var source = DatabaseMigrator.OpenConfiguredConnection(_dbPath))
        using (var dest = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = backupPath,
            Pooling = false
        }.ToString()))
        {
            dest.Open();
            source.BackupDatabase(dest);
        }

        PruneManagedBackups(_backupsDir, retentionCount);
        return backupPath;
    }

    private static void PruneManagedBackups(string backupsDir, int retentionCount)
    {
        var keep = Math.Clamp(retentionCount, 1, 100);
        var managed = Directory.EnumerateFiles(backupsDir, "DevMaster.backup-*.db")
            .Select(path => new FileInfo(path))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Skip(keep)
            .ToList();

        foreach (var old in managed)
        {
            try
            {
                old.Delete();
            }
            catch
            {
                // Best-effort pruning
            }
        }
    }

    private static BackupVerificationResult VerifyBackupCore(string backupFilePath)
    {
        if (string.IsNullOrWhiteSpace(backupFilePath) || !File.Exists(backupFilePath))
        {
            return new BackupVerificationResult(false, 0, "Backup file does not exist.", "File not found.");
        }

        if (new FileInfo(backupFilePath).Length == 0)
        {
            return new BackupVerificationResult(false, 0, "Backup file is empty.", "Empty file.");
        }

        try
        {
            var cs = new SqliteConnectionStringBuilder
            {
                DataSource = backupFilePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();

            using var conn = new SqliteConnection(cs);
            conn.Open();

            using (var integrityCmd = conn.CreateCommand())
            {
                integrityCmd.CommandText = "PRAGMA integrity_check;";
                var integrity = integrityCmd.ExecuteScalar()?.ToString();
                if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    return new BackupVerificationResult(false, 0, "Integrity check failed.", $"PRAGMA integrity_check returned '{integrity}'.");
                }
            }

            using (var tablesCmd = conn.CreateCommand())
            {
                tablesCmd.CommandText = """
                    SELECT COUNT(*)
                    FROM sqlite_master
                    WHERE type = 'table' AND name IN ('schema_migrations', 'projects', 'application_settings');
                    """;
                var tableCount = Convert.ToInt32(tablesCmd.ExecuteScalar());
                if (tableCount < 3)
                {
                    return new BackupVerificationResult(false, 0, "Missing required DevMaster schema tables.", "Not a valid DevMaster database.");
                }
            }

            var version = DatabaseMigrator.GetCurrentSchemaVersion(conn);
            if (version < 1 || version > DatabaseMigrator.LatestSchemaVersion)
            {
                return new BackupVerificationResult(false, version, "Incompatible schema version.", $"Unsupported schema version {version}.");
            }

            return new BackupVerificationResult(true, version, $"Verified schema v{version} (integrity ok).");
        }
        catch (Exception ex)
        {
            return new BackupVerificationResult(false, 0, "Backup file is corrupt or unreadable.", ex.Message);
        }
    }

    private static void DeleteSidecarIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public void Dispose()
    {
        _sharedMemoryConnection?.Dispose();
        _gate.Dispose();
    }
}
