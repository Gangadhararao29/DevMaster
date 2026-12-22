using System.Diagnostics;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Runs;

namespace DevMaster.Infrastructure.Diagnostics;

/// <summary>
/// Safe, structured diagnostic command catalogue and bounded executor for workstation tools.
/// </summary>
public sealed class DiagnosticCommandService : IDiagnosticCommandService
{
    private const int MaxOutputChars = 32_768;

    public IReadOnlyList<DiagnosticCommandDefinition> GetCommandsForTool(string toolId, ToolDefinition? toolDefinition = null)
    {
        var id = (toolId ?? string.Empty).Trim().ToLowerInvariant();
        var commands = new List<DiagnosticCommandDefinition>();

        switch (id)
        {
            case "dotnet":
                commands.AddRange([
                    new("dotnet-info", "dotnet", ".NET Environment Info", "Displays installed SDKs, runtimes, host, and OS environment.", "dotnet", ["--info"], DiagnosticCommandCategory.BasicInformation, DiagnosticCommandRisk.ReadOnly, "SDKs, runtimes, and host info"),
                    new("dotnet-sdks", "dotnet", "List Installed SDKs", "Lists all installed .NET SDK versions and their locations.", "dotnet", ["--list-sdks"], DiagnosticCommandCategory.VersionInformation, DiagnosticCommandRisk.ReadOnly, "Installed SDK versions"),
                    new("dotnet-runtimes", "dotnet", "List Installed Runtimes", "Lists all installed .NET and ASP.NET Core runtimes.", "dotnet", ["--list-runtimes"], DiagnosticCommandCategory.VersionInformation, DiagnosticCommandRisk.ReadOnly, "Installed runtime versions"),
                    new("dotnet-where", "dotnet", "Locate dotnet on PATH", "Shows all dotnet.exe paths resolved via Windows PATH.", "where.exe", ["dotnet"], DiagnosticCommandCategory.PathDiagnostics, DiagnosticCommandRisk.ReadOnly, "Resolved executable paths")
                ]);
                break;

            case "node":
                commands.AddRange([
                    new("node-ver", "node", "Node.js Version", "Displays the active Node.js runtime version.", "node", ["--version"], DiagnosticCommandCategory.VersionInformation, DiagnosticCommandRisk.ReadOnly, "Node.js semantic version"),
                    new("npm-ver", "node", "Bundled npm Version", "Displays the active npm CLI version.", "npm", ["--version"], DiagnosticCommandCategory.PackageManagerInformation, DiagnosticCommandRisk.ReadOnly, "npm version"),
                    new("npm-prefix", "node", "npm Global Prefix", "Displays the global npm installation prefix directory.", "npm", ["config", "get", "prefix"], DiagnosticCommandCategory.Configuration, DiagnosticCommandRisk.ConfigDisclosure, "Global npm prefix path"),
                    new("node-where", "node", "Locate node on PATH", "Shows all node.exe paths resolved via Windows PATH.", "where.exe", ["node"], DiagnosticCommandCategory.PathDiagnostics, DiagnosticCommandRisk.ReadOnly, "Resolved executable paths")
                ]);
                break;

            case "npm":
                commands.AddRange([
                    new("npm-ver", "npm", "npm Version", "Displays the active npm CLI version.", "npm", ["--version"], DiagnosticCommandCategory.VersionInformation, DiagnosticCommandRisk.ReadOnly, "npm version"),
                    new("npm-prefix", "npm", "npm Global Prefix", "Displays the global npm installation prefix directory.", "npm", ["config", "get", "prefix"], DiagnosticCommandCategory.Configuration, DiagnosticCommandRisk.ConfigDisclosure, "Global npm prefix path"),
                    new("npm-where", "npm", "Locate npm on PATH", "Shows all npm executables resolved via Windows PATH.", "where.exe", ["npm"], DiagnosticCommandCategory.PathDiagnostics, DiagnosticCommandRisk.ReadOnly, "Resolved executable paths")
                ]);
                break;

            case "python":
                commands.AddRange([
                    new("py-ver", "python", "Python Version", "Displays the active python executable version.", "python", ["--version"], DiagnosticCommandCategory.VersionInformation, DiagnosticCommandRisk.ReadOnly, "Python version"),
                    new("py-launcher-ver", "python", "Python Launcher Version", "Displays the Windows py.exe launcher version.", "py", ["--version"], DiagnosticCommandCategory.VersionInformation, DiagnosticCommandRisk.ReadOnly, "py launcher version"),
                    new("py-list", "python", "List Installed Pythons", "Lists all Python installations registered with py.exe.", "py", ["-0p"], DiagnosticCommandCategory.EnvironmentDiagnostics, DiagnosticCommandRisk.ReadOnly, "Registered Python paths"),
                    new("py-where", "python", "Locate python on PATH", "Shows all python.exe paths resolved via Windows PATH.", "where.exe", ["python"], DiagnosticCommandCategory.PathDiagnostics, DiagnosticCommandRisk.ReadOnly, "Resolved executable paths")
                ]);
                break;

            case "git":
                commands.AddRange([
                    new("git-ver", "git", "Git Version", "Displays the active Git version.", "git", ["--version"], DiagnosticCommandCategory.VersionInformation, DiagnosticCommandRisk.ReadOnly, "Git version"),
                    new("git-config", "git", "Git Config Origins", "Lists active Git settings and which config file defines each (may include user email/remotes).", "git", ["config", "--list", "--show-origin"], DiagnosticCommandCategory.Configuration, DiagnosticCommandRisk.ConfigDisclosure, "Config key/value pairs with file origins"),
                    new("git-where", "git", "Locate git on PATH", "Shows all git.exe paths resolved via Windows PATH.", "where.exe", ["git"], DiagnosticCommandCategory.PathDiagnostics, DiagnosticCommandRisk.ReadOnly, "Resolved executable paths")
                ]);
                break;

            case "docker":
                commands.AddRange([
                    new("docker-cli-ver", "docker", "Docker CLI Version", "Displays the Docker client version.", "docker", ["--version"], DiagnosticCommandCategory.VersionInformation, DiagnosticCommandRisk.ReadOnly, "Docker client version"),
                    new("docker-ver", "docker", "Docker Client & Engine Version", "Queries both Docker client and daemon/engine versions.", "docker", ["version"], DiagnosticCommandCategory.Connectivity, DiagnosticCommandRisk.ReadOnly, "Client and Server versions"),
                    new("docker-info", "docker", "Docker System Info", "Displays Docker daemon configuration, storage driver, and containers.", "docker", ["info"], DiagnosticCommandCategory.BasicInformation, DiagnosticCommandRisk.ConfigDisclosure, "Daemon runtime information")
                ]);
                break;

            case "kubectl":
                commands.AddRange([
                    new("kubectl-ver", "kubectl", "kubectl Client Version", "Displays the Kubernetes CLI client version.", "kubectl", ["version", "--client"], DiagnosticCommandCategory.VersionInformation, DiagnosticCommandRisk.ReadOnly, "Client version"),
                    new("kubectl-ctx", "kubectl", "Current Kubeconfig Context", "Displays the active Kubernetes context name.", "kubectl", ["config", "current-context"], DiagnosticCommandCategory.Configuration, DiagnosticCommandRisk.ConfigDisclosure, "Current context name")
                ]);
                break;

            case "helm":
                commands.AddRange([
                    new("helm-ver", "helm", "Helm Version", "Displays the Helm CLI version.", "helm", ["version"], DiagnosticCommandCategory.VersionInformation, DiagnosticCommandRisk.ReadOnly, "Helm version"),
                    new("helm-env", "helm", "Helm Environment", "Displays Helm cache, config, and data directory paths.", "helm", ["env"], DiagnosticCommandCategory.EnvironmentDiagnostics, DiagnosticCommandRisk.ConfigDisclosure, "Helm environment variables")
                ]);
                break;

            case "winget":
                commands.AddRange([
                    new("winget-info", "winget", "WinGet Info", "Displays WinGet version, Windows build, and configured directories.", "winget", ["--info"], DiagnosticCommandCategory.BasicInformation, DiagnosticCommandRisk.ReadOnly, "WinGet system summary"),
                    new("winget-list", "winget", "WinGet Installed Packages", "Lists packages tracked by WinGet.", "winget", ["list", "--disable-interactivity"], DiagnosticCommandCategory.PackageManagerInformation, DiagnosticCommandRisk.ReadOnly, "Installed WinGet packages", TimeoutSeconds: 25)
                ]);
                break;

            default:
                if (toolDefinition is not null && toolDefinition.Executables.Count > 0)
                {
                    var exe = toolDefinition.Executables[0];
                    var verArgs = toolDefinition.VersionArgs.Count > 0 ? toolDefinition.VersionArgs : ["--version"];
                    commands.Add(new(
                        $"{id}-ver",
                        id,
                        $"{toolDefinition.DisplayName} Version",
                        $"Runs {exe} version check.",
                        exe,
                        verArgs,
                        DiagnosticCommandCategory.VersionInformation,
                        DiagnosticCommandRisk.ReadOnly,
                        "Tool version output"));
                    commands.Add(new(
                        $"{id}-where",
                        id,
                        $"Locate {exe} on PATH",
                        $"Shows all {exe} paths resolved via Windows PATH.",
                        "where.exe",
                        [Path.GetFileNameWithoutExtension(exe)],
                        DiagnosticCommandCategory.PathDiagnostics,
                        DiagnosticCommandRisk.ReadOnly,
                        "Resolved executable paths"));
                }
                break;
        }

        return commands;
    }

