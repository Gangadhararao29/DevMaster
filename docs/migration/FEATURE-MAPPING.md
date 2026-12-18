# DevMaster — Feature Mapping & Migration Baseline (Phase 0)

> **Status**: Phase 0 Audit Complete (Pending Review before Phase 1)  
> **Source A**: `DevCompass` (`Gangadhararao29/DevCompass`, `main` @ `bdc6d23`)  
> **Source B**: `dev-doctor` (`Gangadhararao29/dev-doctor`, `master` @ `aa38f47`)  
> **Destination**: `Gangadhararao29/dev-doctor` → consolidated native .NET 10 WPF + XAML + C# solution (`DevMaster.sln`)

---

## 1. Repository & Baseline Verification Summary

| Repository | Stack | Verified Baseline | Notes |
|---|---|---|---|
| `D:\Code\DevCompass` | .NET 10 (`net10.0-windows`) ASP.NET Core minimal API + WinForms Tray + Vue 3 / Vite / TypeScript | `dotnet test DevCompass.sln` passed **63 / 63** tests (`Debug`, `net10.0-windows`) | SDK `11.0.101` + `.NET 10.0.16` runtime installed; web host & Vue UI to be removed after logic extraction |
| `D:\Code\dev-doctor` | TypeScript on Node.js 22 (`node:sqlite`, Express 4, React 19, Tailwind CSS 4, Vitest) | **14** Vitest test files inspected; `node_modules` not installed locally | Clean `master` working tree; all Core/Infrastructure/CLI logic to be rewritten in C# |

---

## 2. Reusable DevCompass C# Code Inventory

The following existing C# modules in `DevCompass.App` contain validated business rules and Windows integrations. They will be refactored into `DevMaster.Core`, `DevMaster.Application`, `DevMaster.Infrastructure`, and `DevMaster.Desktop` with all `Microsoft.AspNetCore.*` / `HttpResponse` / `StatusCodes` / `BrowserLauncher` dependencies removed:

