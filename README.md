# Dev Doctor

Dev Doctor is a local-first, Windows-first developer environment diagnostic and setup assistant. It inspects installed SDKs, runtimes, and CLI tools, compares them against project manifests and developer profiles, generates safe version-aware remediation plans, executes approved installations with live verification, and persists diagnostic history locally in SQLite.

## Features

- **System Overview & Detection Engine**: Scans `.NET SDK`, `Node.js`, `npm`, `Git`, `VS Code`, `Python`, `Docker`, and `Angular CLI` across `PATH`, registry `PATH`, known installation directories, and version managers (`nvm`, `fnm`, `volta`, `n`). Reports explicit outcomes (`Installed`, `Missing`, `Unknown`, `Unhealthy`, `Conflict`), architecture, installation source, runtime health, and broken or shadowed `PATH` entries.
- **Project Doctor**: Read-only traversal of project repositories (bounded depth, file-size limits, safe symlink handling, zero script execution) across `.NET` (`global.json`, `*.csproj`, `*.sln`, `Directory.Build.props`), JavaScript/TypeScript (`package.json`, lockfiles, `.nvmrc`, `.node-version`, `angular.json`), Python (`pyproject.toml`, `requirements.txt`, `.python-version`), DevOps (`Dockerfile`, `compose.yaml`, Kubernetes, Helm), and Java (`pom.xml`, `build.gradle`, Gradle wrapper).
- **Setup Assistant**: Generates server-verified remediation plans from the built-in tool catalogue with explicit package IDs, target versions, exact command arguments, privilege indicators, plan expiration, one-time execution guards, live SSE logs, cancellation, retry, `PATH` refresh, and post-install version verification.
- **Development Profiles**: Built-in and customizable developer profiles (`.NET Developer`, `Angular Developer`, `Full Stack Developer`, `DevOps Developer`, `Python Developer`) with operational health checks.
- **Reports & History**: Local SQLite persistence for scans, project checks, and installation outcomes, with export to JSON, Markdown, WinGet DSC YAML, and Team Environment Manifests.
- **CLI & Standalone Windows Executable**: Full CLI (`scan`, `check`, `profile`, `report`, `serve`) and Node.js Single Executable Application (SEA) packaging via `scripts/package-windows.mjs`.

## Architecture

```text
src/
├── DevDoctor.Core/            # Pure TypeScript domain logic (zero Node OS imports)
├── DevDoctor.Infrastructure/  # ProcessRunner, NodeFileSystem, Registry, WinGet, SQLite, Feeds
├── DevDoctor.App/             # Express API, session auth, Host/Origin guards, SSE streaming
├── DevDoctor.Cli/             # CLI commands sharing Core & Infrastructure services
├── api/                       # Typed browser API client
└── components/                # React 19 + Tailwind CSS 4 workbench views
tests/                         # Vitest suite with fake OS/process/filesystem adapters
```

## Quick Start

```bash
npm install
npm run dev
```

Or run the CLI directly:

```bash
npm run scan -- --json
npm run check -- . --json
npx tsx src/DevDoctor.Cli/index.ts profile list
npx tsx src/DevDoctor.Cli/index.ts serve
```

## Scripts

| Command | Description |
| --- | --- |
| `npm run dev` | Starts local Express + Vite dev server on port 3000 |
| `npm run lint` | Runs TypeScript type checking (`tsc --noEmit`) |
| `npm test` | Runs Vitest unit & integration test suite |
| `npm run build` | Builds the production React bundle into `dist/` |
| `npm run package:win` | Builds standalone Windows bundle, SEA blob, checksums, and release archive |

## Security Model

- Standalone server binds strictly to `127.0.0.1` on an ephemeral port (`0`).
- Per-session random Bearer token injected into HTML in memory (never passed in query strings).
- `Host` and `Origin` header validation on every request.
- Controlled `spawn(..., { shell: false })` with discrete argument arrays; project scripts are never executed during analysis.
- Bounded directory traversal, file-size limits, installer timeouts, bounded logs, and parameterized SQLite queries.
