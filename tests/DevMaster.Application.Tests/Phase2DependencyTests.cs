using DevMaster.Application.Dependencies;
using DevMaster.Core.Models;

namespace DevMaster.Application.Tests;

public sealed class Phase2DependencyTests
{
    [Fact]
    public async Task ManifestDependencyParser_MultiCsproj_Cpm_DirectoryBuildProps_And_ProjectReference()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-p2-dotnet-{Guid.NewGuid():N}");
        var apiDir = Path.Combine(tempDir, "src", "Api");
        var coreDir = Path.Combine(tempDir, "src", "Core");
        Directory.CreateDirectory(apiDir);
        Directory.CreateDirectory(coreDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempDir, "Directory.Build.props"), """
                <Project>
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);

            await File.WriteAllTextAsync(Path.Combine(tempDir, "Directory.Packages.props"), """
                <Project>
                  <ItemGroup>
                    <PackageVersion Include="Serilog" Version="4.3.0" />
                  </ItemGroup>
                </Project>
                """);

            await File.WriteAllTextAsync(Path.Combine(coreDir, "Core.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <PackageReference Include="Serilog" />
                  </ItemGroup>
                </Project>
                """);

            await File.WriteAllTextAsync(Path.Combine(apiDir, "Api.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <ItemGroup>
                    <ProjectReference Include="..\Core\Core.csproj" />
                    <ProjectReference Include="..\Missing\Missing.csproj" />
                    <PackageReference Include="Microsoft.Data.Sqlite" Version="10.0.0" />
                  </ItemGroup>
                </Project>
                """);

            await File.WriteAllTextAsync(Path.Combine(apiDir, "packages.lock.json"), """
                {
                  "version": 1,
                  "dependencies": {
                    "net10.0": {
                      "Core": { "type": "Project" },
                      "Microsoft.Data.Sqlite": { "type": "Direct", "resolved": "10.0.0" },
                      "SQLitePCLRaw.core": { "type": "Transitive", "resolved": "2.1.10" }
                    }
                  }
                }
                """);

            var parser = new ManifestDependencyParser();
            var ctx = await parser.ParseAsync(tempDir);

            Assert.Contains("net10.0", ctx.DotnetTargetFrameworks);
            Assert.Equal(2, ctx.DotnetAuditTargets.Count);
            Assert.Contains(ctx.ManifestDependencies, d => d.Name == "Serilog" && d.CentrallyManaged && d.DeclaredVersion == "4.3.0");
            Assert.Contains(ctx.ManifestDependencies, d => d.Name == "Microsoft.Data.Sqlite" && d.DeclaredVersion == "10.0.0");
            Assert.DoesNotContain(ctx.LockfileEntries, l => l.Name == "Core");
            Assert.Contains(ctx.LockfileEntries, l => l.Name == "SQLitePCLRaw.core" && l.Classification == DependencyClassification.Transitive);
            Assert.Contains(ctx.Warnings, w => w.Contains("Missing.csproj", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void BuildInventory_FlagsInconsistentLockfile_And_DoesNotRecommendPrereleaseAsStable()
    {
        var context = new ProjectDependencyContext(
            ProjectPath: "C:\\Repo",
            ProjectName: "Repo",
            PackageManagers: [PackageManagerKind.Npm],
            DetectedManifests: ["package.json"],
            DetectedLockfiles: ["package-lock.json"],
            MissingLockfiles: [],
            NodeEngineConstraint: ">=20",
            NodeEngineConstraintsByDir: new Dictionary<string, string>(),
            DotnetTargetFrameworks: [],
            ManifestDependencies:
            [
                new ParsedManifestDependency(Ecosystem.NodeJs, PackageManagerKind.Npm, "axios", "^1.7.0", DependencyScope.Production, "package.json"),
                new ParsedManifestDependency(Ecosystem.NodeJs, PackageManagerKind.Npm, "vite", "^6.0.0", DependencyScope.Development, "package.json")
            ],
            LockfileEntries:
            [
                new ParsedLockfileEntry(Ecosystem.NodeJs, "axios", "0.21.4", DependencyClassification.Direct, DependencyScope.Production, "package-lock.json", PackageManagerKind.Npm)
            ],
            NodeAuditScopes: [new NodeAuditScope("", PackageManagerKind.Npm, true, "package-lock.json")],
            DotnetAuditTargets: [],
            Warnings: []);

        var meta = new Dictionary<string, PackageMetadata>(StringComparer.OrdinalIgnoreCase)
        {
            ["NodeJs:axios"] = new PackageMetadata(Ecosystem.NodeJs, "axios", "1.7.9", "2.0.0-alpha.1", ["0.21.4", "1.7.9", "2.0.0-alpha.1"], null, null, MetadataSource.Live, false, "2026-12-18T00:00:00Z"),
            ["NodeJs:vite"] = new PackageMetadata(Ecosystem.NodeJs, "vite", "6.0.5", "7.0.0-beta.1", ["6.0.5", "7.0.0-beta.1"], null, null, MetadataSource.Live, false, "2026-12-18T00:00:00Z")
        };

        var inventory = DependencyInventoryAndRecommendationEngine.BuildInventory(context, meta);

        var axios = inventory.Single(d => d.Name == "axios");
        Assert.True(axios.IsStale);
        Assert.Contains("does not satisfy declared range", axios.CompatibilityReason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("1.7.9", axios.LatestCompatibleVersion);
        Assert.Equal("2.0.0-alpha.1", axios.LatestPrereleaseVersion);

        var vite = inventory.Single(d => d.Name == "vite");
        Assert.True(vite.IsStale);
        Assert.Contains("Lockfile is missing", vite.CompatibilityReason, StringComparison.OrdinalIgnoreCase);

        var recs = DependencyInventoryAndRecommendationEngine.GenerateRecommendations(context, inventory, []);
        Assert.DoesNotContain(recs, r => r.RecommendedVersion is not null && r.RecommendedVersion.Contains("alpha", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(recs, r => r.RecommendedVersion is not null && r.RecommendedVersion.Contains("beta", StringComparison.OrdinalIgnoreCase));
    }
}
