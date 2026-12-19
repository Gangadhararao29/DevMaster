# Dev Doctor — Baseline Audit & Identified Gaps

> Historical pre-migration source snapshot. DevMaster uses the stable tool ID `node`; the source project's `nodejs` ID is not migrated or aliased.

## Current Baseline Behaviour
- **Architecture**: Clean 4-layer separation (`DevDoctor.Core`, `DevDoctor.Infrastructure`, `DevDoctor.App`, `DevDoctor.Cli`) with React 19 + Tailwind CSS 4 UI and `node:sqlite` storage.
- **Tests & Build**: 8 Vitest test files (18 tests) pass; `tsc --noEmit` and `vite build` succeed.
- **Detection**: Detects 8 tools (`dotnet`, `nodejs`, `npm`, `git`, `vscode`, `python`, `docker`, `angular-cli`) using `DotNetToolDetector`, `NodeToolDetector`, and `GenericToolDetector`.
- **Project Analysis**: Inspects `global.json`, `*.csproj`, `package.json`, and `.nvmrc` up to depth 3.
- **Remediation**: Generates WinGet/npm plans server-side and streams output over authenticated SSE.

## Identified Bugs & Gaps Addressed in Roadmap
1. **Unused dependencies & committed artifacts**: `@google/genai`, `dotenv`, `autoprefixer`, and generated `dist-win/` binaries were committed in the repository.
2. **WinGet PowerShell non-interactive conflict**: `WinGetService.ts` passed `-Mode Interactive` inside a `-NonInteractive` PowerShell host; fixed to `-Mode Silent` with explicit package availability checks, version-aware `--version` flags, cancellation, retry, and log bounds.
3. **Limited detection outcomes**: `DetectionStatus` only modeled `Installed`, `Missing`, and `Unknown`; lacked `Unhealthy` and `Conflict` states, broken `PATH` entry checks, architecture/source metadata, and scan caching with invalidation.
4. **Limited Project Doctor coverage**: Lacked `.sln`, `Directory.Build.props`, lockfiles/package-manager/React/Vue/Angular workspace detection, `.node-version`, Python (`pyproject.toml`, `requirements.txt`, `.python-version`), DevOps (`Dockerfile`, `compose.yaml`, Kubernetes, Helm), Java (`pom.xml`, `build.gradle`, wrapper), symlink/file-size safety limits, and resolution guidance.
5. **Remediation plan lifecycle gaps**: Lacked plan expiration, one-time execution guards (replay protection), cancellation endpoints, and installation history persistence.
6. **Missing Developer Profiles & Operational Health**: Needed reusable editable/exportable profiles and service/runtime health checks separated from presence.
7. **CLI & Packaging**: Needed `profile` and `report export` CLI subcommands, JSON/Markdown report exports, and reproducible Windows packaging with checksums and release archive generation.
