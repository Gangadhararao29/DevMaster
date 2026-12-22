# DevMaster – Enterprise Standardisation and Improvement Plan

## Project objective

Improve the existing DevMaster application into a polished, reliable, enterprise-quality Windows developer productivity and diagnostics application.

The application should provide developers with one place to:

1. Manage development workspaces and projects.
2. Inspect their workstation and installed development tools.
3. Identify environment problems and receive actionable solutions.
4. Analyse project requirements, dependencies and vulnerabilities.
5. Install or update development tools safely.
6. Monitor development processes.
7. Manage development profiles, history and reports.

The goal is not to introduce unnecessary features. The goal is to improve the existing functionality, remove inconsistencies, improve the user experience and make the application maintainable.

## Mandatory technical constraints

- Keep the existing C# / .NET 10 / WPF architecture.
- Continue using WPF-UI and CommunityToolkit.Mvvm.
- Preserve the existing Core, Application, Infrastructure, Desktop and CLI projects.
- Retain SQLite as local persistence.
- Maintain offline functionality wherever currently supported.
- Do not introduce Node.js, Electron, WebView, localhost APIs or another frontend framework.
- Do not replace the existing architecture with a completely new architecture.
- Maintain Windows 10 build 19044 and Windows 11 compatibility.
- Preserve existing working functionality.
- Continue using dependency injection.
- Follow MVVM principles.
- Keep UI code separate from business logic.
- Maintain existing command approval and path validation mechanisms.
- Do not execute installation, update or destructive operations without explicit user approval.
- Do not introduce a new styling framework or unnecessary third-party packages.

---

# PHASE 1 – Architecture and application-wide standardisation

Priority: Critical

Before modifying individual screens, establish consistent application-wide conventions.

### 1.1 Review the existing architecture

Review:

- `src/DevMaster.Core`
- `src/DevMaster.Application`
- `src/DevMaster.Infrastructure`
- `src/DevMaster.Desktop`
- `src/DevMaster.Cli`

Identify responsibilities that currently belong in the wrong layer.

Expected responsibilities:

**Core**
- Domain models.
- Interfaces.
- Enums.
- Validation.
- Shared application contracts.

**Application**
- Business workflows.
- Analysis orchestration.
- Recommendations.
- Planning.
- Report generation.

**Infrastructure**
- SQLite.
- Windows registry.
- Tool detection.
- Process execution.
- Package feeds.
- External API integration.
- Logging.

**Desktop**
- Views.
- ViewModels.
- UI-specific services.
- Navigation.
- Notifications.
- Dialogs.

### 1.2 Standardise ViewModels

Review all ViewModels.

Ensure:
- ViewModels do not contain unnecessary business logic.
- Commands follow consistent naming.
- Async commands support cancellation where appropriate.
- Long-running operations expose progress.
- Exceptions are handled consistently.
- Loading and error states are properly maintained.
- Observable collections are updated consistently.
- Previous scan results cannot accidentally be presented as new results.
- Event subscriptions have appropriate lifecycle management.

Avoid introducing duplicate service implementations.

### 1.3 Introduce consistent operation states

Use a consistent state model across the application:

- Idle
- Loading
- Running
- Completed
- CompletedWithWarnings
- Failed
- Cancelled
- Offline
- Cached

Do not use different status terminology for the same underlying condition in different screens.

Keep business result status separate from UI loading status.

### 1.4 Centralise application conventions

Create or improve shared resources for:

- Status presentation.
- Empty states.
- Loading indicators.
- Error messages.
- Confirmation dialogs.
- Page headers.
- Section headers.
- Search and filter controls.
- DataGrid styling.
- Tool information cards.
- Command previews.

Avoid repeating XAML styling across different screens.

---

# PHASE 2 – System Doctor improvements

Priority: Critical

Files:

- `src/DevMaster.Desktop/Views/SystemDoctorView.xaml`
- `src/DevMaster.Desktop/ViewModels/SystemDoctorViewModel.cs`
- `src/DevMaster.Infrastructure/Detection/ToolScanner.cs`
- `src/DevMaster.Infrastructure/Feeds/VersionFeedService.cs`
- `src/DevMaster.Core/Validation/ToolCatalogue.cs`
- `src/DevMaster.Core/Models/ToolModels.cs`

System Doctor should become one of the most useful parts of DevMaster.

The current tool detection foundation is good. Expand it into a proper workstation intelligence centre.

