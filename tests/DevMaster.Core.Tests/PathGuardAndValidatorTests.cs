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
    public void PrototypeImporterConvertsAppsJsonAndSkipsSecrets()
    {
        const string json = """
            {
              "apps": [
                {
                  "name": "sample-app",
                  "repos": {
                    "frontend": "C:\\src\\sample-ui",
                    "backend": "C:\\src\\sample-api"
                  },
                  "environments": {
                    "prod": {
                      "url": "https://prod.example.com",
                      "iisServer": "PRODWEB01",
                      "sqlServer": "PRODSQL01",
                      "database": "SampleDb",
                      "apiToken": "secret"
                    }
                  }
                }
              ]
            }
            """;

        var ok = PrototypeImporter.TryConvertPrototypeAppsJson(json, out var config, out var warnings, out var errors);
        Assert.True(ok);
        Assert.Empty(errors);
        Assert.NotNull(config);
        Assert.Single(config!.Applications);
        Assert.Equal(2, config.Applications[0].Repositories.Count);
        Assert.Single(config.Applications[0].Environments);
        Assert.True(config.Applications[0].Environments[0].IsProduction);
        Assert.Contains(warnings, w => w.Contains("apiToken", StringComparison.OrdinalIgnoreCase));
    }
}
