using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Infrastructure.Dependencies;
using DevMaster.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace DevMaster.Infrastructure.Tests;

public sealed class Phase2RealDataAndDoctorTests
{
    private sealed class StubMetadataService : IPackageMetadataService
    {
        public Task<PackageMetadata> GetMetadataAsync(Ecosystem ecosystem, string packageName, bool offline, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new PackageMetadata(
                ecosystem,
                packageName,
                null,
                null,
                [],
                null,
                null,
                MetadataSource.Unavailable,
                false,
                null,
                "Simulated unavailable metadata"));
        }
    }

    [Fact]
    public async Task ProjectDependencyAnalyzer_ReportsTruncationAndUnavailableMetadata()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devmaster-p2-trunc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var depsObj = string.Join(",\n", Enumerable.Range(1, 85).Select(i => $"\"pkg-{i}\": \"^1.0.0\""));
            await File.WriteAllTextAsync(Path.Combine(tempDir, "package.json"), $$"""
                {
                  "name": "large-app",
                  "dependencies": {
                    {{depsObj}}
                  }
                }
                """);

            using var store = new DevMasterSqliteStore(":memory:");
            var analyzer = new ProjectDependencyAnalyzer(new StubMetadataService(), store);
            var report = await analyzer.AnalyzeAsync(tempDir, offline: false);

            Assert.Contains(report.Warnings, w => w.Contains("truncated to the first 80 of 85", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(report.Warnings, w => w.Contains("metadata was unavailable", StringComparison.OrdinalIgnoreCase));
            Assert.NotEqual(VulnerabilityAuditStatus.Clean, report.AuditStatus);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
