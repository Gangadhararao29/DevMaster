using System.Text.Json;
using DevMaster.Application.Analysis;
using DevMaster.Application.Export;
using DevMaster.Application.History;
using DevMaster.Application.Planning;
using DevMaster.Application.Profiles;
using DevMaster.Core.Common;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Dependencies;
using DevMaster.Infrastructure.Detection;
using DevMaster.Infrastructure.Feeds;
using DevMaster.Infrastructure.FileSystem;
using DevMaster.Infrastructure.Health;
using DevMaster.Infrastructure.Persistence;
using DevMaster.Infrastructure.WinGet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DevMaster.Cli;

public static class CliRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static ServiceProvider BuildServiceProvider(AppPaths? pathsOverride = null)
    {
        var paths = pathsOverride ?? new AppPaths();
        paths.EnsureCreated();

        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton(paths);
        services.AddSingleton<IDevMasterStore, DevMasterSqliteStore>();

        services.AddSingleton<IToolCatalogue, ToolCatalogue>();
        services.AddSingleton<IVersionFeedService, VersionFeedService>();
        services.AddSingleton<IEnvironmentHealthService, EnvironmentHealthService>();
        services.AddSingleton<IToolScanner, ToolScanner>();
        services.AddSingleton<IProjectAnalyzer, ProjectAnalyzer>();
        services.AddSingleton<IPackageMetadataService, PackageMetadataService>();
        services.AddSingleton<IManifestDependencyParser, DevMaster.Application.Dependencies.ManifestDependencyParser>();
        services.AddSingleton<ISecurityAuditService, SecurityAuditService>();
        services.AddSingleton<IProjectDependencyAnalyzer, ProjectDependencyAnalyzer>();
        services.AddSingleton<IDependencyExecutionService, DependencyExecutionService>();
        services.AddSingleton<IPlanGenerator, PlanGenerator>();
        services.AddSingleton<IWinGetActionExecutor, WinGetActionExecutor>();
        services.AddSingleton<IDevelopmentProfileService, DevelopmentProfileService>();
        services.AddSingleton<IManifestExporter, ManifestExporter>();
        services.AddSingleton<IScanComparisonService, ScanComparisonService>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }

    public static string FormatHelp() => """
        DevMaster CLI

        Usage:
          DevMaster.Cli scan [--json] [--offline] [--strict]
              Scan installed SDKs, tools, PATH health, and release feeds
          DevMaster.Cli check <folder> [--json] [--deps] [--offline]
              Check machine against project manifests (and dependencies with --deps)
          DevMaster.Cli deps <folder> [--json] [--offline]
              Analyze project package manifests, lockfiles, compatibility, and advisories
          DevMaster.Cli profile list [--json]
              List built-in and saved development profiles
          DevMaster.Cli profile check <id-or-name> [--json] [--offline]
              Validate machine tools against a development profile
          DevMaster.Cli report export [--format json|markdown|winget|manifest] [--out <file>] [--project <folder>] [--deps] [--profile <id>] [--offline]
              Export diagnostic reports, WinGet DSC YAML, or team manifests
        """;

    public static async Task<int> ExecuteAsync(
        string[] args,
        IServiceProvider services,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            await stdout.WriteLineAsync(FormatHelp()).ConfigureAwait(false);
            return 0;
        }

        var command = args[0].Trim().ToLowerInvariant();
        var jsonFlag = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var offlineFlag = args.Contains("--offline", StringComparer.OrdinalIgnoreCase);
        var strictFlag = args.Contains("--strict", StringComparer.OrdinalIgnoreCase);
        var depsFlag = args.Contains("--deps", StringComparer.OrdinalIgnoreCase);

        try
        {
            return command switch
            {
                "scan" => await RunScanAsync(services, jsonFlag, offlineFlag, strictFlag, stdout, cancellationToken).ConfigureAwait(false),
                "check" => await RunCheckAsync(GetPositional(args, 1) ?? ".", services, jsonFlag, depsFlag, offlineFlag, stdout, cancellationToken).ConfigureAwait(false),
                "deps" => await RunDepsAsync(GetPositional(args, 1) ?? ".", services, jsonFlag, offlineFlag, stdout, cancellationToken).ConfigureAwait(false),
                "profile" => await RunProfileAsync(args, services, jsonFlag, offlineFlag, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "report" => await RunReportAsync(args, services, depsFlag, offlineFlag, stdout, stderr, cancellationToken).ConfigureAwait(false),
                _ => await UnknownCommandAsync(command, stderr).ConfigureAwait(false)
            };
        }
        catch (DomainValidationException ex)
        {
            await stderr.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 1;
        }
        catch (Exception ex)
        {
            await stderr.WriteLineAsync($"Error: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task<int> RunScanAsync(
        IServiceProvider services,
        bool json,
        bool offline,
        bool strict,
        TextWriter stdout,
        CancellationToken ct)
    {
        var scanner = services.GetRequiredService<IToolScanner>();
        var store = services.GetRequiredService<IDevMasterStore>();
        var bundle = await scanner.ScanAllAsync(forceRefresh: true, offline: offline, cancellationToken: ct).ConfigureAwait(false);

        await store.InsertScanHistoryAsync(new ScanHistoryEntry(
            Id: $"cli-scan-{Guid.NewGuid():N}"[..16],
            ScannedAt: bundle.ScannedAt,
            Kind: "system-scan",
            ProjectPath: null,
            ProjectName: Environment.MachineName,
            Ready: bundle.Health.OverallStatus == HealthState.Healthy,
            Summary: bundle.Health.Summary,
            PayloadJson: JsonSerializer.Serialize(bundle, JsonOptions)), ct).ConfigureAwait(false);

        if (json)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(bundle, JsonOptions)).ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync($"Workstation Health: {bundle.Health.OverallStatus} — {bundle.Health.Summary}").ConfigureAwait(false);
            foreach (var tool in bundle.Tools)
            {
                await stdout.WriteLineAsync($"  {tool.ToolId,-10} {tool.Status,-10} {tool.ActiveVersion ?? "-",-14} {tool.ActivePath ?? "-"}").ConfigureAwait(false);
            }
        }

        return strict && bundle.Health.OverallStatus != HealthState.Healthy ? 2 : 0;
    }

    private static async Task<int> RunCheckAsync(
        string folder,
        IServiceProvider services,
        bool json,
        bool includeDeps,
        bool offline,
        TextWriter stdout,
        CancellationToken ct)
    {
        var scanner = services.GetRequiredService<IToolScanner>();
        var analyzer = services.GetRequiredService<IProjectAnalyzer>();
        var depAnalyzer = services.GetRequiredService<IProjectDependencyAnalyzer>();
        var store = services.GetRequiredService<IDevMasterStore>();

        var bundle = await scanner.ScanAllAsync(forceRefresh: false, offline: offline, cancellationToken: ct).ConfigureAwait(false);
        var analysis = await analyzer.AnalyzeAsync(folder, bundle.Tools, ct).ConfigureAwait(false);

        await store.InsertScanHistoryAsync(new ScanHistoryEntry(
            Id: $"cli-chk-{Guid.NewGuid():N}"[..16],
            ScannedAt: analysis.AnalyzedAt,
            Kind: "project-check",
            ProjectPath: analysis.ProjectPath,
            ProjectName: analysis.ProjectName,
            Ready: analysis.Ready,
            Summary: $"{analysis.Checks.Count(c => c.Status == RequirementStatus.Satisfied)}/{analysis.Checks.Count} satisfied",
            PayloadJson: JsonSerializer.Serialize(analysis, JsonOptions)), ct).ConfigureAwait(false);

        DependencyAnalysisReport? depsReport = includeDeps
            ? await depAnalyzer.AnalyzeAsync(folder, offline, ct).ConfigureAwait(false)
            : null;

        if (json)
        {
            var combined = new { analysis, dependencies = depsReport };
            await stdout.WriteLineAsync(JsonSerializer.Serialize(combined, JsonOptions)).ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync($"Project: {analysis.ProjectName} ({(analysis.Ready ? "READY" : "ISSUES FOUND")})").ConfigureAwait(false);
            foreach (var c in analysis.Checks)
            {
                await stdout.WriteLineAsync($"  [{c.Status}] {c.Requirement.DisplayName} ({c.Requirement.RequiredExpression}): {c.Summary}").ConfigureAwait(false);
            }
            if (depsReport is not null)
            {
                await stdout.WriteLineAsync($"Dependencies: {depsReport.Summary.Total} total, {depsReport.Summary.Outdated} outdated, {depsReport.Summary.VulnerabilitiesTotal} advisories.").ConfigureAwait(false);
            }
        }

        return analysis.Ready ? 0 : 2;
    }

    private static async Task<int> RunDepsAsync(
        string folder,
        IServiceProvider services,
        bool json,
        bool offline,
        TextWriter stdout,
        CancellationToken ct)
    {
        var depAnalyzer = services.GetRequiredService<IProjectDependencyAnalyzer>();
        var report = await depAnalyzer.AnalyzeAsync(folder, offline, ct).ConfigureAwait(false);

        if (json)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(report, JsonOptions)).ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync($"Dependencies for {report.ProjectName}: {report.Summary.Total} total ({report.Summary.Direct} direct, {report.Summary.Transitive} transitive)").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Outdated: {report.Summary.Outdated} | Audit: {report.AuditStatus} — {report.AuditSummary}").ConfigureAwait(false);
        }

        return report.Summary.CriticalOrHighVulnerabilities > 0 ? 2 : 0;
    }

    private static async Task<int> RunProfileAsync(
        string[] args,
        IServiceProvider services,
        bool json,
        bool offline,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var profileService = services.GetRequiredService<IDevelopmentProfileService>();
        var sub = args.Length > 1 ? args[1].ToLowerInvariant() : "list";
        var allProfiles = await profileService.ListAllProfilesAsync(ct).ConfigureAwait(false);

        if (sub == "list")
        {
            if (json)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(allProfiles, JsonOptions)).ConfigureAwait(false);
            }
            else
            {
                foreach (var p in allProfiles)
                {
                    await stdout.WriteLineAsync($"  {p.Id,-24} {(p.IsBuiltIn ? "[Built-In]" : "[Custom]  ")} {p.Name} — {p.Description}").ConfigureAwait(false);
                }
            }
            return 0;
        }

        if (sub == "check")
        {
            var selector = GetPositional(args, 2);
            if (string.IsNullOrWhiteSpace(selector))
            {
                await stderr.WriteLineAsync("Missing profile identifier. Usage: DevMaster.Cli profile check <id-or-name> [--json]").ConfigureAwait(false);
                return 1;
            }

            var profile = allProfiles.FirstOrDefault(p =>
                p.Id.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
                p.Name.Equals(selector, StringComparison.OrdinalIgnoreCase));

            if (profile is null)
            {
                await stderr.WriteLineAsync($"Profile '{selector}' was not found.").ConfigureAwait(false);
                return 1;
            }

            var scanner = services.GetRequiredService<IToolScanner>();
            var bundle = await scanner.ScanAllAsync(forceRefresh: false, offline: offline, cancellationToken: ct).ConfigureAwait(false);
            var report = profileService.ValidateProfile(profile, bundle.Tools);

            if (json)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(report, JsonOptions)).ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync($"Profile '{profile.Name}': {(report.Ready ? "READY" : "NOT READY")} ({report.RequiredSatisfied}/{report.RequiredTotal} required)").ConfigureAwait(false);
                foreach (var c in report.Checks)
                {
                    await stdout.WriteLineAsync($"  [{c.Status}] {c.DisplayName}: {c.Summary}").ConfigureAwait(false);
                }
            }
            return report.Ready ? 0 : 2;
        }

        await stderr.WriteLineAsync($"Unknown profile subcommand '{sub}'. Use 'list' or 'check'.").ConfigureAwait(false);
        return 1;
    }

    private static async Task<int> RunReportAsync(
        string[] args,
        IServiceProvider services,
        bool includeDeps,
        bool offline,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var sub = args.Length > 1 ? args[1].ToLowerInvariant() : "export";
        if (sub != "export")
        {
            await stderr.WriteLineAsync($"Unknown report subcommand '{sub}'. Use 'export'.").ConfigureAwait(false);
            return 1;
        }

        var fmtStr = (ReadOptionValue(args, "--format") ?? "json").ToLowerInvariant();
        if (!Enum.TryParse<ExportFormat>(fmtStr switch
        {
            "winget" => "WingetDsc",
            "manifest" => "TeamManifest",
            _ => fmtStr
        }, ignoreCase: true, out var format))
        {
            await stderr.WriteLineAsync($"Unsupported format '{fmtStr}'. Expected json, markdown, winget, or manifest.").ConfigureAwait(false);
            return 1;
        }

        var scanner = services.GetRequiredService<IToolScanner>();
        var exporter = services.GetRequiredService<IManifestExporter>();
        var analyzer = services.GetRequiredService<IProjectAnalyzer>();
        var depAnalyzer = services.GetRequiredService<IProjectDependencyAnalyzer>();
        var profileService = services.GetRequiredService<IDevelopmentProfileService>();

        var bundle = await scanner.ScanAllAsync(forceRefresh: false, offline: offline, cancellationToken: ct).ConfigureAwait(false);

        var projectFolder = ReadOptionValue(args, "--project");
        ProjectAnalysisReport? projectReport = null;
        DependencyAnalysisReport? depsReport = null;
        if (!string.IsNullOrWhiteSpace(projectFolder))
        {
            projectReport = await analyzer.AnalyzeAsync(projectFolder, bundle.Tools, ct).ConfigureAwait(false);
            if (includeDeps)
            {
                depsReport = await depAnalyzer.AnalyzeAsync(projectFolder, offline, ct).ConfigureAwait(false);
            }
        }

        DevelopmentProfile? profile = null;
        var profileSel = ReadOptionValue(args, "--profile");
        if (!string.IsNullOrWhiteSpace(profileSel))
        {
            var profiles = await profileService.ListAllProfilesAsync(ct).ConfigureAwait(false);
            profile = profiles.FirstOrDefault(p =>
                p.Id.Equals(profileSel, StringComparison.OrdinalIgnoreCase) ||
                p.Name.Equals(profileSel, StringComparison.OrdinalIgnoreCase));
        }

        var outputText = exporter.Export(format, bundle.Tools, bundle.Health, projectReport, depsReport, profile);
        var outFile = ReadOptionValue(args, "--out");
        if (!string.IsNullOrWhiteSpace(outFile))
        {
            await AtomicFileWriter.WriteAllTextAtomicAsync(outFile, outputText, ct).ConfigureAwait(false);
            await stdout.WriteLineAsync($"Exported {format} report to '{outFile}'.").ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync(outputText).ConfigureAwait(false);
        }

        return 0;
    }

    private static async Task<int> UnknownCommandAsync(string cmd, TextWriter stderr)
    {
        await stderr.WriteLineAsync($"Unknown command '{cmd}'. Run with --help for usage.").ConfigureAwait(false);
        return 1;
    }

    private static string? GetPositional(string[] args, int startIdx)
    {
        for (var i = startIdx; i < args.Length; i++)
        {
            if (args[i].StartsWith('-'))
            {
                // Skip option values too if --format foo etc.
                if (args[i] is "--format" or "--out" or "--project" or "--profile") i++;
                continue;
            }
            return args[i];
        }
        return null;
    }

    private static string? ReadOptionValue(string[] args, string flag)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length && !args[i + 1].StartsWith('-'))
            {
                return args[i + 1];
            }
            if (args[i].StartsWith(flag + "=", StringComparison.OrdinalIgnoreCase))
            {
                return args[i][(flag.Length + 1)..];
            }
        }
        return null;
    }
}
