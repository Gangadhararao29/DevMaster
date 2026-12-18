# DevCompass – Remaining Implementation Plan

Do not reimplement features that are already working. Inspect the latest main branch and implement only the following gaps.

## Release 1 – Complete Project Root and Repository Validation

1. Make the selected root folder mandatory for newly created projects.
2. Preserve backward compatibility for existing configurations without a root folder.
3. Ensure repository paths, local overrides, folders, and command working directories cannot escape the project root.
4. Validate canonical paths and symbolic links consistently across all launch and execution paths.
5. Ensure GitHub URL, repository type, default IDE, and default branch remain optional.
6. Preserve support for one repository or multiple repositories under one project.
7. Add missing regression tests for rootless legacy configurations and invalid paths.

Do not change the existing discovery algorithm unless a test exposes an actual defect.

## Release 2 – Complete Remote IIS Connection

File: `Features/Launch/LaunchService.cs`

1. Replace the current copy-host-only IIS behavior.
2. Launch IIS Manager and initiate the remote connection workflow using the configured server hostname.
3. Investigate the supported IIS Manager connection mechanism rather than assuming a command-line argument works.
4. If fully automated connection initiation is not supported, open the appropriate connection workflow and clearly guide the user to complete it.
5. Return accurate launch status and actionable errors.
6. Do not claim the remote server is connected merely because IIS Manager opened.
7. Preserve production confirmation and existing tool-path detection.

Add tests verifying the requested host is used and that local IIS Manager launch alone is not treated as a completed remote connection.

## Release 3 – Stabilization and Security

### A. RunManager

File: `Features/Runs/RunManager.cs`

- Replace unbounded subscriber channels with bounded channels.
- Handle slow SSE consumers without uncontrolled memory growth.
- Retain only the latest 20–30 completed runs.
- Never remove active runs.
- Dispose completed process handles safely.
- Ensure subscribers receive the final status event.
- Add tests for retention, subscribers and process cleanup.

### B. Configuration validation

File: `Features/Storage/ConfigValidator.cs`

Validate unique IDs for:
- Applications.
- Repositories within each application.
- Commands within each repository.
- Environments within each application.
- Resources within each environment.

Reject duplicates with useful errors.

### C. Secret protection

- Strengthen detection of password, access token, refresh token, client secret, connection string and private key fields.
- Normalize field names before validation.
- Ensure configuration exports do not expose credentials.
- Prefer explicitly supported resource fields over arbitrary secret-bearing fields.

### D. .NET project discovery and execution

Files:
- `Features/Discovery/ProjectDiscoveryService.cs`
- `Features/Runs/RunCommandBuilder.cs`

Support correct classification of:
- ASP.NET Core web applications.
- Console applications.
- Worker services.
- Class libraries.
- Test projects.

Allow `dotnet run` for supported runnable projects, not class libraries or test projects by default.

Keep legacy .NET Framework projects clearly identified as Visual Studio launch targets rather than attempting `dotnet run`.

Add tests for each project type.

## Release 4 – Portable Release Verification

Only after the previous releases are manually accepted:

1. Run the complete test suite.
2. Run the frontend production build.
3. Run the .NET publish build.
4. Generate the portable ZIP.
5. Test on a clean compatible Windows machine.
6. Verify configuration persistence and application relocation.
7. Verify application shutdown and child-process cleanup.
8. Update README and release notes.
9. Publish manually to GitHub Releases.

No GitHub Actions or CI/CD.

## Agent execution rules

- Reuse existing implementations.
- Do not rewrite working project discovery, repository management, SSMS launch, or UI screens.
- Implement one release at a time.
- Stop after each release for manual testing and approval.
- Report changed files, tests, manual testing steps and known limitations.
- Do not claim a remote connection succeeded unless it can actually be verified.