| Existing DevCompass File | Target DevMaster Layer | Reuse Strategy & Required Changes |
|---|---|---|
| `Features/Storage/PathGuard.cs` | `DevMaster.Core` / `DevMaster.Infrastructure` | Reuse directly (`TryNormalizeRootPath`, `TryResolveInsideRoot`, `IsPathInside`, `IsSubPathOrEqual`, symlink/junction escape checks). |
| `Features/Storage/Models.cs` | `DevMaster.Core` | Map `ApplicationRecord` → `ProjectRecord`, `RepositoryRecord`, `ProjectFolderRecord`, `EnvironmentRecord`, `ResourceRecord`, `CommandRecord`, `UserState`; retain import DTOs for legacy `config.json`/`state.json`. |
| `Features/Storage/ConfigValidator.cs` | `DevMaster.Core` | Reuse validation, secret field/value detection (`IsSecretFieldName`, `HasSecretLikeValue`), URL scheme checks (`IsHttpOrHttpsUrl`), and export sanitization (`SanitizeConfigForExport`). |
| `Features/Storage/ConfigMigrator.cs` | `DevMaster.Application` | Reuse legacy `MasterFolderScan` root inference and empty placeholder repo cleanup for DevCompass imports. |
| `Features/Storage/PrototypeImporter.cs` | `DevMaster.Application` | Reuse `apps.json` (`DevApps.ps1`) prototype converter (`TryConvertPrototypeAppsJson`). |
| `Features/Storage/AtomicFileWriter.cs` | `DevMaster.Infrastructure` | Reuse directly for atomic file writes (exports, `settings.json`, backups). |
| `Features/Storage/StorageService.cs` | `DevMaster.Application` / `Infrastructure` | Adapt validation, backup/recovery, import preview, and merge/replace rules to SQLite persistence + JSON import/export. |
| `Features/Discovery/ProjectDiscoveryService.cs` | `DevMaster.Application` / `Infrastructure` | Reuse `.git` multi-repo/monorepo discovery, ordinary folder inference, `.sln`/`.slnx`/`.csproj`/`package.json`/`.sqlproj` classification, and `SafeScriptNameRegex` / `DetectPackageManager`. |
| `Features/Discovery/RepositoryReadmeService.cs` | `DevMaster.Application` / `Infrastructure` | Reuse README discovery, 2 MB / 5 MB limits, raster asset allowlist, and containment checks; replace `StatusCodes` / `ReadmeAccessException` HTTP status with domain enum `ReadmeErrorKind`. |
| `Features/Launch/ToolDetector.cs` | `DevMaster.Infrastructure` | Merge IDE/launch tool detection (`vswhere.exe` for Visual Studio, `Code.exe`, `Ssms.exe`, `wt.exe`/PowerShell, `mstsc.exe`, `InetMgr.exe`) and `global.json` rollForward checker with Dev Doctor's `ToolScanner`. |
| `Features/Launch/LaunchService.cs` | `DevMaster.Application` / `Infrastructure` | Reuse URL, GitHub (`repo`/`pulls`/`branch`/`actions`), Explorer folder, Visual Studio, VS Code, Terminal, SSMS, RDP, and IIS Manager (including honest manual-completion guidance & production confirmation flag); replace `IProcessStarter` / HTTP status codes with domain results. |
| `Features/Runs/WindowsJobObject.cs` | `DevMaster.Infrastructure` | Reuse Win32 `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` P/Invoke wrapper directly. |
| `Features/Runs/RunCommandBuilder.cs` | `DevMaster.Application` | Reuse command resolution, `ForbiddenShellChars` check, `.cmd` safety, `global.json` precheck, and SHA-256 `ComputeApprovalHash`. |
| `Features/Runs/RunManager.cs` | `DevMaster.Infrastructure` | Reuse bounded 5,000-line buffer, `Channel<StreamEvent>`, `WindowsJobObject` lifecycle, handle disposal, and pruning; remove `StreamOutputAsync(HttpResponse)` and expose `ChannelReader` / `IProgress<T>`. |
| `Host/SingleInstanceManager.cs` | `DevMaster.Desktop` | Reuse Mutex + ACL-restricted `NamedPipeServerStream`; rename defaults to `Local\DevMaster` and `DevMaster.SingleInstance` to bring existing WPF window to foreground. |
| `Host/TrayApplicationContext.cs` | `DevMaster.Desktop` | Port tray icon + "Open DevMaster" / "Quit" active-run confirmation behavior to native WPF desktop lifecycle. |
| `Features/Storage/FolderPickerService.cs` | `DevMaster.Desktop` | Replace WinForms `FolderBrowserDialog` with native WPF `Microsoft.Win32.OpenFolderDialog` behind `IFolderPicker`. |

### DevCompass Code Explicitly NOT Reused (To Be Removed in Phase 7)
- `Program.cs` (WebApplication host), `Host/AppHostBuilder.cs`, `Host/BrowserLauncher.cs`, `Host/EmbeddedUiExtensions.cs`, `Host/RequestSecurityMiddleware.cs`, `Host/SessionTokenProvider.cs`.
- All `*Endpoints.cs` files (`AppsEndpoints`, `DiscoveryEndpoints`, `LaunchEndpoints`, `RunsEndpoints`, `StateAndTransferEndpoints`, `DiagnosticsEndpoints`).
- Entire `src/DevCompass.App/ui/` Vue 3 / TypeScript / Vite frontend.

---

## 3. Dev Doctor TypeScript Functionality Requiring C# Rewrite

All modules under `src/DevDoctor.Core`, `src/DevDoctor.Infrastructure`, and `src/DevDoctor.Cli` must be reimplemented in C# without Node.js:

