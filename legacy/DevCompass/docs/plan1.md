# DevCompass – Agent Implementation Plan

## Core requirement: Project and Repository structure

### 1. Root folder and project discovery

When creating a project, the user selects one root folder.

- Treat the selected folder as the project root.
- All repository discovery and folder selection must remain restricted to this root.
- Allow multiple folders and nested folders under the root.
- Do not scan parent directories or unrelated locations.
- Do not allow repository paths or working directories to escape the selected root by using `..`, absolute paths, or symbolic links.
- Show the detected folders and repositories under one logical project.

Example:

```text
CompanyProject/
├── UI/
│   └── .git/
├── API/
│   └── .git/
├── Database/
│   └── .git/
└── Shared/
    └── .git/
```

This should appear as:

**Project: CompanyProject**
- UI – GitHub repository A
- API – GitHub repository B
- Database – GitHub repository C
- Shared – GitHub repository D

### 2. Support different repository arrangements

Do not enforce a fixed UI/API/DB structure.

**Scenario A – Multiple repositories**

```text
Project/
├── UI/       (Repository)
└── API/      (Repository)
```

Display two repositories under the same project.

**Scenario B – Single repository**

```text
Project/
└── MainRepo/
    ├── UI/
    ├── API/
    └── Database/
```

Display one repository. Do not create artificial UI/API/DB repository entries.

**Scenario C – Mixed structure**

```text
Project/
├── UI/             (Repository)
├── Backend/        (Repository)
└── Documentation/  (Normal folder)
```

Display two repositories and optionally show the remaining folders as project resources.

### 3. Repository fields and UI

Each repository should have its own independent configuration.

Required:
- Repository name.
- Local folder path.

Optional:
- GitHub repository URL.
- Repository type/role (UI, API, Database, Worker, Shared Library, Other).
- Default IDE.
- Optional launch/run configuration.

Do not require all fields to be populated. A repository must still work without a GitHub URL or a predefined type.

Allow users to add, edit, remove, and rediscover repositories.

The project name should remain the parent grouping. Do not duplicate project-level details inside every repository.

---

## Release 1 – Project and Repository Model

**Goal:** Correct the project structure before adding more functionality.

Tasks:
1. Review the existing application and configuration models.
2. Introduce or update the Project → Repositories relationship.
3. Support multiple repositories under one project.
4. Support a single repository containing UI, API, and DB folders.
5. Make repository fields optional where appropriate.
6. Implement root-folder restrictions for discovery, repository paths, and working directories.
7. Update project creation and editing screens.
8. Update the project workspace to display repositories grouped under the project.
9. Update search, navigation, import/export, and configuration validation for the new structure.
10. Preserve existing user configurations through a safe migration or backward-compatible loading mechanism.

**Acceptance criteria:**
- A project can have one or many repositories.
- Repository fields are not unnecessarily mandatory.
- A single-repository project is displayed correctly.
- Discovery never includes folders outside the selected root.
- Existing configurations are not silently lost.

**Manual testing before release:** Test all three folder arrangements above, nested repositories, invalid paths, configuration migration, and import/export.

---

## Release 2 – Remote IIS and SQL Server Connections

**Goal:** Clicking a server resource should actually initiate the appropriate remote connection, not merely open a local management application.

### IIS Manager

When the user clicks an IIS server resource:

1. Launch Windows IIS Manager (`inetmgr`).
2. Initiate the remote server connection using the configured server name.
3. Use IIS Manager's remote connection workflow.
4. If the connection cannot be initiated automatically, open IIS Manager and provide a clear next step to connect to the configured server.
5. Show a useful error if IIS Manager is unavailable or the connection fails.

Important:
- Do not present opening local IIS Manager as a successful remote connection.
- Do not store remote credentials in ordinary JSON configuration.
- Respect Windows authentication and the user's existing permissions.

### SQL Server / SSMS

When the user clicks a SQL Server resource:

1. Launch SQL Server Management Studio.
2. Pass the configured server name/instance to SSMS.
3. Initiate a connection to that server.
4. Support Windows Authentication by default.
5. If SQL Authentication is supported, handle credentials securely; never save passwords in plain-text JSON.
6. Handle missing SSMS installations and connection failures clearly.

Important:
- Opening SSMS without connecting to the configured server does not satisfy this requirement.
- Avoid claiming a connection succeeded unless the application can verify that it did.

### Server resource configuration

Allow the user to configure:
- Display name.
- Server name / hostname.
- Optional instance name or connection details.
- Connection type (IIS or SQL Server).
- Optional notes.

