# DevMaster — UI Navigation & Screen Map (Phase 0)

> **Status**: Phase 0 Audit Complete (Pending Review before Phase 1)

---

## 1. Native WPF Shell Architecture

- **Framework**: WPF + XAML (`net10.0-windows`), `WPF-UI` Fluent controls, `CommunityToolkit.Mvvm` (`ObservableObject`, `[RelayCommand]`, `[ObservableProperty]`).
- **Window**: Initial ~1400 × 900, minimum 1050 × 700; remembers last selected screen, window bounds/state, and light/dark theme in `settings.json`.
- **Top Bar**: App title/logo, Global Search box, Command Palette trigger (`Ctrl + K`), Notification bell/drawer, Light/Dark theme toggle.
- **Left Navigation (Collapsible)**:
  1. **Overview** (Dashboard)
  2. **PROJECTS**
     - **Workspaces** (Project list + Project Workspace + Project Editor + Creation Wizard)
     - **Active Runs** (Native process console)
  3. **ENVIRONMENT**
     - **System Doctor**
     - **Project Doctor**
     - **Setup Assistant**
     - **Profiles**
  4. **ACTIVITY**
     - **History**
     - **Reports**
  5. **SETTINGS**
- **Bottom Status Bar**: Operational status (`Ready` / busy), current selected project, active running process count, app version.
- **System Tray**: Native tray icon with `Open DevMaster` and `Quit` (confirms if active child processes are running before terminating Job Objects).

---

## 2. Screen & Component Map

| # | DevMaster Screen | Replaces (Old Screens) | Core ViewModel & Sub-Views |
|---|---|---|---|
| 1 | **Overview (Dashboard)** | New unified landing screen | `OverviewViewModel` — Top metric strip (Workstation health, Installed tools, Missing tools, Attention required, Active projects, Running processes), Workstation Health summary, Recent Projects (quick open), Active Processes (quick stop), Recent Activity, Quick Actions. |
| 2 | **Workspaces (Project List + Wizard)** | DevCompass `WorkspacePage` empty/onboarding + project switcher | `WorkspacesViewModel`, `ProjectWizardDialog` (5 steps: Details → Root Folder & Discovery → Repositories → Environments → Review & Save), Load Sample Project, Search & Filter, Favourite toggle, Rediscover, Open Workspace, Edit, Delete. |
| 3 | **Project Workspace** | DevCompass `WorkspacePage.vue` + `ReadmePanel.vue` + `EnvironmentPanel.vue` | `ProjectWorkspaceViewModel` — Project header + Edit/Rediscover + "Analyze in Project Doctor" shortcut; Repository selector (hidden tabs if 1 repo); Repo details (GitHub links, IDE action + `IdePickerDialog`, Run targets + `ApprovalDialog`, Scan repo); Split panel: Left = README (`Preview`, `Source`, `Outline`, `Raw`, relative image hydration, safe links); Right = Environment tabs (`DEV`/`QA`/`PROD`/custom, production banner, URL/SQL/Server/Folder/Cloud/Other cards with copy/open/SSMS/IIS/RDP actions + `ConfirmDialog` for PROD). |
| 4 | **Project Editor** | DevCompass `EditorPage.vue` | `ProjectEditorViewModel` — Tabbed/sectioned editor: Details, Repositories (incl. commands & IDE), Folders, Environments, Resources (URL/SQL/Server/Folder/Cloud/Other), conflict detection, inline validation summary. |
| 5 | **Active Runs** | DevCompass `RunsPage.vue` | `ActiveRunsViewModel` — Split list (Running / Completed / Failed / Stopped) + Detail console (Command, Working Dir, Status, Started, Duration, Exit code, `TerminalOutput` with search, copy, clear visible output, auto-scroll toggle, Start/Retry/Stop, Open Working Directory). |
| 6 | **System Doctor** | Dev Doctor `InventoryView.tsx` | `SystemDoctorViewModel` — Metrics strip, Release feeds strip (.NET & Node.js), Environment health checks (incl. Docker daemon), PATH diagnostic findings, Filter/Search/Sort bar, Grouped Tool Inventory DataGrid + expandable/side Detail panel (installed versions, active path, PATH resolution/shadowing, source, arch, warnings, override shortcut, "Install/Update in Setup Assistant"). |
| 7 | **Project Doctor** | Dev Doctor `ProjectCheckView.tsx` + `ProjectDependenciesPanel.tsx` | `ProjectDoctorViewModel` — Folder picker + Workspace root quick-fill + Recent project paths + Offline/Refresh toggles; 6 Tabs: **Overview** (project types, frameworks, runtime requirements + "Open in Setup Assistant"), **Dependencies**, **Outdated**, **Security** (with honest scan completeness banner), **Compatibility**, **Recommendations** (with explicit `ApprovalDialog` + live execution log & re-verification). |
| 8 | **Setup Assistant** | Dev Doctor `SetupAssistantView.tsx` (Remediation half) | `SetupAssistantViewModel` — Left: Tool picker, version selector / recommended, availability check, install/update plan builder; Right: Current vs target version, exact command preview, risk/admin badge, lifecycle buckets (Pending Approval, Running, Verified, Failed, Cancelled, Investigation Required), `TerminalOutput` logs, Approve & Execute, Cancel, Retry, Verify. |
| 9 | **Profiles** | Dev Doctor `SetupAssistantView.tsx` (Profiles half) | `ProfilesViewModel` — Built-in (`.NET`, `Angular`, `Full Stack`, `DevOps`, `Python`) + Custom profiles; Readiness summary, required/optional tool checks, Check Profile, Create/Duplicate/Edit custom profile, Export/Import profile JSON, "Open Missing Tools in Setup Assistant". |
| 10 | **History & Reports** | Dev Doctor `HistoryExportView.tsx` | `HistoryViewModel`, `ReportsViewModel` — Searchable/filterable History list (Machine scans, Project checks, Profile checks, Installations, Dependency audits) with expandable details; Machine Scan Diff comparison (Added/Removed/Version changed); Export panel (JSON, Markdown, WinGet DSC YAML, Team Manifest) with preview & atomic save. |
| 11 | **Settings** | DevCompass `SettingsPage.vue` | `SettingsViewModel` — 6 sections: General (Theme, Startup, Tray, Default project/IDE), Developer Tools (detected tools + path overrides), Storage (DB/Config/Backup/Logs paths + Backup/Restore), Import/Export (DevCompass config, legacy `apps.json`, Dev Doctor DB, profiles, export sanitized config with preview), Diagnostics (versions, OS, DB status, log tail, copy diagnostics), Advanced (offline mode, cache TTLs, history retention, scan exclusions, output retention). |

---

## 3. Shared Controls (`DevMaster.Desktop/Controls/`)

All screens must compose these shared controls (styled via `Themes/*.xaml` resource dictionaries):
- `PageHeader`, `MetricCard`, `StatusBadge`, `SectionCard`, `EmptyState`, `ErrorBanner`, `LoadingIndicator`
- `SearchBox`, `FilterBar`, `DataGrid` (themed style), `SplitPanel`, `TagControl`, `ToolIcon`
- `ConfirmDialog`, `ApprovalDialog`, `IdePickerDialog`, `CommandPaletteDialog` (`Ctrl+K`)
- `PathPicker`, `FolderPicker`, `VersionComparison`, `CommandPreview`, `TerminalOutput`, `ProgressPanel`
- `NotificationService` (non-blocking Fluent InfoBar/Toast queue)
