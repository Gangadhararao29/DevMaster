using DevMaster.Core.Common;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;

namespace DevMaster.Application.Projects;

/// <summary>
/// Creates a safe local Sample Project so first-time users can explore DevMaster immediately.
/// </summary>
public sealed class SampleProjectService : ISampleProjectService
{
    private readonly IDevMasterStore _store;
    private readonly AppPaths _paths;

    public SampleProjectService(IDevMasterStore store, AppPaths paths)
    {
        _store = store;
        _paths = paths;
    }

    public async Task<SampleProjectCreateResult> CreateSampleProjectAsync(
        string? targetRootDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var baseDir = string.IsNullOrWhiteSpace(targetRootDirectory)
            ? Path.Combine(_paths.DataDirectory, "Samples", "OrdersSample")
            : Path.GetFullPath(targetRootDirectory);

        var uiRepoDir = Path.Combine(baseDir, "orders-ui");
        var apiRepoDir = Path.Combine(baseDir, "orders-api");
        var docsDir = Path.Combine(baseDir, "docs");

        Directory.CreateDirectory(uiRepoDir);
        Directory.CreateDirectory(apiRepoDir);
        Directory.CreateDirectory(docsDir);

        await File.WriteAllTextAsync(Path.Combine(uiRepoDir, "README.md"), """
            # Orders Web UI (Sample)

            Frontend Vue/TypeScript workspace sample created by DevMaster.

            ## Commands
            - `npm run dev` — Start local dev server
            - `npm run build` — Production build
            """, cancellationToken).ConfigureAwait(false);

        await File.WriteAllTextAsync(Path.Combine(uiRepoDir, "package.json"), """
            {
              "name": "orders-ui-sample",
              "version": "1.0.0",
              "private": true,
              "scripts": {
                "dev": "node -e \"console.log('Sample Orders UI listening on http://localhost:5173')\"",
                "build": "node -e \"console.log('Sample Orders UI build complete')\""
              }
            }
            """, cancellationToken).ConfigureAwait(false);

        await File.WriteAllTextAsync(Path.Combine(apiRepoDir, "README.md"), """
            # Orders API (Sample)

            .NET Web API sample repository created by DevMaster.
            """, cancellationToken).ConfigureAwait(false);

        await File.WriteAllTextAsync(Path.Combine(apiRepoDir, "OrdersApi.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """, cancellationToken).ConfigureAwait(false);

        await File.WriteAllTextAsync(Path.Combine(apiRepoDir, "Program.cs"), """
            Console.WriteLine("Sample Orders API placeholder.");
            """, cancellationToken).ConfigureAwait(false);

        await File.WriteAllTextAsync(Path.Combine(docsDir, "architecture.md"), """
            # Orders Sample Architecture
            Local DEV, QA, and PROD sample configuration.
            """, cancellationToken).ConfigureAwait(false);

        var id = $"orders-sample-{Guid.NewGuid():N}"[..20];
        var project = new ProjectRecord
        {
            Id = id,
            Name = "Orders Portal (Sample)",
            Description = "Interactive DevMaster sample workspace demonstrating multiple repositories, DEV/QA/PROD environments, and runnable scripts.",
            Tags = ["sample", ".net", "frontend"],
            Notes = "Created via DevMaster Sample Project generator. Safe to edit or delete anytime.",
            RootPath = baseDir,
            IsFavourite = true,
            LastOpenedAtUtc = DateTimeOffset.UtcNow,
            Repositories =
            [
                new RepositoryRecord
                {
                    Id = $"{id}-ui",
                    Name = "orders-ui",
                    Type = "ui",
                    GitHubUrl = "https://github.com/example/orders-ui",
                    DefaultBranch = "main",
                    LocalPath = uiRepoDir,
                    Ide = "vsCode",
                    Commands =
                    [
                        new CommandRecord
                        {
                            Id = $"{id}-ui-dev",
                            Label = "Start UI Dev Script",
                            Executable = "npm",
                            Arguments = ["run", "dev"],
                            WorkingDirectory = uiRepoDir
                        }
                    ]
                },
                new RepositoryRecord
                {
                    Id = $"{id}-api",
                    Name = "orders-api",
                    Type = "api",
                    GitHubUrl = "https://github.com/example/orders-api",
                    DefaultBranch = "main",
                    LocalPath = apiRepoDir,
                    Ide = "visualStudio",
                    Commands = []
                }
            ],
            Folders =
            [
                new ProjectFolderRecord
                {
                    Id = $"{id}-docs",
                    Name = "Architecture Docs",
                    LocalPath = docsDir,
                    Kind = "docs",
                    Notes = "Sample documentation directory"
                }
            ],
            Environments =
            [
                new EnvironmentRecord
                {
                    Id = $"{id}-dev",
                    Name = "DEV",
                    Order = 0,
                    IsProduction = false,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Id = $"{id}-dev-web",
                            Kind = "url",
                            Label = "Local Orders UI",
                            Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["url"] = "https://localhost:5173"
                            },
                            Notes = "Local sample endpoint"
                        },
                        new ResourceRecord
                        {
                            Id = $"{id}-dev-sql",
                            Kind = "sql",
                            Label = "Orders Dev SQL",
                            Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["server"] = "localhost\\SQLEXPRESS",
                                ["database"] = "OrdersDev"
                            },
                            Notes = "Integrated Windows Auth"
                        }
                    ]
                },
                new EnvironmentRecord
                {
                    Id = $"{id}-qa",
                    Name = "QA",
                    Order = 1,
                    IsProduction = false,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Id = $"{id}-qa-web",
                            Kind = "url",
                            Label = "QA Portal",
                            Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["url"] = "https://qa.orders.example.internal"
                            }
                        }
                    ]
                },
                new EnvironmentRecord
                {
                    Id = $"{id}-prod",
                    Name = "PROD",
                    Order = 2,
                    IsProduction = true,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Id = $"{id}-prod-web",
                            Kind = "url",
                            Label = "Production Orders Portal",
                            Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["url"] = "https://orders.example.com"
                            },
                            Notes = "Protected by DevMaster production confirmation prompt"
                        }
                    ]
                }
            ]
        };

        var created = await _store.CreateProjectAsync(project, cancellationToken).ConfigureAwait(false);
        return new SampleProjectCreateResult(created, true, $"Created sample workspace '{created.Name}' at '{baseDir}'.");
    }
}