| TypeScript Module (`dev-doctor`) | Target DevMaster Project & Namespace | Key Behaviours & Rules to Preserve |
|---|---|---|
| `Core/catalogue/tools.ts`, `Core/models/ToolDefinition.ts` | `DevMaster.Core.Tools` | Built-in 8 tools (`dotnet`, `nodejs`, `npm`, `git`, `vscode`, `python`, `docker`, `angular-cli`) + `parseToolCatalogue` validation; extended with DevCompass launch tools (`visualstudio`, `ssms`, `terminal`, `remotedesktop`, `iismanager`). |
| `Core/models/DetectionResult.ts` | `DevMaster.Core.Tools` | `DetectionStatus` (`Installed`, `Missing`, `Unknown`, `Unhealthy`, `Conflict`), `DetectedVersion` (`Sdk`, `Runtime`, `Cli`, `Source`, `VersionManager`, `InstallSource`, `Architecture`), `RuntimeHealthState`, `PathResolutionSummary`. |
| `Core/detection/PathResolver.ts` | `DevMaster.Core.Tools` / `DevMaster.Application.SystemDoctor` | `discoverExecutables` (ordered `.exe`/`.cmd`/`.bat`), 0-byte `WindowsApps` alias stub filtering, `inferVersionManager` (`nvm`, `nvm-windows`, `fnm`, `volta`, `n`, `pyenv`, `mise`, `asdf`), `inferInstallSource`, `inferArchitecture`, `findBrokenPathEntries`, `analyzeEnvironmentPathDiagnostics` (`off-path`, `multiple-versions`, `registry-drift`, `store-alias-stub`, `missing-tool`, `broken-path-entry`, `path-conflict`, `unhealthy-tool`). |
| `Core/detection/DotNetToolDetector.ts`, `NodeToolDetector.ts`, `GenericToolDetector.ts`, `ToolScanner.ts` | `DevMaster.Application.SystemDoctor` / `Infrastructure` | `--list-sdks`, `--list-runtimes`, `--version`; version-manager directory scanning; store alias error pattern detection; 30s TTL scan cache invalidated on installations/overrides. |
| `Core/health/EnvironmentHealthService.ts` | `DevMaster.Application.SystemDoctor` | 5 operational checks: PATH Configuration, Executable Resolution, Runtime Availability, Docker Daemon Service (`docker info --format {{.ServerVersion}}`), Installation Path Integrity. |
| `Core/analysis/SemverMatcher.ts` | `DevMaster.Core.Versioning` | `parseSemver`, `compareSemver`, `satisfiesDotNetGlobalJson` (`disable`, `patch`, `latestPatch`, `feature`, `latestFeature`, `minor`, `latestMinor`, `major`, `latestMajor`), `satisfiesRange` (`||`, spaces/commas, `~=`, X-ranges, `^`, `~`, `>=`/`<=`/`>`/`<`, `.nvmrc` aliases `lts/*`, `lts/hydrogen`, `lts/iron`, `lts/jod`, `node`). |
| `Core/analysis/ProjectAnalyzer.ts` | `DevMaster.Application.ProjectDoctor` | Bounded read-only traversal (depth 3, max 512 KB, max 200 files, symlink skip, skip dirs) across `.NET` (`global.json`, `*.csproj`, `*.sln`, `Directory.Build.props`), JS/TS (`package.json`, lockfiles, `.nvmrc`, `.node-version`, `angular.json`, React/Vue/Angular/Workspaces), Python (`pyproject.toml`, `requirements.txt`, `.python-version`), Docker (`Dockerfile`, `compose.yaml`), Kubernetes/Helm (`Chart.yaml`, k8s YAML under k8s/manifests/deploy), Java (`pom.xml`, `build.gradle`, `gradle-wrapper.properties`). |
| `Core/dependencies/ManifestDependencyParser.ts` | `DevMaster.Application.Dependencies` | Scoped Node workspace + lockfile parser (`package-lock.json`, `pnpm-lock.yaml`, `yarn.lock`, `pnpm-workspace.yaml`), .NET MSBuild `<Import>` resolution, `Directory.Build.props`, `Directory.Packages.props` Central Package Management (`ManagePackageVersionsCentrally`), `packages.lock.json`, `DotnetAuditTarget` & `NodeAuditScope`. |
| `Core/dependencies/VersionCompatibility.ts` | `DevMaster.Core.Dependencies` | 4-part NuGet version parser & prerelease comparator, NuGet interval notation (`[1.0.0, 2.0.0)`), floating specs (`8.0.*`, `*-*`), NuGet TFM parser (`net8.0-windows10.0.19041.0`, `netstandard2.0`, `net48`, `.NETCoreApp,Version=v8.0`) & compatibility evaluator, Node `engines.node` compatibility. |
| `Core/dependencies/InventoryBuilder.ts` | `DevMaster.Application.Dependencies` | Pairs manifest deps with scoped lockfile entries, assigns `direct`/`transitive`, `UpdateKind` (`up-to-date`, `patch`, `minor`, `major`, `prerelease`, `unknown`), `DependencyStatus`. |
| `Core/dependencies/VulnerabilityNormalizer.ts` | `DevMaster.Application.Dependencies` | Normalizes npm bulk advisory API, `npm`/`pnpm audit --json`, NuGet vulnerability index/pages, `dotnet list package --vulnerable --include-transitive --format json`; honest `VulnerabilityAuditStatus` (`clean`, `vulnerabilities-found`, `scan-unavailable`, `incomplete-analysis`). |
| `Core/dependencies/RecommendationEngine.ts` | `DevMaster.Application.Dependencies` | Generates lockfile/security/deprecated/outdated recommendations, `buildDependencyExecutionPlan` (15-min TTL, path traversal guard, CPM safe-skip), `verifyDependencyExecutionOutcome`. |
| `Core/planning/PlanGenerator.ts` | `DevMaster.Application.Remediation` | Generates tool remediation plans from project/profile/tool checks (`install`, `update`, `investigate` for `Unknown`, `repair` for `Unhealthy`), 15-min TTL, exact `--version` regex guard, retry action factory. |
| `Core/profiles/DevelopmentProfiles.ts` | `DevMaster.Application.Profiles` | 5 built-in profiles (`.NET Developer`, `Angular Developer`, `Full Stack Developer`, `DevOps Developer`, `Python Developer`), custom profile validation (`parseDevelopmentProfile`), `evaluateProfile`. |
| `Infrastructure/feeds/VersionFeedService.ts` | `DevMaster.Infrastructure.Feeds` | Fetches `.NET releases-index.json` & `nodejs.org/dist/index.json` via `HttpClient` with 24h SQLite cache & stale-cache fallback. |
| `Infrastructure/dependencies/PackageMetadataService.ts` | `DevMaster.Infrastructure.Packages` | Fetches npm registry & NuGet v3 flatcontainer + registration metadata via `HttpClient` with concurrency=6, 12h SQLite cache, stale fallback. |
| `Infrastructure/dependencies/SecurityAuditService.ts` | `DevMaster.Infrastructure.Packages` | Queries npm bulk advisory POST API (fallback `npm`/`pnpm audit --json` per scope) & NuGet vulnerability index/pages with 6h cache (fallback `dotnet list package --vulnerable`). |
| `Infrastructure/dependencies/ProjectDependencyAnalyzer.ts` | `DevMaster.Application.Dependencies` | Orchestrates manifest parse → capped metadata batch (80 packages) → normalized inventory → security audit → recommendations. |
| `Infrastructure/winget/WinGetService.ts` | `DevMaster.Infrastructure.Windows.WinGet` | `checkPackageAvailability` (`winget show` / `npm view`), `executeAndVerify` (`Microsoft.WinGet.Client` `-Mode Silent` + cancellation + 10m timeout + 500-line bounded log + Registry PATH refresh + post-install verification). |
| `Infrastructure/registry/WindowsRegistryReader.ts` | `DevMaster.Infrastructure.Windows.Registry` | Reads `HKCU\Environment\Path` and `HKLM\...\Environment\Path` natively using `Microsoft.Win32.Registry` (with `IRegistryReader` abstraction for unit tests). |
| `Infrastructure/storage/SqliteStore.ts` | `DevMaster.Infrastructure.Persistence` | Replace `node:sqlite` with `Microsoft.Data.Sqlite` + schema migrations covering all DevMaster entities. |
| `Infrastructure/export/ManifestExporter.ts` | `DevMaster.Infrastructure.Export` | Exports JSON full report, Markdown report, WinGet DSC 0.2 YAML, and Team Environment Manifest JSON. |
| `DevDoctor.Cli/*` | `DevMaster.Cli` | C# CLI (`scan`, `check`, `deps`, `profile list`, `profile check`, `report export`) sharing `DevMaster.Core`, `DevMaster.Application`, and `DevMaster.Infrastructure`. |