## 2.1 Improve the overall layout

Organise the screen into four logical areas.

**A. Workstation summary**

Show:

- Overall health.
- Total detected tools.
- Healthy installations.
- Missing tools.
- Outdated tools.
- PATH conflicts.
- Unhealthy installations.
- Last scan time.

Avoid displaying misleading duplicate counts.

In particular, a conflicting installation should not simultaneously inflate the healthy-installed metric.

**B. Environment diagnostics**

Show:
- PATH issues.
- Multiple executable locations.
- Windows Store execution aliases.
- Missing environment variables.
- Invalid executable locations.
- Architecture mismatches.
- Broken installations.
- Version conflicts.

**C. Installed tool inventory**

Display all detected tools in a consistent table or compact card layout.

Recommended columns:

| Column | Information |
|---|---|
| Tool | Display name and icon |
| Category | SDK, Runtime, IDE, CLI, etc. |
| Installed Version | Active version |
| Latest Version | Latest supported version |
| Channel | LTS, Stable, Preview |
| Status | Healthy, Outdated, Missing, Conflict |
| Location | Active executable path |
| Actions | Details, Setup, Commands |

Provide:
- Search.
- Category filtering.
- Status filtering.
- Sorting.
- Refresh.
- Tool details.

**D. Tool details**

Selecting a tool should show detailed information.

Include:
- All detected installed versions.
- Active version.
- Executable locations.
- Version manager.
- Installation source.
- Architecture.
- PATH resolution.
- Latest available version.
- Support lifecycle.
- Recommended actions.
- Relevant diagnostic commands.

Use a reusable details panel or dialog instead of repeating information in every tool card.

## 2.2 Expand version intelligence

Currently, the version feed implementation focuses on .NET and Node.js.

Create a reusable version intelligence architecture.

Suggested interface:

`IVersionCatalogProvider`

Responsibilities:
- Retrieve available versions.
- Identify stable versions.
- Identify LTS versions.
- Identify preview versions.
- Identify deprecated or unsupported versions.
- Return source information.
- Return cache information.
- Support offline fallback.

Suggested model:

`VersionCatalogSnapshot`

Properties:
- ToolId
- AvailableVersions
- LatestStableVersion
- LatestLtsVersion
- LatestPrereleaseVersion
- InstalledVersions
- RecommendedVersion
- Source
- RetrievedAt
- IsStale
- Error

Implement version providers incrementally.

Initial priority:

1. .NET SDK and runtimes.
2. Node.js.
3. npm.
4. Angular CLI.
5. Python.
6. Java.
7. Git.
8. Docker.
9. Kubernetes CLI.
10. Helm.
11. Terraform.
12. Other catalogue tools.

Use official release metadata wherever available.

For WinGet-managed tools, use supported WinGet version enumeration and package metadata.

For npm-managed tools, use npm registry metadata.

Do not invent version information when an external source is unavailable.

Always show whether information comes from:
- Live source.
- Fresh cache.
- Stale cache.
- Unavailable source.

## 2.3 Add useful diagnostic commands

Introduce a safe command catalogue for tools.

Examples:

**.NET**
- `dotnet --info`
- `dotnet --list-sdks`
- `dotnet --list-runtimes`
- `where.exe dotnet`

**Node.js**
- `node --version`
- `npm --version`
- `npm config get prefix`
- `where.exe node`

**Python**
- `python --version`
- `py --version`
- `py -0p`
- `where.exe python`

**Git**
- `git --version`
- `git config --list --show-origin`
- `where.exe git`

**Docker**
- `docker --version`
- `docker version`
- `docker info`

**Kubernetes**
- `kubectl version --client`
- `kubectl config current-context`

**Helm**
- `helm version`
- `helm env`

**WinGet**
- `winget --info`
- `winget list`

Commands must be grouped into:

- Basic Information.
- Version Information.
- Environment Diagnostics.
- PATH Diagnostics.
- Configuration.
- Connectivity.
- Package Manager Information.

Implement a reusable command model instead of hardcoding command buttons in every XAML screen.

Each command should have:
- Display name.
- Description.
- Executable.
- Argument list.
- Working directory.
- Timeout.
- Risk classification.
- Expected output.
- Cancellation support.

Important security rules:

