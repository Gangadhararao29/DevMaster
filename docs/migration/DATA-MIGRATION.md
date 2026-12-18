# DevMaster — Data Model & Migration Specification (Phase 0)

> **Status**: Phase 0 Audit Complete (Pending Review before Phase 1)

---

## 1. Existing Persisted Data Formats

### 1.1 Source A — DevCompass (`%LOCALAPPDATA%\DevCompass\`)
1. **`config.json`** (`AppConfig`):
   - `schemaVersion` (`int`, currently `1`)
   - `revision` (`int`, optimistic concurrency counter)
   - `applications[]` (`ApplicationRecord`):
     - `id` (GUID string), `name`, `description`, `tags[]`, `notes`, `rootPath`
     - `repositories[]` (`RepositoryRecord`): `id`, `name`, `type`, `gitHubUrl`, `defaultBranch`, `localPath`, `ide`, `commands[]` (`CommandRecord`: `id`, `label`, `executable`, `arguments[]`, `workingDirectory`)
     - `folders[]` (`ProjectFolderRecord`): `id`, `name`, `localPath`, `kind`, `notes`
     - `environments[]` (`EnvironmentRecord`): `id`, `name`, `order`, `isProduction`, `resources[]` (`ResourceRecord`: `id`, `kind`, `label`, `fields{}` dictionary, `notes`)
2. **`state.json`** (`UserState`):
   - `favourites[]`, `recentApplicationIds[]` (max 10), `lastSelectedApplicationId`, `lastSelectedEnvironmentByApp{}`
   - `theme` (`light` | `dark`)
   - `toolPaths{}` (tool ID → executable override path)
   - `localRepositoryPathOverrides{}` (repo ID → local path override)
   - `commandApprovals{}` (approvalKey → SHA-256 hash)
3. **`backups\config-*.json`**: Up to 10 timestamped backups; plus `config.corrupt.*.json` / `state.corrupt.*.json` quarantine files.
4. **Legacy prototype `apps.json`** (`DevApps.ps1`):
   - `{ "apps": [ { "name", "repos": { "frontend", "backend", "sql", ... }, "environments": { "dev"|"qa"|"prod": { "url", "iisServer", "sqlServer", "database", ... } } } ] }`

### 1.2 Source B — Dev Doctor (SQLite via `node:sqlite`)
Current tables in Dev Doctor's SQLite database:
1. `feed_cache` (`tool_id PK`, `payload_json`, `fetched_at`)
2. `scan_history` (`id PK`, `scanned_at`, `kind`, `project_path`, `project_name`, `ready`, `summary`, `payload_json`)
3. `installation_history` (`id PK`, `executed_at`, `plan_id`, `action_id`, `tool_id`, `package_id`, `target_version`, `status`, `summary`, `logs_json`)
4. `custom_profiles` (`id PK`, `name`, `description`, `payload_json`, `updated_at`)
5. `package_metadata_cache` (`cache_key PK`, `ecosystem`, `package_name`, `payload_json`, `fetched_at`)

---

## 2. Target DevMaster Persistence Layout

```text
%LOCALAPPDATA%\DevMaster\
├── DevMaster.db        # Operational SQLite database (WAL mode, foreign_keys=ON)
├── settings.json       # Lightweight UI/shell preferences (window bounds, last screen, theme, DB path override)
├── backups\            # Pre-migration & config/DB backups
├── logs\               # Daily rolling logs (devmaster-YYYYMMDD.log)
├── cache\              # Optional local cache directory
└── exports\            # Default local export directory
```

### 2.1 Target SQLite Schema (`DevMaster.db`)
Managed via versioned migrations (`schema_migrations` table):

| Table | Purpose | Key Columns & Relationships |
|---|---|---|
| `schema_migrations` | Schema version tracking | `version INTEGER PK`, `applied_at TEXT`, `description TEXT` |
| `projects` | DevCompass applications | `id TEXT PK`, `name TEXT UNIQUE`, `description`, `tags_json`, `notes`, `root_path`, `is_favourite`, `last_opened_at`, `revision INTEGER`, `created_at`, `updated_at` |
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

## 3. Migration Rules

### 3.1 DevCompass Import (`%LOCALAPPDATA%\DevCompass\`)
1. Detect `%LOCALAPPDATA%\DevCompass\config.json` and `state.json` (and support manual file selection in Settings).
2. Backup target `DevMaster.db` before importing; never modify or delete original DevCompass files.
3. Run `ConfigMigrator.MigrateInPlace` + `ConfigValidator.NormalizeAndValidateConfig` on the parsed `AppConfig`.
4. Preview added, updated, unchanged, and invalid/rejected records before committing.
5. Map:
   - `ApplicationRecord` → `projects`
   - `RepositoryRecord` → `repositories` + `saved_commands`
   - `ProjectFolderRecord` → `project_folders`
   - `EnvironmentRecord` → `environments` + `resources`
   - `UserState.Favourites` / `RecentApplicationIds` / `LastSelectedApplicationId` / `LastSelectedEnvironmentByApp` → `projects` / `application_settings`
   - `UserState.ToolPaths` → `tool_path_overrides` (normalizing legacy keys `node` → `nodejs`, `vsCode` → `vscode`, etc.)
   - `UserState.LocalRepositoryPathOverrides` → `repository_path_overrides` (re-validating `PathGuard` root containment)
   - **Security Rule**: Do **NOT** import `UserState.CommandApprovals`; require fresh approval under DevMaster.
6. Commit inside a single SQLite transaction, verify inserted counts and foreign-key integrity, and present a structured migration report.

### 3.2 Dev Doctor Database Import
1. Detect existing Dev Doctor SQLite DB (e.g., user-selected or `%LOCALAPPDATA%\DevDoctor\devdoctor.db` / legacy `.sqlite` path).
2. Open read-only, inspect `sqlite_master` tables (`scan_history`, `installation_history`, `custom_profiles`, `feed_cache`, `package_metadata_cache`).
3. Validate JSON payloads per row; quarantine/report corrupt rows without aborting valid records.
4. Import transactionally (idempotent `INSERT OR IGNORE` / merge by ID), keeping original DB untouched.
5. Backfill `profile_rules` from `custom_profiles.payload_json` and `project_analysis_history` from `project-check` entries where applicable.
