using System.Text.Json;
using DevMaster.Core.Common;
using DevMaster.Core.Interfaces;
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
    public async Task RunInTransactionAsync_RollsBackOnFailure()
    {
        using var store = new DevMasterSqliteStore(":memory:");
        await store.CreateProjectAsync(new ProjectRecord { Id = "app-portal", Name = "PortalApp" });

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await store.RunInTransactionAsync(async ct =>
            {
                await store.CreateProjectAsync(new ProjectRecord { Id = "app-temp", Name = "TempProj" }, ct);
                throw new InvalidOperationException("Simulated failure midway through transaction");
            });
        });

        var afterRollback = await store.ListProjectsAsync();
        Assert.Single(afterRollback);
        Assert.DoesNotContain(afterRollback, p => p.Id == "app-temp");
    }

    [Fact]
    public async Task ConfigTransferService_ReplaceImport_RollsBackAllDeletesOnMidImportFailure()
    {
        using var inner = new DevMasterSqliteStore(":memory:");
        await inner.CreateProjectAsync(new ProjectRecord { Id = "proj-orig", Name = "OriginalApp" });
        await inner.SaveCommandApprovalAsync(new CommandApprovalRecord(
            "cmd:orig", "sha256", "dotnet", ["--info"], "C:\\", DateTimeOffset.UtcNow.ToString("O")));

        var failingStore = new FailOnCreateProjectStore(inner);
        var transfer = new ConfigTransferService(failingStore);

        const string incomingJson = """
            {
              "schemaVersion": 1,
              "revision": 1,
              "applications": [
                {
                  "id": "proj-new",
                  "name": "NewImportedApp",
                  "rootPath": "",
                  "repositories": [],
                  "folders": [],
                  "environments": []
                }
              ]
            }
            """;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            transfer.ApplyImportAsync(incomingJson, merge: false));

        var projects = await inner.ListProjectsAsync();
        var kept = Assert.Single(projects);
        Assert.Equal("proj-orig", kept.Id);
        Assert.NotNull(await inner.GetCommandApprovalAsync("cmd:orig"));
    }

    [Fact]
    public async Task ConfigTransferService_ImportsCurrentConfigFormat()
    {
        using var store = new DevMasterSqliteStore(":memory:");
        var transfer = new ConfigTransferService(store);

        const string currentConfigJson = """
            {
              "schemaVersion": 1,
              "revision": 1,
              "applications": [
                {
                  "id": "proj-current",
                  "name": "CurrentConfigProject",
                  "rootPath": "",
                  "repositories": [],
                  "folders": [],
                  "environments": []
                }
              ]
            }
            """;

        var preview = await transfer.PreviewImportAsync(currentConfigJson);
        Assert.True(preview.IsValid);

        var report = await transfer.ApplyImportAsync(currentConfigJson);

        Assert.Equal(1, report.ProjectsImported);
        Assert.Equal("proj-current", Assert.Single(await store.ListProjectsAsync()).Id);
    }

    [Fact]
    public async Task ConfigTransferService_RejectsLegacyAppsJsonWithoutReplacingProjects()
    {
        using var store = new DevMasterSqliteStore(":memory:");
        await store.CreateProjectAsync(new ProjectRecord { Id = "proj-existing", Name = "ExistingProject" });
        var transfer = new ConfigTransferService(store);
        const string legacyAppsJson = """{"apps":[{"name":"LegacyProject"}]}""";

        var preview = await transfer.PreviewImportAsync(legacyAppsJson);
        Assert.False(preview.IsValid);
        Assert.Contains(preview.Errors, error => error.Contains("'applications' array", StringComparison.Ordinal));
        await Assert.ThrowsAsync<DomainValidationException>(() => transfer.ApplyImportAsync(legacyAppsJson));

        var existing = Assert.Single(await store.ListProjectsAsync());
        Assert.Equal("proj-existing", existing.Id);
    }

    [Fact]
    public async Task DatabaseBackupAndRestore_SupportsBackupRetentionPruningAndRejectsCorruptBackups()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-bkp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new AppPaths(tempDir);
            paths.EnsureCreated();
            using var store = new DevMasterSqliteStore(paths);

            await store.CreateProjectAsync(new ProjectRecord { Id = "proj-1", Name = "FirstProject" });
            var firstBackup = await store.CreateBackupAsync("manual", retentionCount: 2);
            Assert.NotNull(firstBackup);
            Assert.True(File.Exists(firstBackup));

            var verification = await store.VerifyBackupAsync(firstBackup!);
            Assert.True(verification.IsValid);
            Assert.Equal(DatabaseMigrator.LatestSchemaVersion, verification.SchemaVersion);

            // Modify DB and take two more backups with retentionCount: 2 -> oldest should be pruned
            await store.CreateProjectAsync(new ProjectRecord { Id = "proj-2", Name = "SecondProject" });
            var secondBackup = await store.CreateBackupAsync("manual", retentionCount: 2);
            var thirdBackup = await store.CreateBackupAsync("manual", retentionCount: 2);
            Assert.NotNull(secondBackup);
            Assert.NotNull(thirdBackup);

            var backups = await store.ListBackupsAsync();
            Assert.Equal(2, backups.Count(b => b.FileName.StartsWith("DevMaster.backup-", StringComparison.OrdinalIgnoreCase)));
            Assert.False(File.Exists(firstBackup));

            // Create a fresh backup of state with only proj-1 by deleting proj-2, backing up, then resetting
            var p2 = await store.GetProjectAsync("proj-2");
            Assert.NotNull(p2);
            await store.DeleteProjectAsync("proj-2", p2!.Revision);
            var restoreSource = await store.CreateBackupAsync("restore-point", retentionCount: 5);
            Assert.NotNull(restoreSource);

            // Reset wipes projects (and creates an automatic pre-reset backup)
            await store.ResetAllDataAsync();
            Assert.Empty(await store.ListProjectsAsync());

            // Corrupt backup is rejected without touching active DB
            var corruptPath = Path.Combine(tempDir, "corrupt.db");
            await File.WriteAllTextAsync(corruptPath, "not a sqlite database");
            var corruptCheck = await store.VerifyBackupAsync(corruptPath);
            Assert.False(corruptCheck.IsValid);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.RestoreFromBackupAsync(corruptPath));

            // Non-DevMaster SQLite DB is also rejected
            var foreignDbPath = Path.Combine(tempDir, "foreign.db");
            using (var foreignConn = new SqliteConnection($"Data Source={foreignDbPath};Pooling=False"))
            {
                foreignConn.Open();
                using var cmd = foreignConn.CreateCommand();
                cmd.CommandText = "CREATE TABLE foo (id INTEGER PRIMARY KEY); INSERT INTO foo VALUES (1);";
                cmd.ExecuteNonQuery();
            }
            var foreignCheck = await store.VerifyBackupAsync(foreignDbPath);
            Assert.False(foreignCheck.IsValid);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.RestoreFromBackupAsync(foreignDbPath));

            // Valid restore brings back proj-1 and takes a pre-restore backup
            await store.RestoreFromBackupAsync(restoreSource!, retentionCount: 10);
            var restoredProjects = await store.ListProjectsAsync();
            var restored = Assert.Single(restoredProjects);
            Assert.Equal("proj-1", restored.Id);
            Assert.Contains(await store.ListBackupsAsync(), b => b.FileName.Contains("pre-restore", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ResetAllDataAsync_AutomaticBackupUsesConfiguredRetention()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-reset-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new AppPaths(tempDir);
            paths.EnsureCreated();
            using var store = new DevMasterSqliteStore(paths);

            await store.CreateProjectAsync(new ProjectRecord { Id = "before-reset", Name = "Before Reset" });
            Assert.NotNull(await store.CreateBackupAsync("manual-one", retentionCount: 3));
            Assert.NotNull(await store.CreateBackupAsync("manual-two", retentionCount: 3));

            await store.ResetAllDataAsync(retentionCount: 1);

            var managedBackups = (await store.ListBackupsAsync())
                .Where(b => b.FileName.StartsWith("DevMaster.backup-", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var preResetBackup = Assert.Single(managedBackups);
            Assert.Contains("pre-reset", preResetBackup.FileName, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await store.ListProjectsAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task RestoreFromOlderManagedBackup_PreservesSourceWhenRetentionPrunesIt()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-old-restore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new AppPaths(tempDir);
            paths.EnsureCreated();
            using var store = new DevMasterSqliteStore(paths);

            await store.CreateProjectAsync(new ProjectRecord { Id = "old-project", Name = "Old Project" });
            var oldBackup = await store.CreateBackupAsync("old-source", retentionCount: 10);
            Assert.NotNull(oldBackup);

            await store.CreateProjectAsync(new ProjectRecord { Id = "new-project", Name = "New Project" });
            Assert.NotNull(await store.CreateBackupAsync("new-source", retentionCount: 10));

            await store.RestoreFromBackupAsync(oldBackup!, retentionCount: 1);

            var projects = await store.ListProjectsAsync();
            Assert.Contains(projects, p => p.Id == "old-project");
            Assert.DoesNotContain(projects, p => p.Id == "new-project");

            var managedBackups = (await store.ListBackupsAsync())
                .Where(b => b.FileName.StartsWith("DevMaster.backup-", StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.Single(managedBackups);
            Assert.Contains("pre-restore", managedBackups[0].FileName, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class FailOnCreateProjectStore(IDevMasterStore inner) : IDevMasterStore
    {
        public Task<IReadOnlyList<ProjectRecord>> ListProjectsAsync(CancellationToken cancellationToken = default) =>
            inner.ListProjectsAsync(cancellationToken);
        public Task<ProjectRecord?> GetProjectAsync(string projectId, CancellationToken cancellationToken = default) =>
            inner.GetProjectAsync(projectId, cancellationToken);
        public Task<ProjectRecord> CreateProjectAsync(ProjectRecord project, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated mid-import failure.");
        public Task<ProjectRecord> UpdateProjectAsync(ProjectRecord project, int expectedRevision, CancellationToken cancellationToken = default) =>
            inner.UpdateProjectAsync(project, expectedRevision, cancellationToken);
        public Task DeleteProjectAsync(string projectId, int expectedRevision, CancellationToken cancellationToken = default) =>
            inner.DeleteProjectAsync(projectId, expectedRevision, cancellationToken);
        public Task SetProjectFavouriteAsync(string projectId, bool isFavourite, CancellationToken cancellationToken = default) =>
            inner.SetProjectFavouriteAsync(projectId, isFavourite, cancellationToken);
        public Task TouchProjectOpenedAsync(string projectId, CancellationToken cancellationToken = default) =>
            inner.TouchProjectOpenedAsync(projectId, cancellationToken);
        public Task<IReadOnlyDictionary<string, string>> GetToolPathOverridesAsync(CancellationToken cancellationToken = default) =>
            inner.GetToolPathOverridesAsync(cancellationToken);
        public Task SetToolPathOverrideAsync(string toolId, string? executablePath, CancellationToken cancellationToken = default) =>
            inner.SetToolPathOverrideAsync(toolId, executablePath, cancellationToken);
        public Task<IReadOnlyDictionary<string, string>> GetRepositoryPathOverridesAsync(CancellationToken cancellationToken = default) =>
            inner.GetRepositoryPathOverridesAsync(cancellationToken);
        public Task SetRepositoryPathOverrideAsync(string repositoryId, string? localPath, CancellationToken cancellationToken = default) =>
            inner.SetRepositoryPathOverrideAsync(repositoryId, localPath, cancellationToken);
        public Task<CommandApprovalRecord?> GetCommandApprovalAsync(string approvalKey, CancellationToken cancellationToken = default) =>
            inner.GetCommandApprovalAsync(approvalKey, cancellationToken);
        public Task SaveCommandApprovalAsync(CommandApprovalRecord approval, CancellationToken cancellationToken = default) =>
            inner.SaveCommandApprovalAsync(approval, cancellationToken);
        public Task ClearCommandApprovalsAsync(CancellationToken cancellationToken = default) =>
            inner.ClearCommandApprovalsAsync(cancellationToken);
        public Task<IReadOnlyList<DevelopmentProfile>> ListCustomProfilesAsync(CancellationToken cancellationToken = default) =>
            inner.ListCustomProfilesAsync(cancellationToken);
        public Task SaveCustomProfileAsync(DevelopmentProfile profile, CancellationToken cancellationToken = default) =>
            inner.SaveCustomProfileAsync(profile, cancellationToken);
        public Task DeleteCustomProfileAsync(string profileId, CancellationToken cancellationToken = default) =>
            inner.DeleteCustomProfileAsync(profileId, cancellationToken);
        public Task InsertScanHistoryAsync(ScanHistoryEntry entry, CancellationToken cancellationToken = default) =>
            inner.InsertScanHistoryAsync(entry, cancellationToken);
        public Task<IReadOnlyList<ScanHistoryEntry>> ListScanHistoryAsync(int limit = 50, string? kindFilter = null, CancellationToken cancellationToken = default) =>
            inner.ListScanHistoryAsync(limit, kindFilter, cancellationToken);
        public Task InsertInstallationHistoryAsync(InstallationHistoryEntry entry, CancellationToken cancellationToken = default) =>
            inner.InsertInstallationHistoryAsync(entry, cancellationToken);
        public Task<IReadOnlyList<InstallationHistoryEntry>> ListInstallationHistoryAsync(int limit = 50, CancellationToken cancellationToken = default) =>
            inner.ListInstallationHistoryAsync(limit, cancellationToken);
        public Task<(string PayloadJson, string FetchedAt)?> GetFeedCacheAsync(string toolId, CancellationToken cancellationToken = default) =>
            inner.GetFeedCacheAsync(toolId, cancellationToken);
        public Task SaveFeedCacheAsync(string toolId, string payloadJson, string fetchedAt, CancellationToken cancellationToken = default) =>
            inner.SaveFeedCacheAsync(toolId, payloadJson, fetchedAt, cancellationToken);
        public Task<(string PayloadJson, string FetchedAt)?> GetPackageMetadataCacheAsync(string cacheKey, CancellationToken cancellationToken = default) =>
            inner.GetPackageMetadataCacheAsync(cacheKey, cancellationToken);
        public Task SavePackageMetadataCacheAsync(string cacheKey, string ecosystem, string packageName, string payloadJson, string fetchedAt, CancellationToken cancellationToken = default) =>
            inner.SavePackageMetadataCacheAsync(cacheKey, ecosystem, packageName, payloadJson, fetchedAt, cancellationToken);
        public Task<string?> GetAppSettingAsync(string key, CancellationToken cancellationToken = default) =>
            inner.GetAppSettingAsync(key, cancellationToken);
        public Task SaveAppSettingAsync(string key, string valueJson, CancellationToken cancellationToken = default) =>
            inner.SaveAppSettingAsync(key, valueJson, cancellationToken);
        public Task SaveToolDetectionsAsync(IReadOnlyList<DetectionResult> detections, string scannedAt, CancellationToken cancellationToken = default) =>
            inner.SaveToolDetectionsAsync(detections, scannedAt, cancellationToken);
        public Task<IReadOnlyList<DetectionResult>> GetLatestToolDetectionsAsync(CancellationToken cancellationToken = default) =>
            inner.GetLatestToolDetectionsAsync(cancellationToken);
        public Task SaveRemediationPlanAsync(RemediationPlan plan, string planKind, CancellationToken cancellationToken = default) =>
            inner.SaveRemediationPlanAsync(plan, planKind, cancellationToken);
        public Task UpdateRemediationActionAsync(string planId, PlanAction action, CancellationToken cancellationToken = default) =>
            inner.UpdateRemediationActionAsync(planId, action, cancellationToken);
        public Task RunInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default) =>
            inner.RunInTransactionAsync(action, cancellationToken);
        public Task<string?> CreateBackupAsync(string reason = "manual", int retentionCount = 10, CancellationToken cancellationToken = default) =>
            inner.CreateBackupAsync(reason, retentionCount, cancellationToken);
    }
}