- Use structured arguments rather than concatenating arbitrary shell commands.
- Use existing process execution infrastructure.
- Apply execution timeouts.
- Bound output size.
- Clearly identify commands that may expose configuration or sensitive information.
- Never automatically execute mutating commands.
- Require explicit approval for installations, updates and configuration changes.

Display command output in a consistent terminal-style panel.

Provide Copy Output and Copy Command actions.

## 2.4 Improve problem detection

Every identified problem should provide:

1. Problem title.
2. Severity.
3. Affected tool.
4. Evidence.
5. Explanation.
6. Recommended solution.
7. Diagnostic command.
8. Available automated fix, if supported.

Example:

Problem: Multiple Node.js installations detected.

Severity: Warning.

Evidence:
- Node.js resolved from one directory.
- Another installation exists in a different directory.

Recommended solution:
Review the active PATH order and remove obsolete installations if appropriate.

Action:
Open detailed PATH diagnostics.

Do not show generic warnings without explaining what developers should do.

## 2.5 Improve health metrics

Define consistent classifications:

- Healthy.
- Outdated.
- Missing.
- Conflicting.
- Unhealthy.
- Unknown.

A tool may be installed but outdated. These should not be treated as mutually exclusive concepts in the underlying model.

Ensure the summary metrics use clearly defined counting rules.

## 2.6 Improve scan experience

Add:
- Scan progress.
- Current scanning stage.
- Cancellation.
- Last successful scan.
- Fresh/cached indicator.
- Offline indicator.
- Retry failed feed retrieval.
- Partial scan warnings.

Do not allow concurrent scans to overwrite one another's state.

---

# PHASE 3 – Workspaces and project management

Priority: High

Files:

- `src/DevMaster.Desktop/Views/WorkspacesView.xaml`
- `src/DevMaster.Desktop/ViewModels/WorkspacesViewModel.cs`
- `src/DevMaster.Desktop/Views/ProjectWorkspaceView.xaml`
- `src/DevMaster.Desktop/ViewModels/ProjectWorkspaceViewModel.cs`
- `src/DevMaster.Application/Discovery/ProjectDiscoveryService.cs`

## 3.1 Improve Workspaces screen

The existing functionality should be preserved:

- Add project.
- Search.
- Favourite.
- Sorting.
- Project discovery.
- Project management.
- Workspace root import.

Improve the presentation.

Each project should display:

- Project name.
- Description.
- Project root.
- Repository count.
- Detected technology stack.
- Last opened.
- Favourite state.
- Project health, when a recent result exists.

Introduce a consistent project card design.

Support:
- Compact grid view.
- Detailed list view.

Keep the selected view preference if useful.

Provide quick actions:

- Open Workspace.
- Project Doctor.
- Open Folder.
- Edit.
- More Actions.

Avoid placing too many buttons on every project card.

## 3.2 Improve search and filtering

Support:
- Project name.
- Repository name.
- Description.
- Technology.
- Tags.
- Folder path.

Improve filter presentation.

Ensure sorting works consistently for:
- Recently opened.
- Name.
- Repository count.
- Favourite.

Show the active filter state and provide a clear-filters action.

## 3.3 Improve project creation

Review the project creation wizard.

Make sure:
- Folder selection is validated.
- Duplicate project roots are detected.
- Existing repositories are discovered correctly.
- Invalid project information is reported clearly.
- Projects are not partially created when validation fails.

Show a preview before importing a workspace root containing multiple projects.

Do not automatically traverse linked directories or junctions without appropriate safeguards.

The sample-project feature should be positioned as an onboarding/demo option, not a regular production workflow.

## 3.4 Improve Project Workspace

The Project Workspace currently contains many useful features.

Keep:
- Repository list.
- README viewer.
- Environment management.
- Runnable targets.
- Development commands.
- Process monitoring.
- Project scanning.

Improve the layout and information hierarchy.

Recommended structure:

Left:
- Project overview.
- Repositories.
- Runnable projects.
- Environments.

Centre:
- Selected repository information.
- README preview.
- Project information.

Right or secondary panel:
- Environment details.
- Resources.
- Commands.
- Running processes.

Ensure that panels can resize appropriately.

Use consistent labels and icons.

Make production environments visually distinguishable.

All launch commands should have clear descriptions and approval rules where applicable.

---

# PHASE 4 – Home dashboard redesign

Priority: High

Files:

- `src/DevMaster.Desktop/Views/OverviewView.xaml`
- `src/DevMaster.Desktop/ViewModels/OverviewViewModel.cs`