---

## 4. Complete Feature Mapping Matrix

### 4A. DevCompass Features → DevMaster

| # | Existing Feature | Existing Screen / API | Existing Service / Model | DevMaster Screen | DevMaster Service / ViewModel | New / Migrated Tests |
|---|---|---|---|---|---|---|
| DC-01 | First-launch root folder scan | `WorkspacePage.vue` / `POST /api/discovery/project` | `ProjectDiscoveryService.DiscoverProjectAsync` | Workspaces (Project Wizard Step 2) | `ProjectDiscoveryService` + `ProjectWizardViewModel` | `ProjectDiscoveryTests` |
| DC-02 | Manual project creation | `EditorPage.vue` / `POST /api/applications` | `StorageService.CreateApplicationAsync` | Workspaces (Project Wizard) & Project Editor | `ProjectService` + `ProjectEditorViewModel` | `ProjectValidationTests` |
| DC-03 | Load sample application | `WorkspacePage.vue` | Frontend sample builder → `POST /api/applications` | Workspaces ("Load Sample Project") | `SampleProjectService` + `WorkspacesViewModel` | `SampleProjectTests` |
| DC-04 | Multi-repo & single-repo projects | `WorkspacePage.vue`, `EditorPage.vue` | `ApplicationRecord.Repositories` | Project Workspace & Project Editor | `ProjectWorkspaceViewModel` | `ProjectDiscoveryTests` |
| DC-05 | Optional repository fields | `EditorPage.vue` | `ConfigValidator.NormalizeAndValidateApplication` | Project Editor / Wizard Step 3 | `ProjectValidator` | `ConfigValidatorTests` |
| DC-06 | Project folders (non-git) | `WorkspacePage.vue`, `EditorPage.vue` | `ProjectFolderRecord` | Project Workspace & Project Editor | `ProjectService`, `LaunchService` | `ProjectDiscoveryTests` |
| DC-07 | DEV / QA / PROD & custom environments | `EnvironmentPanel.vue`, `EditorPage.vue` | `EnvironmentRecord` | Project Workspace (Env panel) & Project Editor | `ProjectWorkspaceViewModel` | `EnvironmentTests` |
| DC-08 | Resource types (URL, SQL, Server/IIS, Folder, Cloud, Other) | `EnvironmentPanel.vue`, `EditorPage.vue` | `ResourceRecord`, `ConfigValidator` | Project Workspace & Project Editor | `ProjectValidator`, `LaunchService` | `ResourceValidationTests` |
| DC-09 | Repository README preview / source / outline / raw + relative images | `ReadmePanel.vue` / `GET /api/repositories/{id}/readme*` | `RepositoryReadmeService` | Project Workspace (README panel) | `RepositoryReadmeService` + safe native Markdown renderer | `RepositoryReadmeTests` |
| DC-10 | GitHub links (Repo, PRs, Branch, Actions) | `WorkspacePage.vue` / `POST /api/actions/github` | `LaunchService.LaunchGitHub` | Project Workspace | `LaunchService` | `LaunchServiceTests` |
| DC-11 | Preferred IDE + IDE Picker & Fallback | `IdePickerDialog.vue` | `ToolDetector`, `LaunchService` | Project Workspace + `IdePickerDialog` | `IdeLaunchService` + `IdePickerViewModel` | `LaunchServiceTests` |
| DC-12 | Visual Studio, VS Code, SSMS, Terminal, RDP, IIS Manager launch | `WorkspacePage.vue`, `EnvironmentPanel.vue` / `POST /api/actions/*` | `LaunchService` | Project Workspace + Native Dialogs | `LaunchService` (`IProcessStarter`) | `LaunchServiceTests` |
| DC-13 | Production confirmation warning & audit | `ConfirmDialog.vue`, `LaunchService` | `LaunchActionRequest.ConfirmProduction` | `ConfirmDialog` | `LaunchService` + History recording | `ProductionSafetyTests` |
| DC-14 | Tool path overrides & Repo path overrides | `SettingsPage.vue` / `PUT /api/state` | `UserState.ToolPaths`, `LocalRepositoryPathOverrides` | Settings & Project Editor | `SettingsService`, `PathGuard` | `PathOverrideTests` |
| DC-15 | Repository runnable target scan (.NET / npm / pnpm / yarn) | `WorkspacePage.vue` / `POST /api/repositories/{id}/scan` | `ProjectDiscoveryService.ScanDirectoryAsync` | Project Workspace | `ProjectDiscoveryService` | `ProjectDiscoveryTests` |
| DC-16 | Saved commands + explicit command approval hash | `CommandApprovalDialog.vue` / `POST /api/runs` | `RunCommandBuilder` | Project Workspace / Active Runs + `ApprovalDialog` | `RunCommandBuilder` | `RunManagerAndApprovalTests` |
| DC-17 | Live process output + Job Object process-tree stop | `RunsPage.vue` / `GET /api/runs/{id}/output` | `RunManager`, `WindowsJobObject` | Active Runs (`TerminalOutput`) | `RunManager`, `WindowsJobObject` | `RunManagerAndApprovalTests` |
| DC-18 | Config import/export (`config.json` & legacy `apps.json`) + preview | `SettingsPage.vue` / `GET /api/export`, `POST /api/import` | `StorageService`, `PrototypeImporter` | Settings (Import/Export) | `ConfigTransferService` | `PrototypeImporterTests` |
| DC-19 | Config backups & corrupt config recovery | `SettingsPage.vue` / `GET /api/backups`, `POST /api/config/recover` | `StorageService` | Settings (Storage/Backups) | `BackupRecoveryService` | `StorageServiceTests` |
| DC-20 | Diagnostics snapshot & log tail | `SettingsPage.vue` / `GET /api/diagnostics` | `DiagnosticsEndpoints` | Settings (Diagnostics) | `DiagnosticsService` | `DiagnosticsTests` |
| DC-21 | Single instance & System tray | `Program.cs`, `SingleInstanceManager`, `TrayApplicationContext` | `Host/*` | Desktop App Lifecycle & Tray | `SingleInstanceManager`, `TrayService` | `SingleInstanceManagerTests` |
| DC-22 | Global Search (`Ctrl+K`) | `SearchModal.vue` | `compassStore` | Global Search & Command Palette (`Ctrl+K`) | `CommandPaletteViewModel` | `CommandPaletteTests` |

