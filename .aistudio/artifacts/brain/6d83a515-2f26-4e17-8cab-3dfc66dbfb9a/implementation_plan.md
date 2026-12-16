# Dev Doctor — Implementation Plan

Dev Doctor is a local-first diagnostic workbench and CLI that inspects a developer machine and project folder to answer one question: can this machine run this project, and if not, what fixes it? Adapting the blueprint to TypeScript on Node.js with Express 4, React + Vite, and Vitest lets us build, test, and demonstrate Milestone 1 right away in this environment while keeping the full Windows toolchain, WinGet installer flow, and Single Executable (`.exe`) + `.bat` distribution path intact for Release 1.

## User Review & Critical Decisions

> [!IMPORTANT]
> **Pacing Confirmation**: Per your selection, execution will begin with **Milestone 1 only** (Core architecture, tool catalogue format, `.NET` and `Node.js` detectors, fake-backed Vitest suite, design decision log, and `scan` CLI) and **stop for your review** once M1 builds, passes tests, and demonstrates its `scan` output. Milestones M2–M7 will follow one milestone at a time under the same review gate.

- **Confirmed Stack**: Node.js + TypeScript across Core, Infrastructure, CLI, and Express 4 backend, paired with React + Vite for the local web workbench.
- **Confirmed Distribution**: Node.js Single Executable Application (`.exe`) paired with a `.bat` launcher script for Windows (Milestone 7).
- **Confirmed Visual Direction**: Crisp light engineering workbench using cool slate neutrals and focused emerald accents.
- **Database Choice (M7)**: Local SQLite via Node's built-in or lightweight embedded driver with parameterized queries (recommended default for zero external daemon setup; ready when M7 begins).

---

## 1. Overview & Core Concept

- **What It Does**: Inspects installed developer runtimes and tools (`.NET`, `Node.js`, `npm`, `Git`, `VS Code`, `Python`, `Docker`, `Angular CLI`), checks a target repository's version constraints (`global.json`, `.csproj`, `package.json`, `.nvmrc`), generates a deterministic remediation plan, and executes approved WinGet installs with live progress streaming and post-install PATH verification.
- **Target Audience**: Windows software engineers onboarding onto existing repositories, troubleshooting mismatched SDKs/PATH issues, or validating a fresh workstation.
- **Key Value**: Read-only by default, zero telemetry or project script execution, transparent pre-approval command previews, and offline-resilient version feeds.

---

## 2. User Experience & Visual Design

*(Applies to the local web workbench introduced in Milestone 4 and expanded through Milestone 7.)*

- **Key User Flows**:
  1. **Machine Inventory**: Launches directly into a scannable workstation overview showing all 8 core tools, active vs. side-by-side versions, installation paths, and read-only PATH warnings (missing, off-PATH, or shadowed).
  2. **Project Check**: Developer selects or enters a local project folder; Dev Doctor reads manifest files (`global.json`, `.csproj`, `package.json`, `.nvmrc`) without executing scripts and presents a requirement-vs-installed comparison matrix.
  3. **Approve & Verify Fixes**: Mismatches map to server-generated WinGet actions displaying exact package ID, target version, and argument array before the developer approves each action individually. Live installer output streams via Server-Sent Events (SSE), followed by a registry PATH refresh and automatic re-verification.
  4. **History & Export**: View prior scan snapshots, compare cached vs. live `.NET`/`Node.js` release feeds (with explicit stale indicators when offline), and export a WinGet configuration or team manifest.
