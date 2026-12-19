# DevMaster — Data and Backup Policy

> **Status**: DevMaster data migration is intentionally out of scope. This document describes the native data model and current backup/restore behavior.

---

## 1. Migration Scope

DevMaster is still in development, so data from DevCompass and Dev Doctor is not migrated. The application does not discover or import legacy `state.json`, legacy SQLite databases, or prototype `apps.json`; the unused legacy importer and config fix-up code have been removed.

Settings retains import/export for the current DevMaster project-config JSON format. It is not a legacy data migration: it transfers project records only, validates the schema, and clears stored command approvals when applied.

---

## 2. Target DevMaster Persistence Layout

```text
%LOCALAPPDATA%\DevMaster\
├── DevMaster.db        # Operational SQLite database (WAL mode, foreign_keys=ON)
├── settings.json       # Lightweight UI/shell preferences (window bounds, last screen, theme, DB path override)
├── backups\            # Managed SQLite database backups
├── logs\               # Daily rolling logs (devmaster-YYYYMMDD.log)
├── cache\              # Optional local cache directory
└── exports\            # Default local export directory
```

### 2.1 Target SQLite Schema (`DevMaster.db`)
Managed via versioned migrations (`schema_migrations` table):

| Table | Purpose | Key Columns & Relationships |
|---|---|---|
| `schema_migrations` | Schema version tracking | `version INTEGER PK`, `applied_at TEXT`, `description TEXT` |
| `projects` | Managed projects | `id TEXT PK`, `name TEXT UNIQUE`, `description`, `tags_json`, `notes`, `root_path`, `is_favourite`, `last_opened_at`, `revision INTEGER`, `created_at`, `updated_at` |
| `repositories` | Project repositories | `id TEXT PK`, `project_id TEXT FK -> projects(id) ON DELETE CASCADE`, `name`, `role`, `github_url`, `default_branch`, `local_path`, `preferred_ide`, `sort_order` |
| `project_folders` | Non-git project folders | `id TEXT PK`, `project_id TEXT FK -> projects(id) ON DELETE CASCADE`, `name`, `local_path`, `kind`, `notes` |
| `environments` | Project environments | `id TEXT PK`, `project_id TEXT FK -> projects(id) ON DELETE CASCADE`, `name`, `sort_order`, `is_production INTEGER` |
| `resources` | Environment resources | `id TEXT PK`, `environment_id TEXT FK -> environments(id) ON DELETE CASCADE`, `kind`, `label`, `fields_json`, `notes` |
| `saved_commands` | Saved repo run commands | `id TEXT PK`, `repository_id TEXT FK -> repositories(id) ON DELETE CASCADE`, `label`, `executable`, `arguments_json`, `working_directory` |
| `tool_definitions` | Custom/extensible tool defs | `id TEXT PK`, `display_name`, `category`, `is_built_in`, `payload_json` |
| `tool_detections` | Latest tool detection cache | `tool_id TEXT PK`, `status`, `active_version`, `active_path`, `payload_json`, `scanned_at` |
| `development_profiles` | Custom profiles / overrides | `id TEXT PK`, `name`, `description`, `is_built_in`, `payload_json`, `updated_at` |
| `profile_rules` | Normalized profile rules | `id TEXT PK`, `profile_id TEXT FK -> development_profiles(id) ON DELETE CASCADE`, `tool_id`, `required`, `compatible_range`, `recommended_version`, `validation_rule` |
| `scan_history` | Machine/project/profile/dep history | `id TEXT PK`, `scanned_at`, `kind`, `project_id TEXT NULL`, `project_path`, `project_name`, `ready INTEGER NULL`, `summary`, `payload_json` |
| `project_analysis_history` | Structured Project Doctor snapshots | `id TEXT PK`, `analyzed_at`, `project_id TEXT NULL`, `project_path`, `project_name`, `ready INTEGER`, `report_json`, `dependency_report_json` |
| `remediation_plans` | Tracked setup/dep plans | `plan_id TEXT PK`, `plan_kind`, `project_path`, `created_at`, `expires_at`, `payload_json` |
| `remediation_actions` | Plan action state | `action_id TEXT PK`, `plan_id TEXT FK -> remediation_plans(plan_id) ON DELETE CASCADE`, `tool_or_pkg_id`, `action_kind`, `status`, `target_version`, `logs_json` |
| `installation_history` | Execution audit log | `id TEXT PK`, `executed_at`, `plan_id`, `action_id`, `tool_id`, `package_id`, `target_version`, `status`, `summary`, `logs_json` |
| `application_settings` | Key/value operational settings | `key TEXT PK`, `value_json`, `updated_at` |
| `tool_path_overrides` | Manual tool executable paths | `tool_id TEXT PK`, `executable_path`, `updated_at` |
| `repository_path_overrides` | Local repo path overrides | `repository_id TEXT PK`, `local_path`, `updated_at` |
| `command_approvals` | Approved command fingerprints | `approval_key TEXT PK`, `fingerprint_sha256`, `executable`, `arguments_json`, `working_directory`, `approved_at` |
| `feed_cache` | Upstream release & vuln cache | `tool_id TEXT PK`, `payload_json`, `fetched_at` |
| `package_metadata_cache` | npm/NuGet metadata cache | `cache_key TEXT PK`, `ecosystem`, `package_name`, `payload_json`, `fetched_at` |

---

## 3. Config Transfer, Backup, and Restore

### 3.1 Current-format project config transfer

- Import accepts only a JSON object with an `applications` array and the supported schema version. Legacy formats are rejected rather than converted.
- Imports can merge or replace. Replace-import takes an automatic pre-import database backup. Project changes and command-approval invalidation run in one SQLite transaction; a failure rolls the transaction back.
- Export sanitizes project data before writing the current DevMaster config format.

### 3.2 SQLite backups

- Settings supports manual backup, restore from a listed backup or selected `.db` file, and a configurable retention count (1–100).
- Backups are full SQLite database copies named `DevMaster.backup-<reason>-<timestamp>.db`. Managed backups are pruned to the configured count.
- Before a restore changes the active database, DevMaster opens the candidate read-only, runs `PRAGMA integrity_check`, verifies required DevMaster tables, and checks that its schema version is supported.
- An automatic pre-restore backup is made before replacement. Reset and replace-import also take pre-action backups.
- This differs from DevCompass's historical JSON config backups/quarantine: DevMaster backs up its whole SQLite database and verifies it before restore. These backups do not import DevCompass or Dev Doctor data.