### 4B. Dev Doctor Features → DevMaster

| # | Existing Feature | Existing Screen / API / CLI | Existing Service / Model | DevMaster Screen | DevMaster Service / ViewModel | New / Migrated Tests |
|---|---|---|---|---|---|---|
| DD-01 | Extensible Tool Catalogue | `InventoryView.tsx` / `GET /api/catalogue` | `BUILTIN_TOOL_CATALOGUE`, `parseToolCatalogue` | System Doctor & Settings | `ToolCatalogueService` | `ToolCatalogueTests` |
| DD-02 | Multi-strategy Tool Detection & PATH Resolution | `InventoryView.tsx` / `GET /api/scan` | `ToolScanner`, `DotNetToolDetector`, `NodeToolDetector`, `GenericToolDetector`, `PathResolver` | System Doctor & Dashboard | `SystemDoctorService` | `ToolDetectionTests` |
| DD-03 | Multiple versions, PATH shadowing & Store stub filtering | `InventoryView.tsx` (row expansion) | `PathResolver`, `WindowsRegistryReader` | System Doctor (Tool detail panel) | `SystemDoctorService` | `PathResolutionTests` |
| DD-04 | Workstation Operational Health (5 checks incl. Docker daemon) | `InventoryView.tsx` / `GET /api/scan` | `EnvironmentHealthService` | Dashboard & System Doctor | `EnvironmentHealthService` | `EnvironmentHealthTests` |
| DD-05 | Upstream Release Feeds (.NET & Node.js) with 24h SQLite cache | `InventoryView.tsx` / `GET /api/feeds` | `VersionFeedService` | System Doctor | `VersionFeedService` | `VersionFeedTests` |
| DD-06 | Project Analyzer (.NET, JS/TS, Python, Docker, K8s/Helm, Java) | `ProjectCheckView.tsx` / `POST /api/check` | `ProjectAnalyzer`, `SemverMatcher` | Project Doctor (Overview tab) | `ProjectAnalyzer` | `ProjectAnalyzerTests` |
| DD-07 | Dependency Inventory (direct + transitive, npm/pnpm/yarn/NuGet/CPM) | `ProjectDependenciesPanel.tsx` / `POST /api/dependencies/analyze` | `ManifestDependencyParser`, `InventoryBuilder` | Project Doctor (Dependencies tab) | `ManifestDependencyParser`, `InventoryBuilder` | `DependencyParserTests` |
| DD-08 | Outdated & Deprecated Package Intelligence | `ProjectDependenciesPanel.tsx` | `PackageMetadataService`, `VersionCompatibility` | Project Doctor (Outdated tab) | `PackageMetadataService` | `VersionCompatibilityTests` |
| DD-09 | TFM & Node Engine Compatibility Evaluation | `ProjectDependenciesPanel.tsx` | `VersionCompatibility` | Project Doctor (Compatibility tab) | `VersionCompatibilityService` | `TfmCompatibilityTests` |
| DD-10 | Vulnerability Normalization & Honest Security Audit Status | `ProjectDependenciesPanel.tsx` | `VulnerabilityNormalizer`, `SecurityAuditService` | Project Doctor (Security tab) | `SecurityAuditService`, `VulnerabilityNormalizer` | `SecurityAuditTests` |
| DD-11 | Dependency Recommendations & Approved Update Execution | `ProjectDependenciesPanel.tsx` / `POST /api/dependencies/plans/.../execute` | `RecommendationEngine`, `appFactory.ts` | Project Doctor (Recommendations tab + `ApprovalDialog`) | `DependencyRemediationService` | `DependencyExecutionTests` |
| DD-12 | Remediation Plan Generation & Lifecycle (TTL, one-time, cancel, retry) | `SetupAssistantView.tsx` / `/api/plans/*` | `PlanGenerator` | Setup Assistant | `RemediationPlanService` | `RemediationPlanTests` |
| DD-13 | Package Availability & WinGet / npm-global Install + Verify | `SetupAssistantView.tsx` / `/api/packages/:id/availability` | `WinGetActionExecutor` | Setup Assistant | `WinGetActionExecutor` | `WinGetExecutorTests` |
| DD-14 | Built-in & Custom Development Profiles (check, create, copy, export/import) | `SetupAssistantView.tsx` / `/api/profiles*` | `DevelopmentProfiles`, `SqliteStore` | Profiles | `ProfileService` | `ProfileEvaluationTests` |
| DD-15 | SQLite Scan & Installation History + Machine Scan Diff Comparison | `HistoryExportView.tsx` / `/api/history`, `/api/installations` | `SqliteStore`, `HistoryExportView` | History & Reports | `HistoryService`, `ScanComparisonService` | `HistoryPersistenceTests` |
| DD-16 | Export Reports (JSON, Markdown, WinGet DSC YAML, Team Manifest) | `HistoryExportView.tsx` / `/api/export/*` | `ManifestExporter` | History & Reports | `ReportExportService` | `ReportExportTests` |
| DD-17 | CLI Subcommands (`scan`, `check`, `deps`, `profile`, `report export`) | `src/DevDoctor.Cli/*` | `cliRunner.ts` | `DevMaster.Cli` | `CliRunner` + Application services | `CliCommandTests` |