The home page should become the application's command centre.

Avoid turning it into a page containing every feature.

## 4.1 Recommended layout

**Header**

Title: Developer Overview.

Description: Your workstation, development projects and active activities.

Primary actions:
- Add Project.
- Scan Workstation.

**Section 1 – Workstation summary**

Show four important metrics:

- Workstation Health.
- Installed Tools.
- Issues Requiring Attention.
- Active Projects.

Use meaningful descriptions.

**Section 2 – Recent Projects**

Show the last opened projects.

Each entry:
- Project name.
- Technology.
- Repository count.
- Last opened.
- Open.
- Analyze.

**Section 3 – Quick Actions**

Show only frequently used actions:

- Workspaces.
- System Doctor.
- Project Doctor.
- Setup Assistant.
- Active Runs.

Do not repeat every navigation item here.

**Section 4 – Active Processes**

Display:
- Process name.
- Project.
- Command.
- Running duration.
- Status.
- Stop action.

**Section 5 – Recent Activity**

Display:
- Latest workstation scans.
- Project analysis.
- Dependency audits.
- Installation history.

## 4.2 Fix dashboard data consistency

Important:

`OverviewViewModel.LoadDashboardAsync()` should restore the latest workstation health state from persisted scan history, not just restore tool detections.

Also ensure Quick Scan uses the same persistence workflow as System Doctor.

Avoid implementing two different workstation scan workflows.

Create or reuse a common application service that:
- Executes a scan.
- Produces the health result.
- Persists the result.
- Returns the same structured snapshot.

Display the last successful scan timestamp.

Distinguish cached results from fresh results.

## 4.3 Improve dashboard responsiveness

- Use responsive grids.
- Avoid excessive card heights.
- Reduce unnecessary whitespace.
- Use consistent spacing.
- Provide meaningful empty states.
- Avoid displaying zero values as meaningful information when data has never been collected.

---

# PHASE 5 – Project Doctor improvements

Priority: Critical

Files:

- `src/DevMaster.Desktop/Views/ProjectDoctorView.xaml`
- `src/DevMaster.Desktop/ViewModels/ProjectDoctorViewModel.cs`
- `src/DevMaster.Application/Analysis/ProjectAnalyzer.cs`
- `src/DevMaster.Application/Dependencies/ManifestDependencyParser.cs`
- `src/DevMaster.Infrastructure/Dependencies/ProjectDependencyAnalyzer.cs`
- `src/DevMaster.Infrastructure/Dependencies/PackageMetadataService.cs`
- `src/DevMaster.Infrastructure/Dependencies/SecurityAuditService.cs`

Project Doctor is a core differentiator of DevMaster.

The goal is to make it a reliable project intelligence and dependency analysis tool.

## 5.1 Improve the overall experience

The screen should have:

- Project selector.
- Folder selector.
- Analyze action.
- Cancellation.
- Scan progress.
- Last analyzed timestamp.
- Overall project status.

Display analysis results in clear sections.

Recommended sections:

1. Overview.
2. Requirements.
3. Dependencies.
4. Outdated Packages.
5. Security.
6. Recommendations.

Keep the existing six-tab functionality where possible, but improve the navigation and naming.

## 5.2 Improve project requirement detection

Review the current parsers and improve accuracy.

**.NET**
- `global.json`.
- `.csproj`.
- `.fsproj`.
- TargetFramework.
- TargetFrameworks.
- SDK versions.
- Runtime requirements.
- Central Package Management.
- Directory.Build.props.

**Node.js**
- `package.json`.
- `engines.node`.
- `.nvmrc`.
- `.node-version`.
- Angular workspace.
- npm.
- pnpm.
- Yarn.

**Python**
- `pyproject.toml`.
- `requires-python`.
- `requirements.txt`.
- Python version constraints.

Do not assign a hardcoded Python version requirement to every Python project without checking its actual configuration.

**Java**
- Maven.
- Gradle.
- Java toolchain.
- Required JDK version.

**Containers and infrastructure**
- Dockerfile.
- Docker Compose.
- Kubernetes.
- Helm.
- Terraform.
- Version requirements where explicitly defined.

Ensure the required tool exists in the tool catalogue before marking a requirement as satisfied.

If a technology is detected but its requirement cannot be determined, report that accurately.

Do not mark unsupported analysis as successful.

## 5.3 Improve dependency analysis

