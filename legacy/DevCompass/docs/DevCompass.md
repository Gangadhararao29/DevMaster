# DevCompass: plan and build spec

Give this file to your coding agent together with `DevApps.ps1`.

## 1. What we are building

**DevCompass** is a portable Windows app that keeps all your projects and environments in one place.

**v1 is done when** you can pick an application such as Premier, choose DEV, open its website, SQL Server, server and repository, and run its API and UI from one portable EXE.

## 2. Proposed decisions

- **Name:** DevCompass. It has not been checked for existing products or trademarks.
- **One resource model** replaces separate website, database, IIS, cloud and deployment entities.
- **One EXE:** the UI and default settings are embedded. No installer, `wwwroot` folder or `Start.bat`.
- **Stack:** .NET 10 Minimal API, Vue 3, TypeScript, Vite, Bootstrap 5, Pinia, Vue Router, Lucide, Serilog, xUnit.
- **Storage:** JSON files in `%LOCALAPPDATA%\DevCompass`; no database.
- **App control:** tray icon with Open and Quit. Closing the browser leaves the app running.
- **Deferred:** environment comparison, deployment checklists, portable data mode, browser profile choice, custom editors and cloud-specific features.
- **Excluded:** deployment automation, running SQL, cloud SDKs, GitHub API, login system and admin elevation.

## 3. Constraints to check first

- Run an empty published EXE on a second company machine before building features. SmartScreen, AppLocker or WDAC may block it.
- DevCompass needs no .NET or Node.js to start, but running your projects needs the .NET SDK and Node.js.
- SSMS, Visual Studio, VS Code and IIS Manager must already be installed. IIS Manager may need elevation, so keep Remote Desktop as the fallback.

## 4. Rules for the agent

1. Read `DevApps.ps1` first. List its behaviours and data format, and ask before dropping any.
2. Build milestones M1 to M4 in order and stop after each for review.
3. Finish each feature end to end: storage, API, UI and tests.
4. Do not add libraries or features outside this spec without asking.
5. Never use real server names, credentials or company data in code, tests or samples.
6. End each milestone with build and test output, manual check steps and open questions.

## 5. Solution layout

```text
DevCompass.sln
src/DevCompass.App/
  Program.cs
  Host/        tray, single instance, token, static files
  Features/    Apps, Resources, Discovery, Launch, Runs, Storage
  ui/          Vue app
    src/       api, components, pages, stores, types
tests/DevCompass.Tests/
```

Use `Microsoft.NET.Sdk.Web`, `net10.0-windows`, `OutputType=WinExe`, `UseWindowsForms=true`, nullable enabled and warnings as errors.

## 6. Startup, shutdown and security

1. Take the mutex `Local\DevCompass`. If it is held, ask the first instance over a current-user-only named pipe to open the browser, then exit.
2. Start Kestrel on `127.0.0.1` port `0` and read the assigned port.
3. Generate a 32-byte random token and open `http://127.0.0.1:{port}/#token={token}`.
4. The UI keeps the token in `sessionStorage`, removes it from the address bar and sends it as `X-DevCompass-Token`.
5. Quit warns about running processes, stops them, then stops the server.

- Embed `ui/dist` and serve it with `ManifestEmbeddedFileProvider`.
- Every `/api` request needs the token. Reject unexpected `Host` or `Origin` values and enable no CORS.
- Offer no general execute endpoint. The UI sends record IDs and the backend builds the command.
- Never store passwords or tokens in the JSON files, and never log secrets.

## 7. Data model

`config.json` is shareable:

```json
{
  "schemaVersion": 1,
  "revision": 1,
  "applications": [{
    "id": "guid", "name": "Sample App", "description": "", "tags": [], "notes": "",
    "repositories": [{
      "id": "guid", "name": "Sample API", "type": "api",
      "gitHubUrl": "", "defaultBranch": "main", "localPath": "", "ide": "visualStudio",
      "commands": [{ "id": "guid", "label": "Run", "executable": "dotnet",
                     "arguments": ["run"], "workingDirectory": "" }]
    }],
    "environments": [{
      "id": "guid", "name": "DEV", "order": 1, "isProduction": false,
      "resources": [{ "id": "guid", "kind": "sql", "label": "Main DB",
                      "fields": { "server": "DEVSQL01", "database": "SampleDb", "auth": "windows" },
                      "notes": "" }]
    }]
  }]
}
```

`state.json` holds favourites, recent items, last selection, tool paths, local repository path overrides and command approvals.

| Resource kind | Fields |
| --- | --- |
| `url` | url, role (site, api, swagger, health, admin) |
| `sql` | server, instance, port, database, auth |
| `server` | host, siteName, appPool, physicalPath |
| `folder` | path, component, repositoryId |
| `cloud` | provider, projectOrSubscription, resourceName, portalUrl |

## 8. Storage rules