---

## 5. Unmapped / Changed / Ambiguous Features (For Review)

1. **CLI `serve` subcommand (`dev-doctor`)**:
   - `dev-doctor` includes `devdoctor serve [--port <port>]` to launch the Express + React local web server.
   - `DevCompass.md` Section 1 explicitly prohibits Express, Kestrel, local web servers, and browser UI.
   - **Proposed Resolution**: Remove `serve` from `DevMaster.Cli`. Optionally provide `--help` note or `ui` command to launch `DevMaster.exe` if desired.
2. **Built-in Profiles Count (4 vs 5)**:
   - `DevCompass.md` Section 9 lists 4 initial built-in profiles (`.NET Developer`, `Angular Developer`, `Full Stack Developer`, `DevOps Developer`).
   - `dev-doctor` currently ships **5** built-in profiles, including `Python Developer`.
   - **Proposed Resolution**: Preserve all 5 built-in profiles per the rule *"Do not silently drop an existing feature"*.
3. **Tool ID Normalization Across Both Apps**:
   - DevCompass uses `node`, `vsCode`, `visualStudio`, `ssms`, `terminal`, `remoteDesktop`, `iisManager`, `dotnet`.
   - Dev Doctor uses `nodejs`, `vscode`, `dotnet`, `npm`, `git`, `python`, `docker`, `angular-cli` (and `ProjectAnalyzer` also checks `pnpm`, `yarn`, `java`, `gradle`, `kubectl`, `helm`).
   - **Proposed Resolution**: Standardize canonical tool IDs (`dotnet`, `nodejs`, `npm`, `pnpm`, `yarn`, `git`, `vscode`, `visualstudio`, `ssms`, `terminal`, `remotedesktop`, `iismanager`, `python`, `docker`, `angular-cli`, `java`, `gradle`, `kubectl`, `helm`) and map legacy aliases (`node` → `nodejs`, `vsCode` → `vscode`, etc.) during DevCompass `state.json` import.