Preserve the current npm and NuGet analysis.

Improve:
- Direct dependencies.
- Transitive dependencies.
- Lockfile consistency.
- Version comparison.
- Latest stable versions.
- Compatible versions.
- Deprecated packages.
- Major/minor/patch updates.

Improve the dependency table with:
- Package.
- Ecosystem.
- Current version.
- Latest version.
- Compatible target.
- Update type.
- Security status.
- Manifest location.

Add filtering and sorting.

Make metadata availability and scan completeness visible.

The current analyzer limits metadata retrieval to 80 unique packages. Preserve safe limits but make truncation visible in the UI.

## 5.4 Improve security auditing

Maintain accurate audit states:

- Clean.
- Vulnerabilities Found.
- Incomplete Analysis.
- Scan Unavailable.
- Skipped Offline.

Never show a green security status when an audit was unavailable.

Display:
- Severity.
- Package.
- Affected version.
- Advisory title.
- Source.
- Recommended remediation.

Keep the existing npm and .NET vulnerability auditing.

Do not claim full security coverage for ecosystems that are only detected but not audited.

Add additional ecosystem support incrementally after implementing reliable parsers and audit sources.

## 5.5 Improve recommendations and fixes

Recommendations should be understandable.

Each recommendation should explain:

- What is wrong.
- Why it matters.
- Current version.
- Suggested version.
- Compatibility.
- Breaking-change risk.
- Exact proposed command.
- Expected result.

Before execution:
- Show the command.
- Show working directory.
- Show expected changes.
- Request approval.
- Validate the remediation plan is still current.

After execution:
- Show success or failure.
- Display output.
- Re-analyse the project.
- Confirm whether the issue was resolved.

Keep automatic remediation restricted to explicitly supported actions.

## 5.6 Fix analysis lifecycle issues

When starting a new analysis:

- Clearly identify the new analysis as running.
- Prevent outdated reports from being mistaken for new results.
- Preserve previous completed reports only when their timestamps and status are explicitly shown.
- Reset or replace collections consistently.
- Handle cancellation without leaving the screen in a loading state.
- Prevent overlapping analysis operations from updating the wrong result.
- Capture the selected project path at the start of the operation.

Keep requirement readiness and dependency security status separate.

---

# PHASE 6 – Setup Assistant improvements

Priority: High

Files:

- `src/DevMaster.Desktop/Views/SetupAssistantView.xaml`
- `src/DevMaster.Desktop/ViewModels/SetupAssistantViewModel.cs`
- `src/DevMaster.Application/Planning/PlanGenerator.cs`
- `src/DevMaster.Infrastructure/WinGet/WinGetActionExecutor.cs`

The Setup Assistant should work as a central installation and remediation centre.

Improve:

### Tool selection

Show:
- Tool name.
- Category.
- Current installation state.
- Installation source.

### Version selection

Replace the basic free-text-only experience with:
- Latest stable.
- Latest LTS.
- Available versions.
- Preview versions where supported.
- Recommended version.

Allow manual version input as an advanced option.

Do not assume every WinGet package supports arbitrary version installation.

Validate requested versions against the actual package source before building an installation plan.

### Installation plan

Show:
- Tool.
- Current version.
- Target version.
- Package manager.
- Exact command.
- Reason.
- Expected changes.
- Admin requirements.

### Execution

Maintain:
- Approval.
- Cancellation.
- Progress.
- Logs.
- Verification.
- Retry.

After successful installation, re-detect the tool and update the relevant information.

Avoid duplicate installation logic between System Doctor and Setup Assistant.

---

# PHASE 7 – Settings restructuring

Priority: High

Files:

- `src/DevMaster.Desktop/Views/SettingsView.xaml`
- `src/DevMaster.Desktop/ViewModels/SettingsViewModel.cs`
- `src/DevMaster.Core/Common/DesktopSettings.cs`
- `src/DevMaster.Infrastructure/Persistence/DesktopSettingsService.cs`

The current Settings screen combines too many unrelated responsibilities.

Reorganise it into five categories.

## 7.1 General

Include:
- Theme preference.
- Startup behaviour.
- Minimise to tray.
- Show tray icon.
- Offline mode.

Keep appearance-related controls simple.

The theme toggle should remain available in the main toolbar.

Avoid duplicating multiple ways of changing the same setting unnecessarily.

## 7.2 Workspace