- **Visual Identity & Theme**:
  - *Aesthetic Direction*: Crisp light engineering workbench—calm, high-density diagnostic clarity inspired by precision lab instruments rather than marketing dashboards.
  - *Color Palette & Mood* (60-30-10 discipline):
    - **60% Neutral Canvas**: Crisp cool off-white canvas (`#F8FAFC`) and pure white primary surfaces (`#FFFFFF`).
    - **30% Structural Surfaces**: Soft slate-100 secondary panels (`#F1F5F9`), `1px` hairline borders (`#E2E8F0`), and slate-900/slate-600 ink hierarchy (`#0F172A`, `#475569`).
    - **10% Accent & Semantic Signals**: Emerald (`#059669` / `#16A34A`) reserved strictly for primary actions and verified/installed states; Amber (`#D97706`) for warnings (off-PATH, stale cache, multiple versions); Crimson (`#DC2626`) for missing requirements or failed installs. Every state pairs color with an explicit text label or affordance icon.
  - *Typography & Hierarchy*: `Plus Jakarta Sans` for crisp structural headings and navigation, `DM Sans` for compact 13px–14px UI prose, and `JetBrains Mono` (`tabular-nums`) for versions, file paths, command previews, and numeric counts.
  - *Component Styling & Layout*:
    - 1440px desktop-first workspace with a fixed `240px–260px` left sidebar (`Inventory`, `Project Check`, `History & Export`), a clean top bar (breadcrumb trail + at most one primary `Rescan` action), and flat single-elevation bordered panels (`border-slate-200`) separated by whitespace rather than nested cards.
    - Compact high-density tables (`36px–44px` row height) with zero-pill metadata (clean text separated by `·`), zero pulsing dots, and zero bottom telemetry bars.
- **Interactive Feedback & States**: Every data view includes populated, empty (with primary action), skeleton loading (matching table geometry), client-side search/status filtering, and inline error logs when an install or probe fails.

---

## 3. Key Product Decisions & Trade-Offs

- **Decision 1 — Node.js + TypeScript over .NET 10**
  - *Chosen Approach*: Implement the modular Core/Infrastructure/CLI/App architecture in TypeScript on Node.js 22 with Express 4 and Vitest.
  - *Why*: `.NET 10` is unavailable in the build container; Node.js 22 is natively available, shares the TypeScript language across backend, CLI, and React frontend, and supports Single Executable Application (`.exe`) packaging.
  - *Alternatives Considered*: Writing unverified `.NET 10` source files (rejected because milestone builds and live `scan` verification cannot run here) or adopting Next.js (unnecessary SSR overhead for a local single-user diagnostic server).

- **Decision 2 — Pure Core Separated from OS & Web Adapters**
  - *Chosen Approach*: Isolate detection logic, version parsing, project manifest analysis, and remediation planning behind injectable interfaces for process execution, filesystem access, environment variables, and Windows registry reads.
  - *Why*: Guarantees fast, deterministic unit tests using fake runners and fake filesystems with zero host side effects, while enabling identical plans across both CLI and web UI.
  - *Alternatives Considered*: Calling `child_process` and `fs` directly inside detectors (rejected as untestable and prone to Windows-specific coupling).

- **Decision 3 — Catalogue-Driven Detection with Targeted Specialists**
  - *Chosen Approach*: Represent each tool declaratively (executables, version flags, regex parser, known install paths, WinGet package ID) for a generic detector, adding specialized logic only where CLI behavior requires it (such as `.NET` via `--list-sdks` and `--list-runtimes`, Windows `.cmd` wrappers, and Microsoft Store alias stub filtering).
  - *Why*: Keeps adding new tools predictable and auditable while respecting Windows edge cases.

- **Decision 4 — Strict Command Allowlisting & Explicit Plan Approval**
  - *Chosen Approach*: All external commands originate exclusively from the built-in catalogue with argument arrays (never shell strings, never interpolated from project files, web feeds, or user input), and execution accepts only server-issued plan IDs after explicit user approval.
  - *Why*: Eliminates command injection risks when scanning untrusted third-party repositories.

---

## 4. Technical Architecture & Data Strategy

### Architecture & Component Diagram

