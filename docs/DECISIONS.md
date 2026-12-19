# Dev Doctor — Architecture & Design Decisions

> Historical pre-migration source decisions. DevMaster is the native C# / WPF application and uses the stable tool ID `node`, not the source project's `nodejs` ID.

## 1. Runtime Adaptation: TypeScript on Node.js 22 (Phase 0)
- **Decision**: Implement Dev Doctor's Core, Infrastructure, CLI, and Express 4 + React 19 workbench in TypeScript on Node.js 22 with Vitest, with Windows distribution targeting Node.js Single Executable Application (`devdoctor.exe` via `sea-prep.blob` + `postject`) plus a `.bat` launcher.
- **Rationale**: Node.js 22 provides built-in SQLite (`node:sqlite`), SEA support, and unifies backend, CLI, and React frontend without external runtime dependencies or native addon build chains.

## 2. Pure Core Isolated from OS & Web Calls
- **Decision**: `src/DevDoctor.Core` imports zero Node OS modules (`node:fs`, `node:child_process`, `node:os`, `node:path`) and accesses processes, files, environment paths, and registry values exclusively via `IProcessRunner`, `IFileSystem`, `IEnvironmentProvider`, and `IRegistryReader`.
- **Rationale**: Keeps detection, project analysis, operational health checks, development profile evaluation, and remediation planning deterministic, read-only, and verifiable in Vitest with in-memory fakes.

## 3. Declarative Catalogue, Specialist Detectors, and Health Outcomes (Phase 1)
- **Decision**: Store all 8 tools (`dotnet`, `nodejs`, `npm`, `git`, `vscode`, `python`, `docker`, `angular-cli`) in `BUILTIN_TOOL_CATALOGUE` validated by `parseToolCatalogue`. Use `DotNetToolDetector` (`--list-sdks`, `--list-runtimes`, `--version`), `NodeToolDetector` (`PATH`, known install locations, `nvm`/`fnm`/`volta`/`n`), and `GenericToolDetector`. Report explicit outcomes (`installed`, `missing`, `unknown`, `unhealthy`, `conflict`), installation source, architecture, version manager, runtime health, and broken or shadowed `PATH` entries, with a 30s server-side `ToolScanner` TTL cache invalidated on installations.
- **Rationale**: Separates timeouts/inconclusive probes (`unknown`) from failing binaries (`unhealthy`) and `PATH` shadowing (`conflict`), and prevents store execution alias stubs (`0-byte WindowsApps` or redirect messages) from producing false positives.

## 4. Safe Multi-Ecosystem Project Doctor (Phase 2)
- **Decision**: `ProjectAnalyzer` performs strictly read-only inspection (no script execution) across `.NET` (`global.json`, `*.csproj`, `*.sln`, `Directory.Build.props`), JS/TS (`package.json`, lockfiles, `.nvmrc`, `.node-version`, `angular.json`), Python (`pyproject.toml`, `requirements.txt`, `.python-version`), DevOps (`Dockerfile`, `compose.yaml`, Kubernetes, Helm), and Java (`pom.xml`, `build.gradle`, Gradle wrapper) within bounded depth (`3`), file size (`512 KB`), file count (`200`), and symlink/loop protection.
- **Rationale**: Untrusted repositories can never trigger arbitrary command execution or infinite symlink traversal during analysis.

## 5. Safe Remediation Lifecycle, Profiles & Operational Health (Phases 3–4)
- **Decision**: `PlanGenerator` emits server-tracked plans with explicit expiration (`15m`), catalogue-only package/version arguments (`--version`), privilege indicators, verification steps, `investigate` actions (`runner: 'diagnostic'`) for `Unknown` tools, and `repair` actions for `Unhealthy` tools. The Express API enforces one-time execution (`409`), expiration (`410`), concurrent execution locks (`409`), cancellation (`AbortController`), fresh retry action creation, `Microsoft.WinGet.Client` `-Mode Silent` execution, post-install `PATH` refresh & target version verification, `EnvironmentHealthService` checks (including separate Docker daemon probing), and built-in/custom `DevelopmentProfiles`.
- **Rationale**: Prevents plan forgery, replay races, interactive installer hangs, and blind installation over broken/unknown installations.

## 6. Localhost Security, SQLite History & Single-File Packaging (Phases 4–7)
- **Decision**: Standalone `localServer` binds strictly to `127.0.0.1` on ephemeral port `0`, validates `Host` and `Origin` headers, and requires a per-session random Bearer token injected into HTML in memory. Client SSE uses `fetch()` + `ReadableStream` so tokens never appear in URLs. SQLite (`node:sqlite`) persists scan history, installation outcomes, custom profiles, and feed caches via parameterized statements. `scripts/package-windows.mjs` embeds Vite build assets into `dist-win/devdoctor.cjs`, builds `sea-prep.blob`, writes `SHA256SUMS.txt` and `packaging-manifest.json`, and provides `build-exe.bat` for Windows `postject` injection and verification.
- **Rationale**: Protects local workstations against CSRF/DNS rebinding and keeps all history, reports, and distribution self-contained.