Move workspace-related configuration here:

- Workspace root folder.
- Browse folder.
- Import subfolders.
- Workspace-related preferences.

The main Workspaces screen should also provide a clear route to configure the workspace root.

## 7.3 Developer Tools

Include:
- Tool path overrides.
- Detected executable.
- Custom executable path.
- Reset override.

Use a compact DataGrid or consistent list.

## 7.4 Data and Backup

Include:
- Data directory.
- Database location.
- Config import/export.
- Create backup.
- Restore backup.
- Backup retention.
- Reset application data.

Separate normal backup operations from destructive reset operations.

Require explicit confirmation for restore and reset.

Make the reset description clear about what is preserved and what is deleted.

## 7.5 Support and Diagnostics

Include:
- Application version.
- .NET runtime.
- Windows version.
- Application database information.
- Diagnostics.
- Logs.
- Export diagnostic report.
- Copy diagnostic report.
- Open logs folder.

Keep logs and diagnostics out of the everyday preference experience.

## 7.6 Audit persisted settings

Review every property in DesktopSettings.

Specifically investigate:
- StartupPageBehavior.
- DefaultIde.
- MetadataCacheHours.
- HistoryRetentionDays.
- ProcessOutputMaxLines.
- ScanExclusions.
- DatabasePathOverride.

For every property, determine:

1. Is it actively used?
2. Is it configurable?
3. Is it necessary?
4. Does it have a valid default?
5. Is it safe to remove?

Do not remove a property simply because it is not visible in the current Settings screen.

If a setting is useful, wire it into the correct feature.

If it is obsolete and has no consumers, remove it carefully and preserve compatibility with existing settings.json files.

## 7.7 Optimise Settings loading

Currently, Settings refresh triggers diagnostics retrieval even when the user only needs general preferences.

Change this behaviour.

Load diagnostics and logs on demand.

Refresh them when the user opens the relevant section or explicitly requests refresh.

Avoid repeated filesystem and database operations unnecessarily.

---

# PHASE 8 – Application theme and visual standardisation

Priority: High

Files:

- `src/DevMaster.Desktop/Themes`
- `src/DevMaster.Desktop/Controls`
- `src/DevMaster.Desktop/MainWindow.xaml`
- `src/DevMaster.Desktop/Assets`

The objective is to establish one consistent visual language across every screen.

Do not redesign every screen independently.

## 8.1 Design system

Establish common design tokens for:

- Background.
- Surface.
- Secondary surface.
- Primary text.
- Secondary text.
- Muted text.
- Primary accent.
- Success.
- Warning.
- Danger.
- Information.
- Border.
- Focus.
- Spacing.
- Corner radius.
- Typography.

Keep Light and Dark themes based on the same semantic token names.

Avoid hardcoded colours in individual screens.

## 8.2 Typography

Use a consistent hierarchy:

- Page title.
- Section title.
- Subsection title.
- Body text.
- Secondary text.
- Metadata.
- Monospace command output.

Keep font sizes readable.

Avoid excessively small text for important diagnostic information.

## 8.3 Cards and surfaces

Standardise:
- Card padding.
- Card spacing.
- Border.
- Corner radius.
- Hover state.
- Selected state.
- Disabled state.

Avoid unnecessary nested cards.

Use cards for meaningful grouping, not every individual label.

## 8.4 Icons

Review icons across the entire application.

Create a central icon convention.

Suggested mapping:

| Area | Icon concept |
|---|---|
| Overview | Dashboard |
| Workspaces | Folder |
| Project Workspace | Code / Folder |
| Active Runs | Play |
| System Doctor | Heartbeat / Activity |
| Project Doctor | Shield Check |
| Setup Assistant | Wrench |
| Profiles | Layers |
| History | Clock |
| Reports | File Text |
| Settings | Settings |

For tool categories:
- .NET: development/code icon.
- Node.js: runtime icon.
- Python: Python-related icon.
- Git: source control icon.
- Docker: container icon.
- Kubernetes: orchestration icon.
- Database: database icon.
- IDE: monitor/code editor icon.

Use one consistent icon library and sizing convention.

Avoid mixing arbitrary icon styles.

Do not use emoji as the primary application icon system.

Use the same branding asset in:
- Application icon.
- Main title bar.
- Installer/package.
- About information.

Review the existing custom title-bar logo and application icon to ensure they represent the same visual identity.

## 8.5 Navigation

