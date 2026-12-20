using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Core.Tests;

public sealed class PathGuardAndValidatorTests
{
    [Fact]
    public void PathGuardEnforcesRootContainmentAndRejectsTraversals()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"devmaster-pg-{Guid.NewGuid():N}");
        var childDir = Path.Combine(tempRoot, "api");
        Directory.CreateDirectory(childDir);

        try
        {
            Assert.True(PathGuard.TryResolveInsideRoot(tempRoot, "api", out var resolvedRel, out _));
            Assert.Equal(PathGuard.TrimTrailingSeparators(Path.GetFullPath(childDir)), resolvedRel);

            Assert.True(PathGuard.TryResolveInsideRoot(tempRoot, childDir, out var resolvedAbs, out _));
            Assert.Equal(resolvedRel, resolvedAbs);

            Assert.False(PathGuard.TryResolveInsideRoot(tempRoot, "..\\outside", out _, out var err1));
            Assert.Contains("escapes", err1, StringComparison.OrdinalIgnoreCase);

            Assert.False(PathGuard.TryResolveInsideRoot(tempRoot, "\\root-relative", out _, out var err2));
            Assert.Contains("partial rooted", err2, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void ProjectValidatorRejectsSecretsAndSanitizesExports()
    {
        var project = new ProjectRecord
        {
            Name = "Billing",
            RootPath = @"C:\Repos\Billing",
            Repositories =
            [
                new RepositoryRecord
                {
                    Name = "Core",
                    LocalPath = @"C:\Repos\Billing\Core",
                    GitHubUrl = "https://user:ghp_12345678901234567890@github.com/org/core.git"
                }
            ],
            Environments =
            [
                new EnvironmentRecord
                {
                    Name = "PROD",
                    IsProduction = true,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Kind = "sql",
                            Label = "MainDb",
                            Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["server"] = "PRODSQL01",
                                ["apiKey"] = "should-not-pass",
                                ["conn"] = "Server=db;Password=secret123;"
                            }
                        }
                    ]
                }
            ]
        };

        var errors = ProjectValidator.NormalizeAndValidateProject(project, requireRootPath: true);
        Assert.Contains(errors, e => e.Contains("embedded credentials", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Contains("secret field 'apiKey'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Contains("connection string credentials", StringComparison.OrdinalIgnoreCase));

        var sanitized = ProjectValidator.SanitizeProjectForExport(project);
        Assert.DoesNotContain("ghp_", sanitized.Repositories[0].GitHubUrl);
        Assert.False(sanitized.Environments[0].Resources[0].Fields.ContainsKey("apiKey"));
        Assert.False(sanitized.Environments[0].Resources[0].Fields.ContainsKey("conn"));
        Assert.Equal("PRODSQL01", sanitized.Environments[0].Resources[0].Fields["server"]);
    }

    [Fact]
    public void ProjectValidatorAcceptsDatabaseFolderKind()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"devmaster-db-{Guid.NewGuid():N}");
        var databaseDir = Path.Combine(tempRoot, "Database");
        Directory.CreateDirectory(databaseDir);

        try
        {
            var project = new ProjectRecord
            {
                Name = "Database Workspace",
                RootPath = tempRoot,
                Folders =
                [
                    new ProjectFolderRecord
                    {
                        Name = "Database",
                        LocalPath = databaseDir,
                        Kind = "database"
                    }
                ]
            };

            var errors = ProjectValidator.NormalizeAndValidateProject(project, requireRootPath: true);

            Assert.Empty(errors);
            Assert.Equal("database", project.Folders[0].Kind);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

}