    public async Task<DiagnosticCommandResult> ExecuteAsync(
        DiagnosticCommandDefinition command,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        if (!CommandSecurity.TryValidateConfiguredCommand(command.Executable, command.Arguments, out var err))
        {
            return new DiagnosticCommandResult(
                command.Id,
                command.CommandPreview,
                Succeeded: false,
                ExitCode: -1,
                Output: err ?? "Command rejected by security validation.",
                Truncated: false,
                TimedOut: false,
                Cancelled: false,
                DurationMs: sw.ElapsedMilliseconds);
        }

        var wd = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
            ? workingDirectory
            : Environment.CurrentDirectory;

        var run = await ProcessRunner.RunAsync(
            command.Executable,
            command.Arguments,
            wd,
            TimeSpan.FromSeconds(Math.Clamp(command.TimeoutSeconds, 3, 60)),
            cancellationToken).ConfigureAwait(false);

        sw.Stop();

        var combined = string.IsNullOrWhiteSpace(run.Stderr)
            ? run.Stdout
            : string.IsNullOrWhiteSpace(run.Stdout)
                ? run.Stderr
                : $"{run.Stdout.TrimEnd()}\n{run.Stderr}";

        var redacted = SensitiveDataRedactor.Redact(combined ?? string.Empty);
        var truncated = false;
        if (redacted.Length > MaxOutputChars)
        {
            redacted = redacted[..MaxOutputChars] + "\n... [output truncated at 32 KB]";
            truncated = true;
        }

        return new DiagnosticCommandResult(
            CommandId: command.Id,
            CommandPreview: command.CommandPreview,
            Succeeded: !run.TimedOut && !run.Cancelled && run.ExitCode == 0,
            ExitCode: run.ExitCode,
            Output: string.IsNullOrWhiteSpace(redacted) ? "(no output)" : redacted.TrimEnd(),
            Truncated: truncated,
            TimedOut: run.TimedOut,
            Cancelled: run.Cancelled,
            DurationMs: sw.ElapsedMilliseconds);
    }
}