**Acceptance criteria:**
- IIS resource opens IIS Manager and initiates the remote connection workflow.
- SQL resource opens SSMS with the configured server connection.
- Missing applications and connection failures are handled clearly.
- No credentials are exposed in configuration exports.

**Manual testing before release:** Test valid servers, unavailable servers, missing applications, authentication failures, and Windows Authentication.

---

## Release 3 – Stabilization and Code Review Fixes

**Goal:** Address the issues identified during the previous code review without expanding the feature scope.

### 1. RunManager memory management

File: `Features/Runs/RunManager.cs`

- Replace unbounded subscriber channels with bounded channels.
- Limit retained completed runs to approximately 20–30.
- Dispose completed process handles.
- Remove old completed runs safely.
- Never remove active runs.
- Ensure verbose and long-running processes cannot cause uncontrolled memory growth.

### 2. Nested ID uniqueness

File: `Features/Storage/ConfigValidator.cs`

Validate unique IDs for:
- Applications/projects.
- Repositories.
- Environments.
- Commands.
- Resources.

Reject duplicate IDs with useful validation errors.

### 3. Secret-field validation

File: `Features/Storage/ConfigValidator.cs`

- Strengthen detection of secret-like fields.
- Cover access tokens, refresh tokens, client secrets, connection strings, private keys, and similar values.
- Normalize field names before validation.
- Ensure exports cannot accidentally include credentials.
- Prefer explicitly defined safe configuration fields over accepting arbitrary sensitive fields.

### 4. Command working-directory restrictions

File: `Features/Runs/RunCommandBuilder.cs`

- Restrict saved command working directories to the project root or the relevant repository root by default.
- Validate canonical paths, including traversal and symbolic-link cases.
- If external working directories are intentionally supported, require an explicit configuration and additional approval.

### 5. .NET project discovery

File: `Features/Discovery/ProjectDiscoveryService.cs`

Improve `.csproj` classification:
- ASP.NET Core web applications.
- Console applications.
- Worker services.
- Class libraries.
- Test projects.

Only show valid runnable projects as run targets. Do not offer `dotnet run` for class libraries or unsupported project types.

### 6. IIS connection wording

- Distinguish between opening local IIS Manager and initiating a remote server connection.
- Update labels, status messages, and error messages accordingly.

### 7. Regression tests

Add or update tests for all the above changes, including project/repository migration and root-folder restrictions.

**Acceptance criteria:**
- No unbounded run-output retention.
- Duplicate nested IDs are rejected.
- Sensitive configuration data is protected.
- Commands cannot unexpectedly execute outside their allowed folders.
- Project discovery correctly identifies runnable projects.
- Existing features continue to work.

**Manual testing before release:** Run the full test suite and exercise long-running commands, invalid configurations, project discovery, and server connection workflows.

---

## Release 4 – Portable Release and Distribution

**Goal:** Prepare a stable portable release that can be manually tested and uploaded.

Tasks:
1. Review the existing `build.ps1` and publish profile.
2. Build the Vue frontend and publish the .NET application.
3. Generate a self-contained `win-x64` single-file release.
4. Package the output as a ZIP.
5. Verify that the application runs without installing .NET or Node.js.
6. Verify configuration persistence after restarting the app.
7. Verify configuration behavior when the application folder is moved.
8. Verify process termination and cleanup when the application exits.
9. Verify single-instance behavior and localhost-only access.
10. Update README and release notes with actual supported functionality and limitations.
11. Publish the ZIP manually as a GitHub Release.

Do not add GitHub Actions or automated deployment.

**Acceptance criteria:**
- Portable ZIP works on a clean compatible Windows machine.
- No separate .NET or Node.js installation is required.
- User configuration and backups behave correctly.
- No unintended processes remain after application shutdown.
- GitHub release notes match the actual tested build.

---

## Implementation Rules

- Inspect the existing implementation before changing anything.
- Reuse existing architecture, services, and components wherever possible.
- Avoid rewriting working functionality.
- Keep the application local-first and portable.
- Do not introduce Electron, a database server, or unnecessary external dependencies.
- Keep the existing technology stack.
- Do not add CI/CD.
- Do not start the next release until the current release is manually tested and accepted.
- Update documentation only for functionality actually implemented.

## Recommended execution order

1. Release 1 – Project and Repository Model.
2. Release 2 – Remote IIS and SQL Connections.
3. Release 3 – Stabilization and Code Review Fixes.
4. Release 4 – Portable Build and GitHub Release.

For each release, provide:
- Files changed.
- Implementation summary.
- Any configuration migration.
- Tests added or updated.
- Manual testing checklist.
- Known limitations.

Stop after completing each release and wait for manual testing/approval before proceeding.