Standardise:
- Navigation icons.
- Active indicator.
- Hover state.
- Collapsed state.
- Section headings.
- Tooltips.

Review whether navigation grouping makes sense.

Suggested groups:

Workspace:
- Overview.
- Workspaces.
- Active Runs.

Diagnostics:
- System Doctor.
- Project Doctor.

Management:
- Setup Assistant.
- Profiles.

Insights:
- History.
- Reports.

Application:
- Settings.

Do not add unnecessary navigation entries.

## 8.6 Accessibility and usability

Ensure:
- Keyboard navigation.
- Visible focus indicators.
- Readable contrast.
- Tooltips for icon-only actions.
- Appropriate minimum control sizes.
- Meaningful accessible labels.
- Status information is not conveyed by colour alone.

Check both Light and Dark themes.

---

# PHASE 9 – Enterprise reliability and security

Priority: Critical

Review the existing implementations before adding new infrastructure.

## 9.1 Process execution

Review:
- ProcessRunner.
- RunManager.
- WindowsJobObject.
- WinGetActionExecutor.
- DependencyExecutionService.
- RunCommandBuilder.

Ensure:
- No unsafe shell command concatenation.
- Structured arguments.
- Working-directory validation.
- Execution timeouts.
- Cancellation.
- Bounded output.
- Correct process-tree termination.
- Correct exit-code handling.
- Explicit approval for mutations.

## 9.2 Filesystem safety

Review:
- PathGuard.
- AtomicFileWriter.
- ProjectDiscoveryService.
- ManifestDependencyParser.
- ProjectAnalyzer.

Ensure:
- Directory traversal is prevented.
- Symbolic links and junctions are handled safely.
- File-size limits are enforced.
- Scan limits are visible to users.
- External paths cannot silently bypass validation.

## 9.3 Logging

Maintain structured logging.

Ensure:
- Useful error context.
- No sensitive credentials.
- No unnecessary environment-variable disclosure.
- No full secrets in command output.
- Log retention.
- Bounded log files.
- Correct exception categorisation.

## 9.4 Database reliability

Review:
- DatabaseMigrator.
- DevMasterSqliteStore.
- ConfigTransferService.
- DesktopSettingsService.

Ensure:
- Schema migrations are versioned.
- Transactions are used for multi-step operations.
- Backups are verified.
- Restores are atomic where possible.
- Failed imports do not corrupt existing data.
- Database reset and migration errors are handled properly.

## 9.5 Dependency management

Review NuGet package versions.

Ensure:
- No unnecessary dependencies.
- Package versions are consistent.
- Lockfiles are maintained.
- Vulnerability checks are performed.
- Updates are tested before adoption.

Do not update every package simply to use the newest version.

---

# PHASE 10 – Testing and quality assurance

Priority: Critical

Preserve the existing test projects.

Add tests for the improvements rather than replacing the existing suite.

## Core tests

- Tool catalogue validation.
- Version comparison.
- Version compatibility.
- Requirement matching.
- Path validation.
- Security redaction.
- Command validation.

## Application tests

- Project analysis.
- Dependency analysis.
- Recommendations.
- Scan comparisons.
- Version selection.
- Remediation planning.

## Infrastructure tests

- Tool detection.
- Version feeds.
- Offline cache.
- PATH conflicts.
- Package metadata.
- Security audit.
- Database backup and restore.
- Process execution.
- Cancellation.

## Desktop tests

- Dashboard loading.
- Workspaces filtering.
- System Doctor metrics.
- Project Doctor analysis states.
- Settings persistence.
- Navigation.
- Theme switching.
- Cancellation.
- Error presentation.

## Manual Windows verification

Test on:
- Windows 10 build 19044.
- Windows 11.

Test:
- Fresh installation.
- First launch.
- No internet.
- Missing developer tools.
- Multiple tool versions.
- Invalid PATH.
- Corrupt configuration.
- Existing database.
- Backup and restore.
- Application shutdown with running processes.

For UI verification, validate:
- Light theme.
- Dark theme.
- Minimum window size.
- Maximised window.
- Navigation collapsed.
- Large project lists.
- Long command output.
- Long executable paths.

Do not claim a feature is complete until its tests pass.

---

# PHASE 11 – Release and documentation standardisation

Priority: Medium

Review:
- README.md.
- build.ps1.
- .github/workflows/release.yml.
- DevMaster.sln.

