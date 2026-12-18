using DevMaster.Core.Common;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace DevMaster.Infrastructure.Tests;

public sealed class DevMasterSqliteStoreTests
{
    [Fact]
    public async Task StorePersistsProjectGraphWithRevisionConflictsAndCascadeDeletes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-db-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var paths = new AppPaths(tempDir);
            using var store = new DevMasterSqliteStore(paths);
            Assert.Equal(1, store.GetSchemaVersion());

            var created = await store.CreateProjectAsync(new ProjectRecord
            {
                Name = "OrderSystem",
                Description = "E-commerce platform",
                RootPath = @"C:\Code\OrderSystem",
                Tags = ["dotnet", "react"],
                Repositories =
                [
                    new RepositoryRecord
                    {
                        Name = "OrderApi",
                        Type = "api",
                        LocalPath = @"C:\Code\OrderSystem\OrderApi",
                        Ide = "visualStudio",
                        Commands =
                        [
                            new CommandRecord
                            {
                                Label = "Run API",
                                Executable = "dotnet",
                                Arguments = ["run"],
                                WorkingDirectory = @"C:\Code\OrderSystem\OrderApi"
                            }
                        ]
                    }
                ],
                Folders =
                [
                    new ProjectFolderRecord
                    {
                        Name = "Docs",
                        LocalPath = @"C:\Code\OrderSystem\Docs",
                        Kind = "docs"
                    }
                ],
                Environments =
                [
                    new EnvironmentRecord
                    {
                        Name = "PROD",
                        Order = 1,
                        IsProduction = true,
                        Resources =
                        [
                            new ResourceRecord
                            {
                                Kind = "sql",
                                Label = "OrdersDb",
                                Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                                {
                                    ["server"] = "PRODSQL01",
                                    ["database"] = "Orders"
                                }
                            }
                        ]
                    }
                ]
            });

            var loaded = await store.GetProjectAsync(created.Id);
            Assert.NotNull(loaded);
            Assert.Single(loaded!.Repositories);
            Assert.Single(loaded.Repositories[0].Commands);
            Assert.Single(loaded.Folders);
            Assert.Single(loaded.Environments);
            Assert.Single(loaded.Environments[0].Resources);

            // Optimistic concurrency conflict check
            await Assert.ThrowsAsync<DomainConflictException>(() =>
                store.UpdateProjectAsync(loaded, expectedRevision: 99));

            loaded.Description = "Updated platform";
            var updated = await store.UpdateProjectAsync(loaded, expectedRevision: 1);
            Assert.Equal(2, updated.Revision);
            Assert.Equal("Updated platform", (await store.GetProjectAsync(created.Id))!.Description);

            await store.DeleteProjectAsync(created.Id, expectedRevision: 2);
            Assert.Empty(await store.ListProjectsAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LegacyMigrationImportsDevCompassAndDevDoctorWithoutTouchingOriginals()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"devmaster-mig-{Guid.NewGuid():N}");
        var devCompassDir = Path.Combine(tempRoot, "DevCompass");
        var legacyDoctorDb = Path.Combine(tempRoot, "legacy-doctor.db");
        var targetDir = Path.Combine(tempRoot, "DevMaster");
        Directory.CreateDirectory(devCompassDir);
        Directory.CreateDirectory(targetDir);

