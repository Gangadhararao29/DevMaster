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
}
