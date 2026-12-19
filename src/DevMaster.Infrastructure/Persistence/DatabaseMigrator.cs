using Microsoft.Data.Sqlite;

namespace DevMaster.Infrastructure.Persistence;

public sealed record SchemaMigration(int Version, string Description, string Sql);

/// <summary>
/// Applies versioned SQLite schema migrations with pre-migration backups.
/// </summary>
public static class DatabaseMigrator
{
    public static readonly IReadOnlyList<SchemaMigration> Migrations =
    [
        new(
            Version: 1,
            Description: "Initial DevMaster unified schema",
            Sql: """
                CREATE TABLE IF NOT EXISTS projects (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL COLLATE NOCASE UNIQUE,
                    description TEXT NOT NULL DEFAULT '',
                    tags_json TEXT NOT NULL DEFAULT '[]',
                    notes TEXT NOT NULL DEFAULT '',
                    root_path TEXT NOT NULL DEFAULT '',
                    is_favourite INTEGER NOT NULL DEFAULT 0,
                    last_opened_at TEXT,
                    revision INTEGER NOT NULL DEFAULT 1,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS repositories (
                    id TEXT PRIMARY KEY,
                    project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
                    name TEXT NOT NULL,
                    role TEXT NOT NULL DEFAULT '',
                    github_url TEXT NOT NULL DEFAULT '',
                    default_branch TEXT NOT NULL DEFAULT '',
                    local_path TEXT NOT NULL DEFAULT '',
                    preferred_ide TEXT NOT NULL DEFAULT '',
                    sort_order INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS project_folders (
                    id TEXT PRIMARY KEY,
                    project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
                    name TEXT NOT NULL,
                    local_path TEXT NOT NULL,
                    kind TEXT NOT NULL DEFAULT 'folder',
                    notes TEXT NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS environments (
                    id TEXT PRIMARY KEY,
                    project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
                    name TEXT NOT NULL,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    is_production INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS resources (
                    id TEXT PRIMARY KEY,
                    environment_id TEXT NOT NULL REFERENCES environments(id) ON DELETE CASCADE,
                    kind TEXT NOT NULL,
                    label TEXT NOT NULL,
                    fields_json TEXT NOT NULL DEFAULT '{}',
                    notes TEXT NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS saved_commands (
                    id TEXT PRIMARY KEY,
                    repository_id TEXT NOT NULL REFERENCES repositories(id) ON DELETE CASCADE,
                    label TEXT NOT NULL,
                    executable TEXT NOT NULL,
                    arguments_json TEXT NOT NULL DEFAULT '[]',
                    working_directory TEXT NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS tool_definitions (
                    id TEXT PRIMARY KEY,
                    display_name TEXT NOT NULL,
                    category TEXT NOT NULL DEFAULT 'Other',
                    is_built_in INTEGER NOT NULL DEFAULT 0,
                    payload_json TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS tool_detections (
                    tool_id TEXT PRIMARY KEY,
                    status TEXT NOT NULL,
                    active_version TEXT,
                    active_path TEXT,
                    payload_json TEXT NOT NULL,
                    scanned_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS development_profiles (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    description TEXT NOT NULL DEFAULT '',
                    is_built_in INTEGER NOT NULL DEFAULT 0,
                    payload_json TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS profile_rules (
                    id TEXT PRIMARY KEY,
                    profile_id TEXT NOT NULL REFERENCES development_profiles(id) ON DELETE CASCADE,
                    tool_id TEXT NOT NULL,
                    required INTEGER NOT NULL DEFAULT 1,
                    compatible_range TEXT NOT NULL,
                    recommended_version TEXT NOT NULL,
                    validation_rule TEXT
                );

                CREATE TABLE IF NOT EXISTS scan_history (
                    id TEXT PRIMARY KEY,
                    scanned_at TEXT NOT NULL,
                    kind TEXT NOT NULL,
                    project_id TEXT,
                    project_path TEXT,
                    project_name TEXT,
                    ready INTEGER,
                    summary TEXT NOT NULL,
                    payload_json TEXT NOT NULL,
                    duration_ms INTEGER
                );

                CREATE TABLE IF NOT EXISTS project_analysis_history (
                    id TEXT PRIMARY KEY,
                    analyzed_at TEXT NOT NULL,
                    project_id TEXT,
                    project_path TEXT NOT NULL,
                    project_name TEXT NOT NULL,
                    ready INTEGER NOT NULL,
                    report_json TEXT NOT NULL,
                    dependency_report_json TEXT
                );

                CREATE TABLE IF NOT EXISTS remediation_plans (
                    plan_id TEXT PRIMARY KEY,
                    plan_kind TEXT NOT NULL,
                    project_path TEXT NOT NULL DEFAULT '',
                    created_at TEXT NOT NULL,
                    expires_at TEXT NOT NULL,
                    payload_json TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS remediation_actions (
                    action_id TEXT PRIMARY KEY,
                    plan_id TEXT NOT NULL REFERENCES remediation_plans(plan_id) ON DELETE CASCADE,
                    tool_or_pkg_id TEXT NOT NULL,
                    action_kind TEXT NOT NULL,
                    status TEXT NOT NULL,
                    target_version TEXT NOT NULL,
                    logs_json TEXT NOT NULL DEFAULT '[]'
                );

                CREATE TABLE IF NOT EXISTS installation_history (
                    id TEXT PRIMARY KEY,
                    executed_at TEXT NOT NULL,
                    plan_id TEXT NOT NULL,
                    action_id TEXT NOT NULL,
                    tool_id TEXT NOT NULL,
                    package_id TEXT NOT NULL,
                    target_version TEXT NOT NULL,
                    status TEXT NOT NULL,
                    summary TEXT NOT NULL,
                    logs_json TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS application_settings (
                    key TEXT PRIMARY KEY,
                    value_json TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS tool_path_overrides (
                    tool_id TEXT PRIMARY KEY,
                    executable_path TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS repository_path_overrides (
                    repository_id TEXT PRIMARY KEY,
                    local_path TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS command_approvals (
                    approval_key TEXT PRIMARY KEY,
                    fingerprint_sha256 TEXT NOT NULL,
                    executable TEXT NOT NULL,
                    arguments_json TEXT NOT NULL DEFAULT '[]',
                    working_directory TEXT NOT NULL,
                    approved_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS feed_cache (
                    tool_id TEXT PRIMARY KEY,
                    payload_json TEXT NOT NULL,
                    fetched_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS package_metadata_cache (
                    cache_key TEXT PRIMARY KEY,
                    ecosystem TEXT NOT NULL,
                    package_name TEXT NOT NULL,
                    payload_json TEXT NOT NULL,
                    fetched_at TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS ix_scan_history_scanned_at ON scan_history(scanned_at DESC);
                CREATE INDEX IF NOT EXISTS ix_installation_history_executed_at ON installation_history(executed_at DESC);
                CREATE INDEX IF NOT EXISTS ix_repositories_project_id ON repositories(project_id);
                CREATE INDEX IF NOT EXISTS ix_environments_project_id ON environments(project_id);
                CREATE INDEX IF NOT EXISTS ix_resources_environment_id ON resources(environment_id);
                """)
    ];

