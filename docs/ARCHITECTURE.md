# DevMaster — Architecture Overview

DevMaster is a native Windows desktop developer productivity application built on **.NET 10**, **WPF + XAML**, **WPF-UI**, **CommunityToolkit.Mvvm**, and **SQLite**, consolidating **DevCompass** (project, repository, environment, resource, and process launch management) and **Dev Doctor** (workstation health, tool detection, project/dependency analysis, security advisories, WinGet remediation, profiles, history, reports, and CLI).

## Solution Layers

1. **`DevMaster.Core`** (`net10.0`)
   - Domain models, enums, interfaces, validation rules, path containment (`PathGuard`), semver/NuGet matching, tool catalogue, and security normalization.
   - Zero references to WPF, WinForms, ASP.NET Core, or Windows UI libraries.

2. **`DevMaster.Application`** (`net10.0`)
   - Business use cases and orchestration across Projects, Repositories, Environments, Discovery, Launch, Runs, System Doctor, Project Doctor, Dependencies, Remediation, Profiles, History, and Reports.
   - Zero references to WPF or UI frameworks.

3. **`DevMaster.Infrastructure`** (`net10.0-windows`)
   - Concrete implementations for SQLite persistence (`Microsoft.Data.Sqlite` + versioned migrations), Windows process execution & Job Objects (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`), Windows Registry PATH inspection, WinGet & npm-global installation/verification, npm/NuGet metadata & advisory feeds, atomic file writing, report export, and Serilog rolling file logging.

4. **`DevMaster.Desktop`** (`net10.0-windows`, `UseWPF=true`)
   - Pure presentation layer: `App.xaml` composition root (`Microsoft.Extensions.DependencyInjection`), `MainWindow` Fluent shell, collapsible navigation, ViewModels (`CommunityToolkit.Mvvm`), Views, Shared Controls, XAML Theme Dictionaries (Light/Dark), Command Palette (`Ctrl+K`), Single-Instance pipe activation, and System Tray integration.

5. **`DevMaster.Cli`** (`net10.0-windows`)
   - Standalone CLI sharing `DevMaster.Core`, `DevMaster.Application`, and `DevMaster.Infrastructure` (`scan`, `check`, `deps`, `profile`, `report export`).

## Strict Boundaries

- No Vue, React, Angular, Node.js runtime, Express, Kestrel, WebView, or localhost HTTP APIs.
- All long-running operations run asynchronously with `CancellationToken` and `IProgress<T>` / bounded `Channel<T>` streaming; UI updates marshal safely to the WPF Dispatcher.
- Root-folder containment (`PathGuard`), explicit command approval fingerprints, production confirmation dialogs, and read-only project analysis are enforced in Core/Application/Infrastructure regardless of UI caller.
