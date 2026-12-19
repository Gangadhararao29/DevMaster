# DevMaster

**DevMaster** is a unified, native Windows desktop application (C#, .NET 10, WPF + WPF-UI Fluent Design) combining **DevCompass** workspace & environment orchestration with **Dev Doctor** workstation diagnostics, project readiness, dependency & security intelligence, WinGet setup automation, profiles, history, and CLI tooling.

No Node.js runtime, no embedded web server (Kestrel/Express), and no browser/WebView UI dependencies are required at runtime.

---

## Core Capabilities

### Workspaces & Launch Orchestration
- **Overview Dashboard**: Live workstation health summary, recent projects, running child processes with one-click Stop, recent activity feed, and quick actions.
- **Workspaces & Guided 5-Step Wizard**: Create, search, star/favourite, scan root folders (Git repos, `.csproj`/`.sln`, `package.json`, folders), or load the interactive Sample Project.
- **Project Workspace**: Repository launcher (`Visual Studio`, `VS Code`, Terminal, Folder, GitHub branch), `Markdig`-rendered native `FlowDocument` README viewer with clickable heading outline & local relative image assets, runnable `.NET`/`npm`/`pnpm`/`yarn` targets with SHA-256 one-time command approval, and DEV/QA/PROD environment resource launcher with explicit production confirmation.
- **Project Editor**: Tabbed editing for Details, Repositories & Commands, Folders, Environments & Resources, with optimistic revision conflict detection.
- **Active Runs**: Live stdout/stderr console viewer backed by bounded ring buffers and **Windows Job Objects** (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) for deterministic process-tree cleanup.

### Workstation Diagnostics & Dependency Intelligence
- **System Doctor**: Detects 20+ developer tools (`.NET SDK`, `Node.js`, `npm`, `pnpm`, `Yarn`, `Angular CLI`, `Git`, `Python`, `Docker`, `VS Code`, `Visual Studio`, `SSMS`, `Azure CLI`, `GitHub CLI`, `kubectl`, `Helm`, `Terraform`, `Java`, `Gradle`, `PowerShell 7`, `WinGet`), filters 0-byte Windows Store alias stubs, diagnoses PATH shadows & Registry drift, and checks official `.NET` & `Node.js` feeds.
- **Project Doctor**: Bounded read-only project requirement checks (`global.json` `rollForward`, `.csproj` TFMs, `.nvmrc`, `engines.node`, `Dockerfile`, Python, Terraform, Helm, Java) plus full npm/pnpm/yarn/NuGet/CPM lockfile dependency inventory, compatibility, outdated updates, security advisories (`npm` bulk advisory + `dotnet list package --vulnerable`), and approval-gated updates.
- **Setup Assistant**: WinGet package availability checks + 15-minute remediation plans executed via `Microsoft.WinGet.Client` (`-Mode Silent`) with controlled `winget.exe` CLI fallback, `npm` global support, registry PATH refresh, and post-install verification.
- **Development Profiles**: 5 built-in profiles (`.NET Developer`, `Angular Developer`, `Full Stack Developer`, `DevOps Developer`, `Python Developer`) plus custom editable & JSON-importable profiles.
- **History & Scan Diff / Reports**: Historical scans & installations in SQLite, machine scan comparison diffs, and exports in JSON, Markdown, WinGet DSC YAML (`configuration.dsc.yaml`), and Team Manifest JSON.
- **Settings & Data Safety**: Light/Dark Fluent themes, tool executable overrides, validated DevMaster config export/import, configurable SQLite backups and verified restore, offline mode, and runtime diagnostics. Legacy data migration is out of scope.

---

## Companion CLI (`DevMaster.Cli.exe`)

```text
DevMaster.Cli scan [--json] [--offline] [--strict]
DevMaster.Cli check <folder> [--json] [--deps] [--offline]
DevMaster.Cli deps <folder> [--json] [--offline]
DevMaster.Cli profile list [--json]
DevMaster.Cli profile check <id-or-name> [--json] [--offline]
DevMaster.Cli report export [--format json|markdown|winget|manifest] [--out <file>] [--project <folder>] [--deps] [--profile <id>] [--offline]
```

---

## Building, Testing & Packaging

```powershell
# Run build, all tests (Release), and create self-contained win-x64 ZIP
.\build.ps1
```

Outputs:
- `artifacts\publish\win-x64\DevMaster.exe`
- `artifacts\publish\win-x64\DevMaster.Cli.exe`
- `artifacts\DevMaster-win-x64.zip`
