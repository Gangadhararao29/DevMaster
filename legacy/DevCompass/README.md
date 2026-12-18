# DevCompass (v1.0.0)

**DevCompass** is a portable, single-executable Windows app that keeps your applications, environments (`DEV`, `QA`, `PROD`), repositories (`Backend`, `Frontend`, `SQL`), launch tools, and local run logs in one place.

---

## Quick Start (From the Release ZIP)

1. Extract `DevCompass-v1.0.0-win-x64.zip` to any folder you have write/execute access to.
2. Run **`DevCompass.exe`**.
   - DevCompass requires **no pre-installed .NET runtime or Node.js** to launch.
   - Your default browser opens automatically to `http://127.0.0.1:<random-port>/`.
   - A **DevCompass** icon stays in the Windows system tray (**Open DevCompass** / **Quit**). Closing the browser tab leaves the backend running; launching `DevCompass.exe` again opens the existing instance.
3. On first launch, choose one of:
   - **First-Launch Master Folder Scan:** select a project root folder to auto-detect Backend (`.sln`/`.csproj`), Frontend (`package.json`), and SQL (`.sqlproj`) repositories (leaving any unfound slots empty).
   - **Create Manually** in **Editor**, or click **Load Sample Application**.
   - **Import** an existing `config.json` or PowerShell prototype `apps.json` in **Settings**.

---

## Prerequisites for Developer Actions

DevCompass itself runs standalone, while individual actions require the corresponding tools installed locally (or configured in **Settings → Detected Tools & Manual Overrides**):

- **Running .NET projects:** .NET SDK (checked against `global.json` before running). Legacy `.NET Framework` MVC projects are detected and open in Visual Studio (`F5`).
- **Running Frontend scripts:** Node.js (`npm`, `pnpm`, or `yarn`, chosen from `pnpm-lock.yaml`, `yarn.lock`, or `package.json`).
- **Opening IDEs & Tools:** Visual Studio (`vswhere.exe`), VS Code (`Code.exe`), SSMS (`Ssms.exe`), Windows Terminal (`wt.exe` / PowerShell fallback), Remote Desktop (`mstsc.exe`), and IIS Manager (`InetMgr.exe`, optional; Remote Desktop is the fallback).

---

## Data Storage, Backups & Recovery

All data is stored locally under **`%LOCALAPPDATA%\DevCompass\`**:

- `config.json` — shareable application, repository, environment, and resource definitions (exportable via **Settings → Export**).
- `state.json` — personal settings (theme, favourites, recent apps, tool path overrides, local repository path overrides, command approval hashes).
- `backups\` — automatic backup created before every `config.json` change (latest 10 kept).
- `logs\` — daily rolling Serilog logs (`devcompass-YYYYMMDD.log`).

If `config.json` becomes corrupt, DevCompass preserves the bad file and offers **Restore Latest Backup** in the UI without overwriting data.

---

## Security Model

- Listens only on `127.0.0.1` (random ephemeral port).
- Generates a 32-byte random session token per launch; every `/api/*` request requires `X-DevCompass-Token`, loopback `Host`, and valid `Origin` (no CORS).
- Offers no general command-execution endpoint; actions and runs are built server-side from record IDs.
- Production environments show a red **PRODUCTION** banner and require confirmation before opening SSMS, Remote Desktop, IIS Manager, or deployment folders.
- Running a command or script displays the exact command and folder and stores a SHA-256 approval hash; changing arguments or folder re-prompts for approval.
- Child processes run inside a Windows Job Object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) so **Stop** or **Quit** terminates the entire process tree.

---

## Building from Source

Requires **.NET 10 SDK** (or newer, targeting `net10.0-windows`) and **Node.js / npm**:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

Outputs:
- `artifacts\publish\win-x64\DevCompass.exe`
- `artifacts\DevCompass-v1.0.0-win-x64.zip`