        try
        {
            var dcConfig = """
                {
                  "schemaVersion": 1,
                  "revision": 3,
                  "applications": [
                    {
                      "id": "11111111-1111-1111-1111-111111111111",
                      "name": "PortalApp",
                      "rootPath": "C:\\Repos\\Portal",
                      "repositories": [
                        {
                          "id": "22222222-2222-2222-2222-222222222222",
                          "name": "UI",
                          "localPath": "C:\\Repos\\Portal\\UI",
                          "ide": "vsCode"
                        }
                      ],
                      "environments": []
                    }
                  ]
                }
                """;
            var dcState = """
                {
                  "favourites": ["11111111-1111-1111-1111-111111111111"],
                  "toolPaths": { "node": "C:\\Program Files\\nodejs\\node.exe" },
                  "localRepositoryPathOverrides": { "22222222-2222-2222-2222-222222222222": "C:\\Repos\\Portal\\UI" },
                  "commandApprovals": { "cmd:old": "deadbeef" }
                }
                """;
            await File.WriteAllTextAsync(Path.Combine(devCompassDir, "config.json"), dcConfig);
            await File.WriteAllTextAsync(Path.Combine(devCompassDir, "state.json"), dcState);

            // Create minimal legacy Dev Doctor SQLite DB
            using (var legacyConn = new SqliteConnection($"Data Source={legacyDoctorDb}"))
            {
                legacyConn.Open();
                using var cmd = legacyConn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE scan_history (id TEXT PRIMARY KEY, scanned_at TEXT NOT NULL, kind TEXT NOT NULL, project_path TEXT, project_name TEXT, ready INTEGER, summary TEXT NOT NULL, payload_json TEXT NOT NULL);
                    CREATE TABLE installation_history (id TEXT PRIMARY KEY, executed_at TEXT NOT NULL, plan_id TEXT NOT NULL, action_id TEXT NOT NULL, tool_id TEXT NOT NULL, package_id TEXT NOT NULL, target_version TEXT NOT NULL, status TEXT NOT NULL, summary TEXT NOT NULL, logs_json TEXT NOT NULL);
                    CREATE TABLE custom_profiles (id TEXT PRIMARY KEY, name TEXT NOT NULL, description TEXT NOT NULL, payload_json TEXT NOT NULL, updated_at TEXT NOT NULL);
                    INSERT INTO scan_history VALUES ('scan-1', '2026-12-01T00:00:00Z', 'machine-scan', NULL, NULL, 1, '8/8 ready', '{}');
                    INSERT INTO installation_history VALUES ('inst-1', '2026-12-01T00:01:00Z', 'plan-1', 'act-1', 'git', 'Git.Git', '2.47.1', 'verified', 'Installed', '[]');
                    INSERT INTO custom_profiles VALUES ('custom-go', 'Go Dev', 'Go tools', '{"id":"custom-go","name":"Go Dev","description":"Go tools","isBuiltIn":false,"rules":[{"toolId":"git","required":true,"compatibleRange":">=2.40.0","recommendedVersion":"2.47.1"}]}', '2026-12-01T00:00:00Z');
                    """;
                cmd.ExecuteNonQuery();
            }

            using var store = new DevMasterSqliteStore(new AppPaths(targetDir));
            var migrationService = new LegacyMigrationService(store);

            var dcReport = await migrationService.ImportFromDevCompassDirectoryAsync(devCompassDir);
            Assert.True(dcReport.Succeeded);
            Assert.Equal(1, dcReport.ProjectsImported);
            Assert.Equal(1, dcReport.ToolOverridesImported);
            Assert.Equal(1, dcReport.RepoOverridesImported);
            Assert.Contains(dcReport.Warnings, w => w.Contains("command approval", StringComparison.OrdinalIgnoreCase));

            var toolOverrides = await store.GetToolPathOverridesAsync();
            Assert.Equal(@"C:\Program Files\nodejs\node.exe", toolOverrides["nodejs"]);
            Assert.Null(await store.GetCommandApprovalAsync("cmd:old"));

            var ddReport = await migrationService.ImportFromDevDoctorDatabaseAsync(legacyDoctorDb);
            Assert.True(ddReport.Succeeded);
            Assert.Equal(1, ddReport.HistoryEntriesImported);
            Assert.Equal(1, ddReport.InstallationsImported);
            Assert.Equal(1, ddReport.ProfilesImported);

            Assert.Single(await store.ListScanHistoryAsync());
            Assert.Single(await store.ListInstallationHistoryAsync());
            Assert.Single(await store.ListCustomProfilesAsync());

            // Original files untouched
            Assert.Equal(dcConfig, await File.ReadAllTextAsync(Path.Combine(devCompassDir, "config.json")));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