## Documentation

Improve README with:
- Application screenshots.
- Feature descriptions.
- Supported operating systems.
- Installation instructions.
- Usage instructions.
- Architecture.
- Build instructions.
- Known limitations.
- Troubleshooting.

Add:
- CHANGELOG.md.
- SECURITY.md.
- CONTRIBUTING.md, if accepting contributions.
- Appropriate LICENSE, if open-source distribution is intended.

Document which ecosystems support:
- Runtime detection.
- Version intelligence.
- Dependency analysis.
- Security auditing.
- Automated remediation.

Do not advertise unsupported functionality as fully supported.

## Release management

Keep the existing self-contained Windows publishing model.

Improve release quality with:
- Version consistency.
- Release notes.
- Artifact checksums.
- Build provenance.
- Dependency inventory/SBOM.
- Release validation.

Investigate Windows code signing and a proper installer/package as a later distribution improvement.

Do not introduce an additional CI workflow unnecessarily. Review the existing release automation separately and retain only the release process that is actually wanted.

---

# IMPLEMENTATION ORDER

The agent must execute the work incrementally.

## Sprint 1 – Correctness and foundation

1. Fix System Doctor metric classification.
2. Fix Home workstation health restoration.
3. Unify workstation scan persistence.
4. Fix Project Doctor stale-result and cancellation handling.
5. Correct security audit status presentation.
6. Audit Settings properties and remove genuinely obsolete functionality.
7. Establish shared UI conventions.

## Sprint 2 – System Doctor intelligence

1. Improve installed tool inventory.
2. Show multiple installed versions.
3. Add tool details.
4. Introduce version catalogue architecture.
5. Implement .NET and Node.js version lists.
6. Add additional providers incrementally.
7. Introduce diagnostic command catalogue.
8. Improve problem explanations and recommendations.

## Sprint 3 – Project Doctor

1. Improve requirement parsing.
2. Improve project technology detection.
3. Improve dependency tables.
4. Improve audit completeness reporting.
5. Improve remediation previews.
6. Improve execution verification.
7. Add tests.

## Sprint 4 – Workspaces and Home

1. Redesign Home information hierarchy.
2. Improve project cards.
3. Improve filters and sorting.
4. Improve project creation and import.
5. Improve Project Workspace layout.
6. Standardise empty states.

## Sprint 5 – Settings and Setup Assistant

1. Restructure Settings.
2. Remove unnecessary duplicated controls.
3. Implement useful persisted settings.
4. Improve Setup Assistant version selection.
5. Improve installation verification.
6. Standardise logs and diagnostics.

## Sprint 6 – Visual and enterprise polish

1. Standardise icons.
2. Standardise themes.
3. Standardise cards and controls.
4. Review accessibility.
5. Improve error handling.
6. Improve documentation.
7. Complete Windows manual testing.
8. Review release packaging.

---

# FINAL ACCEPTANCE CRITERIA

The implementation is complete only when:

1. All existing core functionality remains available.
2. No duplicate or misleading health metrics remain.
3. Home restores the latest workstation scan information.
4. System Doctor displays accurate installed versions and actionable problems.
5. Available version information is sourced and labelled correctly.
6. Diagnostic commands are safe and cancellable.
7. Project Doctor accurately distinguishes requirements, dependencies and security audit states.
8. Incomplete scans never appear as successful security audits.
9. Dependency remediation requires explicit approval.
10. Workspaces has consistent search, filtering, sorting and project actions.
11. Settings is organised and contains no unexplained or dead configuration.
12. Light and Dark themes are consistent across all screens.
13. Icons follow one visual convention.
14. No business logic is unnecessarily duplicated between ViewModels.
15. Existing tests continue to pass.
16. New functionality has appropriate automated tests.
17. Release packaging works on the supported Windows platform.
18. No unnecessary frameworks or dependencies have been introduced.

## Instructions to the coding agent

- First inspect the current implementation before modifying anything.
- Follow the existing file structure.
- Prefer improving existing services over creating duplicate services.
- Do not delete existing working features.
- Do not perform a full architectural rewrite.
- Avoid large, unrelated refactoring.
- Make changes in small, logically grouped batches.
- Run the relevant tests after every phase.
- Run the complete solution build and test suite at the end.
- If a requirement is not supported by the existing implementation, report it rather than implementing a fake or misleading result.
- Keep the application usable throughout the implementation.
- Do