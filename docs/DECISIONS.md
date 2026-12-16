# Dev Doctor — Architecture & Design Decisions

## 1. Runtime Adaptation: TypeScript on Node.js 22 (M1)
- **Decision**: Implement Dev Doctor's Core, Infrastructure, CLI, and Express 4 + React workbench in TypeScript on Node.js 22 with Vitest, with Windows distribution targeting Node.js Single Executable Application (`.exe`) plus a `.bat` launcher.
- **Rationale**: `.NET 10` is not present in the build environment, whereas Node.js 22 is natively available and unifies the backend, CLI, and frontend in one language without sacrificing Windows executable packaging or WinGet integration.

## 2. Pure Core Isolated from OS & Web Calls (M1)
- **Decision**: `src/DevDoctor.Core` imports zero Node OS modules (`node:fs`, `node:child_process`, `node:os`, `node:path`) and accesses processes, files, environment paths, and registry values exclusively via `IProcessRunner`, `IFileSystem`, `IEnvironmentProvider`, and `IRegistryReader`.
- **Rationale**: Keeps detection, project analysis, and remediation planning deterministic, read-only, and fast to verify in Vitest with fake implementations without touching host software.

## 3. Declarative Catalogue + Targeted Specialists (M1–M2)
- **Decision**: Store all 8 Release 1 tools (`dotnet`, `nodejs`, `npm`, `git`, `vscode`, `python`, `docker`, `angular-cli`) in `BUILTIN_TOOL_CATALOGUE` validated by `parseToolCatalogue`. Use `GenericToolDetector` for standard tools, `DotNetToolDetector` (`--list-sdks` + `--list-runtimes` + `--version`), and `NodeToolDetector` (PATH + known install locations + `nvm`/`fnm`/`volta`/`n`).
- **Rationale**: Keeps commands static and auditable while handling `.NET`'s multi-SDK layout and Node's side-by-side version managers accurately.

## 4. `Unknown` vs. `Missing`, `.cmd` Safety, and Store Alias Filtering (M1–M2)
- **Decision**: `ProcessRunner` executes binaries with `shell: false`, discrete argument lists, and an explicit timeout (`5000ms`), invoking `cmd.exe /d /c` on Windows only for validated `.cmd`/`.bat` paths (`npm.cmd`, `ng.cmd`, `code.cmd`). Existing binaries whose probes fail or time out report `Unknown` (never `Missing`). 0-byte `WindowsApps` files and Microsoft Store install redirect messages are filtered out as alias stubs.
- **Rationale**: Prevents shell injection, handles Windows batch wrappers safely, and avoids misleading "missing" or false-positive results.

## 5. Read-Only Project Analysis & Server-Tracked Plans (M3 & M5)
- **Decision**: `ProjectAnalyzer` reads only `global.json`, `*.csproj`, `package.json`, and `.nvmrc` up to depth 3 without running project scripts. `PlanGenerator` produces commands solely from `BUILTIN_TOOL_CATALOGUE`, and the API executes only server-created `planId`/`actionId` pairs stored in memory.
- **Rationale**: Prevents untrusted repositories from influencing executed commands or leaking secrets.

## 6. Localhost Security & Streaming SSE over `fetch` (M4–M5)
- **Decision**: The standalone server listens on `127.0.0.1` with an ephemeral port (`0`), validates `Host` and `Origin` headers, and requires a per-session `Authorization: Bearer` token injected into HTML in memory. Client SSE streaming uses `fetch()` + `ReadableStream` rather than `EventSource` so the Bearer header is sent on every API call without putting tokens in URL query strings.
- **Rationale**: Protects local tools and WinGet actions against CSRF, DNS rebinding, and unauthenticated local callers.

## 7. Built-in `node:sqlite`, Release Feed Cache, and Embedded SEA Packaging (M6–M7)
- **Decision**: Persist release feed caches and scan/check history via Node 22's built-in `node:sqlite` (`DatabaseSync`) using parameterized statements, and bundle the Vite-built frontend directly into the standalone Node SEA `.cjs`/`.exe` artifact via `scripts/package-windows.mjs` + `.bat` launchers.
- **Rationale**: Eliminates native C++ addon build dependencies, surfaces stale cache indicators cleanly when offline, and avoids loose `wwwroot` folders in single-file distribution.