```text
┌─────────────────────────────────────────────────────────────────────────┐
│                       Presentation & Entry Points                       │
│   ┌───────────────────────────┐       ┌─────────────────────────────┐   │
│   │  Dev Doctor CLI           │       │  React + Vite Workbench     │   │
│   │  (scan / check commands)  │       │  (Inventory, Check, Fixes)  │   │
│   └─────────────┬─────────────┘       └──────────────┬──────────────┘   │
└─────────────────┼────────────────────────────────────┼──────────────────┘
                  │                                    │ HTTP + SSE (127.0.0.1)
                  │                                    ▼ (Per-session token)
                  │                     ┌─────────────────────────────┐
                  │                     │  Express 4 Local Server     │
                  │                     │  (Host/Origin guard, plans) │
                  │                     └──────────────┬──────────────┘
                  ▼                                    ▼
┌─────────────────────────────────────────────────────────────────────────┐
│                          DevDoctor Core (Pure)                          │
│  ┌────────────────┐  ┌───────────────────┐  ┌────────────────────────┐  │
│  │ Tool Catalogue │  │ Generic & .NET /  │  │ Project Analyzer &     │  │
│  │ (8 core tools) │─▶│ Node Detectors    │─▶│ Plan Generator         │  │
│  └────────────────┘  └───────────────────┘  └────────────────────────┘  │
└───────────────────────────────────────┬─────────────────────────────────┘
                                        │ Interfaces (Process, FS, Env, Reg)
                                        ▼
┌─────────────────────────────────────────────────────────────────────────┐
│                       Infrastructure Adapters                           │
│  ┌────────────────┐  ┌───────────────────┐  ┌────────────────────────┐  │
│  │ Safe Process   │  │ Windows Registry  │  │ WinGet Runner, Feeds,  │  │
│  │ Runner (NoSh)  │  │ & PATH Refresher  │  │ SQLite Cache & History │  │
│  └────────────────┘  └───────────────────┘  └────────────────────────┘  │
└─────────────────────────────────────────────────────────────────────────┘
```

### Data Model & State
- **Tool Definition**: Declarative record holding `id`, `displayName`, `executables`, `versionArgs`, `parsePattern`, `knownInstallLocations`, and `wingetPackageId`.
- **Detection Result**: Holds `toolId`, `status` (`installed` | `missing` | `unknown` — failed or timed-out probes always yield `unknown`, never `missing`), `versions` (every discovered version + exact binary path + active flag), `detectionMethod`, and `warnings` (off-PATH, shadowed binary, alias stub).
- **Project Requirement & Remediation Plan**: Maps parsed manifest constraints (`global.json`, `.csproj`, `package.json`, `.nvmrc`) against detected machine state to produce server-tracked `PlanAction` items (`planId`, `toolId`, `wingetPackageId`, `targetVersion`, `commandArgs`, `reason`, `status`).

### Security Safeguards
- The local web server binds strictly to `127.0.0.1` on an ephemeral free port, validates `Host` and `Origin` headers on incoming requests, and requires a random per-session `Authorization: Bearer` token kept in memory.
- All spawned processes enforce explicit timeouts and pass discrete argument arrays without shell interpolation, while environment variable values and `.env` file contents are never read into logs or API responses.
- Parameterized SQLite queries store local scan history and cached release feeds safely without dynamic SQL string construction.

### Milestone Sequence (Stopping After M1 for Review)
1. **M1 (Next Execution Step)**: TypeScript project structure (`Core`, `Infrastructure`, `Cli`), Vitest fake-backed test harness, tool catalogue format, `.NET` and `Node.js` detectors, `docs/DECISIONS.md`, and `scan` CLI listing every discovered SDK/Node version with paths. **Stop for review.**
2. **M2**: Remaining 6 tools (`npm`, `Git`, `VS Code`, `Python`, `Docker`, `Angular CLI`), `.cmd` resolution, Store alias filtering, and read-only PATH warnings.
3. **M3**: Read-only project analyzer (`global.json`, `.csproj`, `package.json`, `.nvmrc`) and `check <folder>` CLI requirement table.
4. **M4**: Local Express 4 API with `127.0.0.1` binding, session token, Host/Origin guards, and React + Vite Inventory & Project Check views.
5. **M5**: Server-tracked plan generation, individual WinGet approval UI, SSE progress streaming, post-install registry PATH refresh, and automatic verification.
6. **M6**: `.NET` and `Node.js` release feeds (Latest & LTS) with offline cache and stale indicators.
7. **M7**: WinGet configuration & team manifest export, local scan history, Single Executable (`.exe`) build, and `.bat` launcher.
