using System.Text.Json;
using DevMaster.Core.Models;
using DevMaster.Infrastructure.Dependencies;
using DevMaster.Infrastructure.Persistence;
using DevMaster.Infrastructure.Runs;
using Microsoft.Data.Sqlite;

namespace DevMaster.Infrastructure.Tests;

public sealed class Phase1ReliabilityTests
{
    [Fact]
    public async Task ProcessRunner_ConcurrentStdoutAndStderr_DoesNotDeadlock()
    {
        var pwsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var script = "$line = 'x' * 512; for ($i=0; $i -lt 150; $i++) { [Console]::Out.WriteLine($line); [Console]::Error.WriteLine($line) }";

        var result = await ProcessRunner.RunAsync(
            pwsh,
            ["-NoProfile", "-NonInteractive", "-Command", script],
            timeout: TimeSpan.FromSeconds(15));

        Assert.False(result.TimedOut);
        Assert.False(result.Cancelled);
        Assert.Equal(0, result.ExitCode);
        Assert.True(result.Stdout.Length > 65536);
        Assert.True(result.Stderr.Length > 65536);
    }

    [Fact]
    public async Task ProcessRunner_Timeout_TerminatesProcessTree()
    {
        var cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = await ProcessRunner.RunAsync(
            cmd,
            ["/c", "ping -n 30 127.0.0.1 > nul"],
            timeout: TimeSpan.FromMilliseconds(500));
        sw.Stop();

        Assert.True(result.TimedOut);
        Assert.False(result.Cancelled);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task SecurityAuditService_UnresolvedNodeDependencies_NeverReportsClean()
    {
        var service = new SecurityAuditService();
        var context = new ProjectDependencyContext(
            ProjectPath: Path.GetTempPath(),
            ProjectName: "TestApp",
            PackageManagers: [PackageManagerKind.Npm],
            DetectedManifests: ["package.json"],
            DetectedLockfiles: [],
            MissingLockfiles: ["package-lock.json"],
            NodeEngineConstraint: null,
            NodeEngineConstraintsByDir: new Dictionary<string, string>(),
            DotnetTargetFrameworks: [],
            ManifestDependencies: [],
            LockfileEntries: [],
            NodeAuditScopes: [],
            DotnetAuditTargets: [],
            Warnings: []);

        var deps = new List<NormalizedDependency>
        {
            new(
                Id: "npm:lodash",
                Name: "lodash",
                Ecosystem: Ecosystem.NodeJs,
                PackageManager: PackageManagerKind.Npm,
                DeclaredVersion: "^4.17.20",
                ResolvedVersion: null,
                LatestStableVersion: "4.17.21",
                LatestPrereleaseVersion: null,
                LatestCompatibleVersion: "4.17.21",
                Classification: DependencyClassification.Direct,
                Scope: DependencyScope.Production,
                SourceManifest: "package.json",
                LockfilePath: null,
                CentrallyManaged: false,
                UpdateKind: UpdateKind.Patch,
                Compatibility: CompatibilityStatus.Compatible,
                CompatibilityReason: "Compatible",
                DeprecatedMessage: null,
                Status: DependencyStatus.Outdated,
                MetadataSource: MetadataSource.Live,
                IsStale: false,
                ParentPackages: [])
        };

        var outcome = await service.AuditAsync(context, deps, offline: false);

        Assert.NotEqual(VulnerabilityAuditStatus.Clean, outcome.Status);
        Assert.Contains(outcome.Warnings, w => w.Contains("lack concrete resolved versions", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SecurityAuditService_ParseNodeAuditJson_HandlesNpmAndPnpmFormats()
    {
        var deps = new List<NormalizedDependency>
        {
            new(
                Id: "npm:minimist",
                Name: "minimist",
                Ecosystem: Ecosystem.NodeJs,
                PackageManager: PackageManagerKind.Npm,
                DeclaredVersion: "1.2.5",
                ResolvedVersion: "1.2.5",
                LatestStableVersion: "1.2.8",
                LatestPrereleaseVersion: null,
                LatestCompatibleVersion: "1.2.8",
                Classification: DependencyClassification.Direct,
                Scope: DependencyScope.Production,
                SourceManifest: "package.json",
                LockfilePath: "package-lock.json",
                CentrallyManaged: false,
                UpdateKind: UpdateKind.Patch,
                Compatibility: CompatibilityStatus.Compatible,
                CompatibilityReason: "Compatible",
                DeprecatedMessage: null,
                Status: DependencyStatus.Outdated,
                MetadataSource: MetadataSource.Live,
                IsStale: false,
                ParentPackages: [])
        };

        var npmJson = """
            {
              "vulnerabilities": {
                "minimist": {
                  "severity": "critical",
                  "range": "<1.2.6",
                  "via": [{ "title": "Prototype Pollution", "url": "https://github.com/advisories/GHSA-xvch-5gv4-984h" }]
                }
              }
            }
            """;

        using var npmDoc = JsonDocument.Parse(npmJson);
        var npmFindings = new List<VulnerabilityFinding>();
        SecurityAuditService.ParseNodeAuditJson(npmDoc.RootElement, deps, PackageManagerKind.Npm, "npm audit --json", "2026-12-18T00:00:00Z", npmFindings);

        Assert.Single(npmFindings);
        Assert.Equal(VulnerabilitySeverity.Critical, npmFindings[0].Severity);
        Assert.Equal("Prototype Pollution", npmFindings[0].Title);

        var pnpmJson = """
            {
              "advisories": {
                "1001": {
                  "module_name": "minimist",
                  "severity": "high",
                  "title": "Prototype Pollution in minimist",
                  "url": "https://npmjs.com/advisories/1001",
                  "vulnerable_versions": "<1.2.6",
                  "patched_versions": ">=1.2.6"
                }
              }
            }
            """;

        using var pnpmDoc = JsonDocument.Parse(pnpmJson);
        var pnpmFindings = new List<VulnerabilityFinding>();
        SecurityAuditService.ParseNodeAuditJson(pnpmDoc.RootElement, deps, PackageManagerKind.Pnpm, "pnpm audit --json", "2026-12-18T00:00:00Z", pnpmFindings);

        Assert.Single(pnpmFindings);
        Assert.Equal(VulnerabilitySeverity.High, pnpmFindings[0].Severity);
        Assert.Equal(">=1.2.6", pnpmFindings[0].PatchedVersion);
    }

    [Fact]
    public void SecurityAuditService_ParseDotnetVulnerableJson_MarksIncompleteWhenProblemsOrUnrestored()
    {
        var unrestoredJson = """
            {
              "version": 1,
              "problems": [{ "text": "Project has not been restored." }],
              "projects": [
                {
                  "path": "App.csproj",
                  "frameworks": []
                }
              ]
            }
            """;

        var result = SecurityAuditService.ParseDotnetVulnerableJson(unrestoredJson, "C:\\Repo\\App.csproj");

        Assert.True(result.Succeeded);
        Assert.True(result.Incomplete);
        Assert.NotEmpty(result.Warnings);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public async Task DependencyExecutionService_ExpiredPlan_BlocksExecutionAndRecordsHistory()
    {
        using var store = new DevMasterSqliteStore(":memory:");
        var service = new DependencyExecutionService(store);

        var expiredPlan = new DependencyExecutionPlan(
            PlanId: "depplan-expired1",
            ProjectPath: "C:\\Temp\\Proj",
            CreatedAt: DateTimeOffset.UtcNow.AddMinutes(-30).ToString("O"),
            ExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O"),
            Actions: []);

        var action = new DependencyExecutionAction
        {
            ActionId = "depact-1",
            PlanId = expiredPlan.PlanId,
            PlanExpiresAt = expiredPlan.ExpiresAt,
            RecommendationId = "rec-1",
            PackageName = "lodash",
            Ecosystem = Ecosystem.NodeJs,
            PackageManager = PackageManagerKind.Npm,
            Category = "security",
            CurrentVersion = "4.17.20",
            TargetVersion = "4.17.21",
            SourceManifest = "package.json",
            WorkingDirectory = "C:\\Temp\\Proj",
            Executable = "npm",
            Args = ["install", "lodash@4.17.21"],
            DisplayCommand = "npm install lodash@4.17.21",
            CanAutoExecute = true
        };

        var result = await service.ExecuteActionAsync(expiredPlan, action, approved: true);

        Assert.Equal("expired", result.Status);
        Assert.Contains(result.Logs, l => l.Contains("expired", StringComparison.OrdinalIgnoreCase));

        var history = await store.ListInstallationHistoryAsync();
        Assert.Single(history);
        Assert.Equal("expired", history[0].Status);
        Assert.Equal("lodash", history[0].PackageId);
    }

    [Fact]
    public async Task DependencyExecutionService_VerifyInstalledVersionAsync_ConfirmsOrRejectsVersion()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-verify-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempDir, "package.json"), """
                {
                  "name": "verify-app",
                  "dependencies": { "lodash": "^4.17.21" }
                }
                """);
            await File.WriteAllTextAsync(Path.Combine(tempDir, "package-lock.json"), """
                {
                  "name": "verify-app",
                  "lockfileVersion": 3,
                  "packages": {
                    "": { "dependencies": { "lodash": "^4.17.21" } },
                    "node_modules/lodash": { "version": "4.17.21" }
                  }
                }
                """);

            var service = new DependencyExecutionService();
            var matchingAction = new DependencyExecutionAction
            {
                ActionId = "a1",
                RecommendationId = "r1",
                PackageName = "lodash",
                Ecosystem = Ecosystem.NodeJs,
                PackageManager = PackageManagerKind.Npm,
                Category = "minor",
                TargetVersion = "4.17.21",
                WorkingDirectory = tempDir,
                DisplayCommand = "npm install lodash@4.17.21"
            };

            var (ok, _) = await service.VerifyInstalledVersionAsync(matchingAction, CancellationToken.None);
            Assert.True(ok);

            var mismatchedAction = new DependencyExecutionAction
            {
                ActionId = "a2",
                RecommendationId = "r2",
                PackageName = "lodash",
                Ecosystem = Ecosystem.NodeJs,
                PackageManager = PackageManagerKind.Npm,
                Category = "minor",
                TargetVersion = "4.18.0",
                WorkingDirectory = tempDir,
                DisplayCommand = "npm install lodash@4.18.0"
            };

            var (okMismatch, msgMismatch) = await service.VerifyInstalledVersionAsync(mismatchedAction, CancellationToken.None);
            Assert.False(okMismatch);
            Assert.Contains("4.17.21", msgMismatch);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task LegacyMigrationService_DevCompassImport_IsTransactionalAndIdempotent()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-mig-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var configJson = """
                {
                  "schemaVersion": 1,
                  "revision": 1,
                  "applications": [
                    {
                      "id": "app-portal",
                      "name": "PortalApp",
                      "rootPath": "",
                      "repositories": [
                        { "id": "repo-web", "name": "WebRepo", "localPath": "", "kind": "UI" }
                      ],
                      "folders": [],
                      "environments": []
                    }
                  ]
                }
                """;
            await File.WriteAllTextAsync(Path.Combine(tempDir, "config.json"), configJson);

            using var store = new DevMasterSqliteStore(":memory:");
            var migration = new LegacyMigrationService(store);

            var first = await migration.ImportFromDevCompassDirectoryAsync(tempDir);
            Assert.True(first.Succeeded);
            Assert.Equal(1, first.ProjectsImported);
            Assert.Equal(0, first.ProjectsUpdated);

            var second = await migration.ImportFromDevCompassDirectoryAsync(tempDir);
            Assert.True(second.Succeeded);
            Assert.Equal(0, second.ProjectsImported);
            Assert.Equal(0, second.ProjectsUpdated);

            var projects = await store.ListProjectsAsync();
            Assert.Single(projects);
            Assert.Equal(1, projects[0].Revision);

            // Verify transaction rollback on failure leaves zero partial writes
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await store.RunInTransactionAsync(async ct =>
                {
                    await store.CreateProjectAsync(new ProjectRecord { Id = "app-temp", Name = "TempProj" }, ct);
                    throw new InvalidOperationException("Simulated failure midway through import");
                });
            });

            var afterRollback = await store.ListProjectsAsync();
            Assert.Single(afterRollback);
            Assert.DoesNotContain(afterRollback, p => p.Id == "app-temp");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