4. **WinGet Execution Without `Microsoft.WinGet.Client` PowerShell Module**:
   - `dev-doctor` currently throws if `Microsoft.WinGet.Client` is not installed rather than falling back to `winget.exe`.
   - **Proposed Resolution**: Keep `Microsoft.WinGet.Client` `-Mode Silent` as primary when available, or confirm whether a controlled `winget.exe install/upgrade --silent --accept-*` fallback should be added for clean Windows 10/11 workstations.
5. **Interactive Dependency Execution in Project Doctor**:
   - `dev-doctor` allows executing recommended `npm`/`pnpm`/`yarn`/`dotnet` package updates directly from Project Doctor with explicit approval and verification.
   - **Proposed Resolution**: Preserve this capability inside DevMaster's Project Doctor → Recommendations tab using the native `ApprovalDialog`, recording outcomes into `InstallationHistory`.
6. **Single-Executable Packaging**:
   - `DevCompass.md` targets `DevMaster.exe` + `DevMaster-win-x64.zip` (self-contained `win-x64` `net10.0-windows`). Confirm whether `DevMaster.Cli.exe` should be bundled alongside `DevMaster.exe` inside the zip archive.

---

## 6. Security & Validation Rules Baseline

All security invariants from both applications are preserved:
- **Root-folder containment**: Canonical path normalization, `..` rejection, drive/root-relative rejection, symlink/junction reparse-point escape rejection (`PathGuard`).
- **Read-only project analysis**: Bounded traversal (depth 3, 512 KB manifest / 8 MB lockfile, 200 files), symlink skip, zero automatic execution of `dotnet restore`, `npm install`, or project scripts.
- **No shell string concatenation**: Always use `ProcessStartInfo.ArgumentList`, strict package/version regex validation, `ForbiddenShellChars` check before `.cmd` wrapper execution.
- **Explicit approvals & fingerprints**: SHA-256 fingerprint over `(executable, arguments, workingDirectory)` for run commands; fresh approval required on DevCompass import; explicit `userApproved` confirmation for dependency updates and production SQL/IIS/RDP/folder launches; 15-min plan TTL and one-time execution guard for remediation actions.
- **Secret protection**: `ConfigValidator.IsSecretFieldName` & `HasSecretLikeValue` block secrets in project configs and strip credentials from exports/logs.
- **Process tree safety**: Windows Job Objects (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) terminate entire child trees on Stop or app shutdown.