    public static int LatestSchemaVersion => Migrations.Max(m => m.Version);

    public static void ApplyPendingMigrations(string dbPath, string? backupsDirectory = null)
    {
        var isFileDb = !string.Equals(dbPath, ":memory:", StringComparison.OrdinalIgnoreCase);
        if (isFileDb)
        {
            var dir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        using var conn = OpenConfiguredConnection(dbPath);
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

        var applied = new HashSet<int>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT version FROM schema_migrations;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                applied.Add(reader.GetInt32(0));
            }
        }

        var pending = Migrations.Where(m => !applied.Contains(m.Version)).OrderBy(m => m.Version).ToList();
        if (pending.Count == 0)
        {
            return;
        }

        if (isFileDb && File.Exists(dbPath) && new FileInfo(dbPath).Length > 0 && !string.IsNullOrWhiteSpace(backupsDirectory))
        {
            Directory.CreateDirectory(backupsDirectory);
            var backupPath = Path.Combine(
                backupsDirectory,
                $"DevMaster.pre-migration-v{pending[0].Version}.{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}.db");
            File.Copy(dbPath, backupPath, overwrite: false);
        }

        foreach (var migration in pending)
        {
            using var tx = conn.BeginTransaction();
            using (var execCmd = conn.CreateCommand())
            {
                execCmd.Transaction = tx;
                execCmd.CommandText = migration.Sql;
                execCmd.ExecuteNonQuery();
            }

            using (var recordCmd = conn.CreateCommand())
            {
                recordCmd.Transaction = tx;
                recordCmd.CommandText = """
                    INSERT INTO schema_migrations (version, applied_at, description)
                    VALUES ($version, $appliedAt, $description);
                    """;
                recordCmd.Parameters.AddWithValue("$version", migration.Version);
                recordCmd.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));
                recordCmd.Parameters.AddWithValue("$description", migration.Description);
                recordCmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public static int GetCurrentSchemaVersion(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
        var val = cmd.ExecuteScalar();
        return val is long l ? (int)l : 0;
    }

    public static SqliteConnection OpenConfiguredConnection(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            ForeignKeys = true,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();

        var conn = new SqliteConnection(cs);
        conn.Open();

        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();

        if (!string.Equals(dbPath, ":memory:", StringComparison.OrdinalIgnoreCase))
        {
            using var wal = conn.CreateCommand();
            wal.CommandText = "PRAGMA journal_mode = WAL;";
            wal.ExecuteNonQuery();
        }

        return conn;
    }
}
