using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Application.Runs;

/// <summary>
/// Validates commands against project root boundaries and enforces one-time SHA-256 command approvals.
/// </summary>
public sealed class RunCommandBuilder : IRunCommandBuilder
{
    private readonly IDevMasterStore _store;
    private readonly IProjectDiscoveryService _discovery;

    public RunCommandBuilder(IDevMasterStore store, IProjectDiscoveryService discovery)
    {
        _store = store;
        _discovery = discovery;
    }

    public async Task<RunCommandPreparationResult> PrepareRepositoryCommandAsync(
        string projectId,
        string repositoryId,
        string commandId,
        bool saveApproval = false,
        CancellationToken cancellationToken = default)
    {
        var project = await _store.GetProjectAsync(projectId, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainNotFoundException($"Project '{projectId}' was not found.");

        var repo = project.Repositories.FirstOrDefault(r => r.Id.Equals(repositoryId, StringComparison.Ordinal))
            ?? throw new DomainNotFoundException($"Repository '{repositoryId}' was not found.");

        var cmd = repo.Commands.FirstOrDefault(c => c.Id.Equals(commandId, StringComparison.Ordinal))
            ?? throw new DomainNotFoundException($"Command '{commandId}' was not found.");

        var repoOverrides = await _store.GetRepositoryPathOverridesAsync(cancellationToken).ConfigureAwait(false);
        var effectiveRepoPath = repoOverrides.TryGetValue(repo.Id, out var overridePath) && !string.IsNullOrWhiteSpace(overridePath)
            ? overridePath
            : repo.LocalPath;

        if (!PathGuard.TryResolveInsideRoot(project.RootPath, effectiveRepoPath, out var safeRepoPath, out var repoErr))
        {
            return InvalidResult(cmd.Label, cmd.Executable, cmd.Arguments, project.RootPath, repoErr ?? "Repository path escapes root.");
        }

        var workingDirCandidate = string.IsNullOrWhiteSpace(cmd.WorkingDirectory)
            ? safeRepoPath
            : Path.IsPathFullyQualified(cmd.WorkingDirectory)
                ? cmd.WorkingDirectory
                : Path.Combine(safeRepoPath, cmd.WorkingDirectory);

        if (!PathGuard.TryResolveInsideRoot(project.RootPath, workingDirCandidate, out var safeWorkingDir, out var wdErr))
        {
            return InvalidResult(cmd.Label, cmd.Executable, cmd.Arguments, safeRepoPath, wdErr ?? "Working directory escapes root.");
        }

        return await PrepareValidatedCommandAsync(
            scope: "repo-command",
            projectId: project.Id,
            repositoryId: repo.Id,
            commandId: cmd.Id,
            label: string.IsNullOrWhiteSpace(cmd.Label) ? $"{repo.Name} command" : cmd.Label,
            executable: cmd.Executable,
            arguments: cmd.Arguments,
            workingDirectory: safeWorkingDir,
            saveApproval: saveApproval,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<RunCommandPreparationResult> PrepareRunnableProjectAsync(
        string projectId,
        string projectFilePath,
        string? scriptName,
        bool saveApproval = false,
        CancellationToken cancellationToken = default)
    {
        var project = await _store.GetProjectAsync(projectId, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainNotFoundException($"Project '{projectId}' was not found.");

        if (!PathGuard.TryResolveInsideRoot(project.RootPath, projectFilePath, out var safeFilePath, out var fileErr))
        {
            return InvalidResult(Path.GetFileName(projectFilePath), string.Empty, [], project.RootPath, fileErr ?? "Project file escapes root.");
        }

        var discovered = await _discovery.DiscoverRunnableProjectsAsync(project.RootPath, null, cancellationToken)
            .ConfigureAwait(false);

        var target = discovered.FirstOrDefault(p =>
            p.FilePath.Equals(safeFilePath, StringComparison.OrdinalIgnoreCase));

        if (target is null)
        {
            return InvalidResult(Path.GetFileName(safeFilePath), string.Empty, [], project.RootPath, "Runnable project was not found inside this workspace.");
        }

        if (!target.CanRun)
        {
            return InvalidResult(target.Name, string.Empty, [], target.DirectoryPath, target.Note ?? "Selected target cannot be launched directly.");
        }

        if (target.Kind.Equals("packageJson", StringComparison.OrdinalIgnoreCase))
        {
            var effectiveScript = string.IsNullOrWhiteSpace(scriptName)
                ? target.Scripts.FirstOrDefault()
                : scriptName.Trim();

            if (string.IsNullOrWhiteSpace(effectiveScript) ||
                !target.Scripts.Contains(effectiveScript, StringComparer.OrdinalIgnoreCase) ||
                !CommandSecurity.IsSafeScriptName(effectiveScript))
            {
                return InvalidResult(target.Name, string.Empty, [], target.DirectoryPath, "Invalid or unavailable npm script selected.");
            }

            var pm = string.IsNullOrWhiteSpace(target.PackageManager) ? "npm" : target.PackageManager;
            IReadOnlyList<string> args = pm.Equals("yarn", StringComparison.OrdinalIgnoreCase)
                ? [effectiveScript]
                : ["run", effectiveScript];

            return await PrepareValidatedCommandAsync(
                scope: "runnable-target",
                projectId: project.Id,
                repositoryId: null,
                commandId: $"{safeFilePath}::{effectiveScript}",
                label: $"{pm} run {effectiveScript} ({Path.GetFileName(target.DirectoryPath)})",
                executable: pm,
                arguments: args,
                workingDirectory: target.DirectoryPath,
                saveApproval: saveApproval,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (target.FilePath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            IReadOnlyList<string> args = ["run", "--project", target.FilePath];
            return await PrepareValidatedCommandAsync(
                scope: "runnable-target",
                projectId: project.Id,
                repositoryId: null,
                commandId: target.FilePath,
                label: $"dotnet run ({target.Name})",
                executable: "dotnet",
                arguments: args,
                workingDirectory: target.DirectoryPath,
                saveApproval: saveApproval,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return InvalidResult(target.Name, string.Empty, [], target.DirectoryPath, "Unsupported runnable project kind.");
    }

    public async Task<RunCommandPreparationResult> PrepareCustomCommandAsync(
        CommandApprovalContext context,
        bool saveApproval = false,
        CancellationToken cancellationToken = default)
    {
        return await PrepareValidatedCommandAsync(
            scope: context.Scope,
            projectId: context.ProjectId,
            repositoryId: context.RepositoryId,
            commandId: context.CommandId,
            label: context.Label,
            executable: context.Executable,
            arguments: context.Arguments,
            workingDirectory: context.WorkingDirectory,
            saveApproval: saveApproval,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<RunCommandPreparationResult> PrepareValidatedCommandAsync(
        string scope,
        string projectId,
        string? repositoryId,
        string? commandId,
        string label,
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        bool saveApproval,
        CancellationToken cancellationToken)
    {
        if (!CommandSecurity.TryValidateConfiguredCommand(executable, arguments, out var cmdErr))
        {
            return InvalidResult(label, executable, arguments, workingDirectory, cmdErr ?? "Command validation failed.");
        }

        if (!Directory.Exists(workingDirectory))
        {
            return InvalidResult(label, executable, arguments, workingDirectory, $"Working directory '{workingDirectory}' does not exist.");
        }

        var trimmedExe = executable.Trim();
        var display = CommandSecurity.BuildDisplayCommand(trimmedExe, arguments);
        var hash = CommandSecurity.ComputeCommandHash(trimmedExe, arguments, workingDirectory);
        var approvalKey = $"{scope}:{projectId}:{repositoryId ?? "-"}:{commandId ?? "-"}:{hash[..16]}";

        var existingApproval = await _store.GetCommandApprovalAsync(approvalKey, cancellationToken).ConfigureAwait(false);
        var isApproved = existingApproval is not null &&
                         string.Equals(existingApproval.FingerprintSha256, hash, StringComparison.OrdinalIgnoreCase);

        if (!isApproved && saveApproval)
        {
            await _store.SaveCommandApprovalAsync(new CommandApprovalRecord(
                ApprovalKey: approvalKey,
                FingerprintSha256: hash,
                Executable: trimmedExe,
                Arguments: arguments,
                WorkingDirectory: workingDirectory,
                ApprovedAt: DateTimeOffset.UtcNow.ToString("O")), cancellationToken).ConfigureAwait(false);

            isApproved = true;
        }

        return new RunCommandPreparationResult(
            IsValid: true,
            RequiresApproval: !isApproved,
            ApprovalKey: approvalKey,
            CommandHash: hash,
            Label: label,
            Executable: trimmedExe,
            Arguments: arguments,
            WorkingDirectory: workingDirectory,
            DisplayCommand: display,
            Error: null);
    }

    private static RunCommandPreparationResult InvalidResult(
        string label,
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        string error) =>
        new(
            IsValid: false,
            RequiresApproval: false,
            ApprovalKey: null,
            CommandHash: null,
            Label: label,
            Executable: executable,
            Arguments: arguments,
            WorkingDirectory: workingDirectory,
            DisplayCommand: CommandSecurity.BuildDisplayCommand(executable, arguments),
            Error: error);
}
