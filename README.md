# DevMaster

DevMaster is a native Windows desktop application for project orchestration, workstation diagnostics, dependency analysis, setup remediation, and developer tooling.

It is built with C#, .NET 10, WPF, WPF-UI, CommunityToolkit.Mvvm, SQLite, and the Windows APIs. It combines project/workspace management from DevCompass with workstation and project diagnostics formerly provided by Dev Doctor.

DevMaster has no Node.js runtime requirement, web server, embedded browser, WebView, or localhost HTTP API.

## Features

### Projects and Workspaces

- Discover and manage Git repositories and project folders.
- Create projects with a guided workspace wizard.
- Search, favourite, edit, rediscover, and open projects.
- View repository READMEs in a native Markdown reader.
- Launch repositories in Visual Studio, VS Code, Terminal, Explorer, or GitHub.
- Run approved commands and launch development, QA, or production resources.
- Monitor running process trees with bounded output logs and Windows Job Objects.

### System Doctor

- Detect developer tools including .NET, Node.js, npm, pnpm, Yarn, Angular CLI, Git, Python, Docker, VS Code, Visual Studio, Azure CLI, GitHub CLI, Kubernetes, Helm, Terraform, Java, Gradle, and WinGet.
- Inspect PATH resolution, executable conflicts, Windows Store aliases, architecture, and environment health.
- Compare local tool information with official .NET and Node.js release feeds.

### Project Doctor

- Analyze `.NET`, JavaScript/TypeScript, Python, Docker, Kubernetes, Helm, and Java project requirements.
- Inspect npm, pnpm, Yarn, NuGet, Central Package Management, and lockfile dependencies.
- Check outdated packages and security advisories.
- Preserve read-only repository analysis and require approval before remediation actions.

#### Ecosystem Support Matrix

| Ecosystem | Runtime Detection | Version Intelligence | Dependency Analysis | Security Auditing | Automated Remediation |
|---|---|---|---|---|---|
| .NET | Yes | Yes (dotnet release-metadata) | Yes (`.csproj`, `.fsproj`, CPM, `packages.lock.json`) | Yes (`dotnet list --vulnerable` / NuGet) | Yes (with approval) |
| Node.js / npm / pnpm / Yarn | Yes | Yes (`nodejs.org`, `registry.npmjs.org`) | Yes (`package.json`, lockfiles) | Yes (npm bulk advisory) | Yes (with approval) |
| Python | Yes | WinGet / catalog | Manifest detection (`pyproject.toml`, `requirements.txt`) | No | Tool install via WinGet |
| Java / Gradle | Yes | WinGet / catalog | Manifest detection (`pom.xml`, `build.gradle`) | No | Tool install via WinGet |
| Docker / Kubernetes / Helm / Terraform | Yes | WinGet / catalog | Config/manifest detection | No | Tool install via WinGet |

### Setup and Profiles

- Check WinGet package availability and build remediation plans.
- Execute approved installations through Microsoft.WinGet.Client or the winget CLI.
- Verify installed versions after updates.
- Use built-in or custom development profiles.
- Import and export profile JSON.

### History and Reports

- Store machine scans, project checks, profile checks, dependency audits, and installations in SQLite.
- Compare historical machine scans.
- Export JSON, Markdown, WinGet DSC YAML, and Team Manifest reports.

### Desktop and CLI

- Light and Dark Fluent themes.
- Collapsible navigation and command palette (`Ctrl+K`).
- System tray, notification history, and single-instance activation.
- SQLite backups and verified restores.
- CLI commands for scans, project checks, dependency checks, profiles, and reports.

## Companion CLI

```text
DevMaster.Cli.exe scan [--json] [--offline] [--strict]
DevMaster.Cli.exe check <folder> [--json] [--deps] [--offline]
DevMaster.Cli.exe deps <folder> [--json] [--offline]
DevMaster.Cli.exe profile list [--json]
DevMaster.Cli.exe profile check <id-or-name> [--json] [--offline]
DevMaster.Cli.exe report export [--format json|markdown|winget|manifest] [--out <file>] [--project <folder>] [--deps] [--profile <id>] [--offline]
```

## Solution Architecture

```text
src/
├── DevMaster.Core           # Models, validation, interfaces, path guards, matching
├── DevMaster.Application    # Workflows and application orchestration
├── DevMaster.Infrastructure # SQLite, process execution, WinGet, feeds, persistence, logging
├── DevMaster.Desktop        # WPF shell, XAML views, ViewModels, themes
└── DevMaster.Cli            # Standalone command-line interface

tests/
├── DevMaster.Core.Tests
├── DevMaster.Application.Tests
├── DevMaster.Infrastructure.Tests
└── DevMaster.Desktop.Tests
```

- `DevMaster.Core` has no WPF or Windows UI dependencies.
- `DevMaster.Application` is independent of WPF presentation.
- `DevMaster.Infrastructure` implements persistence and Windows/process integrations.
- `DevMaster.Desktop` is the only presentation project.
- Long-running operations use asynchronous cancellation and bounded progress/output streaming.
- Project paths, command approvals, production launches, and read-only project analysis enforce safety checks.

## UI Guidelines

- Use the existing Fluent WPF shell and shared controls.
- Keep surfaces neutral and use one primary accent color.
- Use green for success, amber for warnings/degraded states, and red for errors or production actions.
- Use compact lists and DataGrids, split panels for master/detail views, and tabs for dense diagnostics.
- Reserve modal dialogs for destructive confirmation, production warnings, command approval, and IDE selection.
- Use the shell notification bar or notification history for non-blocking status messages.
- Support both Light and Dark themes and Windows 10 build 19044 or newer.

## Data and Backups

DevMaster stores its operational data under `%LOCALAPPDATA%\DevMaster`:

```text
DevMaster/
├── DevMaster.db
├── settings.json
├── backups/
├── logs/
├── cache/
└── exports/
```

The SQLite database contains projects, repositories, environments, resources, commands, tool detections, profiles, history, remediation plans, reports, settings, approvals, and feed/cache data.

Settings supports:

- Manual SQLite backup.
- Verified restore from a managed backup or `.db` file.
- Configurable backup retention.
- Integrity and required-schema checks before restore.
- Automatic backups before restore, reset, and replace-import operations.
- Current-format DevMaster project configuration JSON import/export.

Legacy DevCompass and Dev Doctor databases, configuration files, and IDs are not migrated.

## Prerequisites

- Windows 10 build 19044 or later, or Windows 11.
- .NET 10 SDK for building and testing.
- Windows PowerShell 5.1 or PowerShell 7 for `build.ps1`.

## Build and Test

```powershell
dotnet restore DevMaster.sln
dotnet build DevMaster.sln -c Release
dotnet test DevMaster.sln -c Release
```

The release script performs restore, build, tests, self-contained publish, and ZIP packaging:

```powershell
.\build.ps1
```

Common overrides:

```powershell
.\build.ps1 -SkipTests
.\build.ps1 -Configuration Release -Runtime win-x64 -Version 1.2.3
```

Generated artifacts:

- `artifacts\publish\win-x64\DevMaster.exe`
- `artifacts\publish\win-x64\DevMaster.Cli.exe`
- `artifacts\DevMaster-win-x64.zip`

Pushing a commit to `main` runs the GitHub Actions release workflow. It derives a semantic version from conventional commit subjects, builds and tests the application, creates a release tag, and publishes the Windows ZIP.