- Serialise writes with one lock. Write a temporary file, then replace the original.
- Back up `config.json` before each change and keep 10. Logs go in a `logs` folder.
- Reject a save with a stale `revision` (HTTP 409).
- On corrupt JSON, keep the bad file and offer the latest backup.
- Validate imports, preview the changes and clear all command approvals.

## 9. API

| Endpoint | Purpose |
| --- | --- |
| `GET /api/config` | Load applications |
| `POST`, `PUT`, `DELETE /api/applications[/{id}]` | Manage an application and its children |
| `GET`, `PUT /api/state` | Personal settings |
| `POST /api/dialogs/folder` | Native folder picker |
| `POST /api/repositories/{id}/scan` | Discover projects |
| `POST /api/actions/{action}` | Launch a tool using record IDs |
| `POST /api/runs`, `DELETE /api/runs/{id}` | Start and stop a command |
| `GET /api/runs/{id}/output` | Stream output, read with `fetch` so the token is sent |
| `GET /api/tools` | Detected tools and versions |
| `POST /api/import`, `GET /api/export` | Move configuration |

Return errors as `ProblemDetails` with a message the user can act on.

## 10. Launch actions

| Action | How |
| --- | --- |
| URL | Allow `http`/`https` only; open with the shell |
| GitHub | Build repository, pull request, branch and Actions links from the repository URL |
| Folder | `explorer.exe <path>` after checking it exists |
| Visual Studio | Find with `vswhere.exe`; pass the solution path |
| VS Code | Find `Code.exe`; pass the folder |
| Terminal | `wt.exe -d <path>`, else PowerShell in that folder |
| SSMS | `-S <server> -d <database>`, plus `-E` for Windows authentication |
| Remote Desktop | `mstsc.exe /v:<host>` |
| IIS Manager | `InetMgr.exe`; copy the server name for the user |

Allow a manual path override for each tool. Use `ProcessStartInfo.ArgumentList`. In production, confirm before SSMS, Remote Desktop, IIS Manager or opening a deployment folder.

## 11. Discovery and running

- Find `.sln`, `.slnx`, `.csproj`, `package.json` and `.sqlproj` to depth 4.
- Skip `.git`, `.vs`, `bin`, `obj`, `node_modules`, `dist`, `packages` and symbolic links. Make the scan cancellable.
- Pick the package manager from the lock file: `pnpm-lock.yaml`, `yarn.lock`, else npm.
- Before running, check the SDK against `global.json` and check that Node.js exists.
- Allow script names matching `^[A-Za-z0-9:_.-]+$` only, and validate arguments because `npm.cmd` runs through the Windows command shell.
- Show the command and folder, then approve by a hash of executable, arguments and folder. Ask again when it changes.
- Put each run in a Windows Job Object that kills its children on close.
- Keep the last 5,000 output lines in memory. Show running, stopped or failed with the exit code.

## 12. Screens

- **Workspace:** sidebar (search, favourites, recent), header, environment tabs, resource cards with copy buttons, repository panel.
- **Editor:** application details, repositories, environments and resources, with inline validation.
- **Runs:** active processes, output and Stop.
- **Settings:** theme, tool paths, backup, import, export and diagnostics.
- **Search:** `Ctrl+K` across applications, repositories and resources.

Design empty, loading and error states for each. Production tabs show a red band and the word PRODUCTION.

## 13. Milestones

### M1: Shell

- [ ] Create the solution, UI build and embedded static files
- [ ] Add single instance, tray, random port, token and request checks
- [ ] Add the publish profile and build script
- [ ] Accept when the EXE runs on a clean company machine and a request without a token fails

### M2: Daily use

- [ ] Build storage, backups and recovery
- [ ] Build application, repository, environment and resource editing
- [ ] Add links, copy, search, favourites, import and export
- [ ] Accept when a full sample application survives restart and an interrupted save

### M3: Developer actions

- [ ] Add tool detection and launch actions
- [ ] Add discovery, run, output and stop
- [ ] Accept when API and UI start from DevCompass and Quit leaves no child processes

### M4: Release

- [ ] Import data from the PowerShell prototype
- [ ] Finish error messages, diagnostics, README, version number and ZIP
- [ ] Accept when a colleague sets up and runs it from the ZIP alone

## 14. Must-pass tests

- With no .NET or Node.js installed, the app starts and explains what is missing when you run a project.
- A missing repository or tool gives a clear message, and other features still work.
- Corrupt JSON or an interrupted save loses no data.
- A request without a valid token is rejected.
- Stop or Quit leaves no orphan processes.
- A second launch opens the existing instance.

## 15. Publish settings

```xml
<RuntimeIdentifier>win-x64</RuntimeIdentifier>
<SelfContained>true</SelfContained>
<PublishSingleFile>true</PublishSingleFile>
<IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>
<EnableCompressionInSingleFile>true</EnableCompressionInSingleFile>
```

Do not enable trimming or Native AOT.

## 16. First message to the agent

```text
Read DevCompass.md and DevApps.ps1. Summarise the prototype's behaviour,
list anything unclear in the spec, then build M1 only. Stop for my review.
```
