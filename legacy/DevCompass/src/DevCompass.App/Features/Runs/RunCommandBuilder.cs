using System.Security.Cryptography;
using System.Text;
using DevCompass.App.Features.Discovery;
using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Storage;

namespace DevCompass.App.Features.Runs;

public sealed record StartRunRequest(
    string ApplicationId,
    string RepositoryId,
    string? CommandId = null,
    string? ProjectPath = null,
    string? ScriptName = null,
    bool Approve = false);

public sealed record ResolvedRunCommand(
    string Label,
    string ApplicationId,
    string ApplicationName,
    string RepositoryId,
    string RepositoryName,
    string ApprovalKey,
    string ApprovalHash,
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    bool UsesCmdShell);

public sealed class RunPreconditionException : Exception
{
    public int StatusCode { get; }
    public RunPreconditionException(string message, int statusCode = 400) : base(message)
    {
        StatusCode = statusCode;
    }
}

public sealed class RunApprovalRequiredException : Exception
{
    public ResolvedRunCommand Command { get; }
    public RunApprovalRequiredException(ResolvedRunCommand command)
        : base("Approve this command and working folder before running.")
    {
        Command = command;
    }
}

public sealed class RunCommandBuilder
{
    private static readonly char[] ForbiddenShellChars = ['&', '|', ';', '<', '>', '^', '%', '!', '"', '\'', '`', '(', ')', '\r', '\n'];

    private readonly StorageService _storage;
    private readonly ToolDetector _toolDetector;

    public RunCommandBuilder(StorageService storage, ToolDetector toolDetector)
    {
        _storage = storage;
        _toolDetector = toolDetector;
    }

    public async Task<ResolvedRunCommand> ResolveAndAuthorizeAsync(
        StartRunRequest request,
        CancellationToken cancellationToken = default)
    {
        var configResult = await _storage.GetConfigAsync(cancellationToken).ConfigureAwait(false);
        if (configResult.IsCorrupt || configResult.Config is null)
        {
            throw new RunPreconditionException("Configuration is corrupt. Restore from backup first.", 409);
        }

        var app = configResult.Config.Applications.FirstOrDefault(a =>
            string.Equals(a.Id, request.ApplicationId, StringComparison.OrdinalIgnoreCase))
            ?? throw new RunPreconditionException("Application was not found.", 404);

        var repo = app.Repositories.FirstOrDefault(r =>
            string.Equals(r.Id, request.RepositoryId, StringComparison.OrdinalIgnoreCase))
            ?? throw new RunPreconditionException("Repository was not found.", 404);

        var state = await _storage.GetStateAsync(cancellationToken).ConfigureAwait(false);
        string repoRoot;
        try
        {
            repoRoot = LaunchService.ResolveRepositoryPath(app, repo, state);
        }
        catch (ActionValidationException ex)
        {
            throw new RunPreconditionException(ex.Message, ex.StatusCode);
        }

        if (string.IsNullOrWhiteSpace(repoRoot) || !Directory.Exists(repoRoot))
        {
            throw new RunPreconditionException(
                string.IsNullOrWhiteSpace(repoRoot)
                    ? $"Repository '{repo.Name}' has no local folder configured."
                    : $"Repository folder does not exist: '{repoRoot}'.",
                404);
        }
        repoRoot = PathGuard.TrimTrailingSeparators(Path.GetFullPath(repoRoot));

        string label;
        string rawExecutable;
        List<string> args;
        string workingDir;
        string approvalKey;

        if (!string.IsNullOrWhiteSpace(request.CommandId))
        {
            var savedCmd = repo.Commands.FirstOrDefault(c =>
                string.Equals(c.Id, request.CommandId, StringComparison.OrdinalIgnoreCase))
                ?? throw new RunPreconditionException("Saved command was not found.", 404);

            if (string.IsNullOrWhiteSpace(savedCmd.Executable))
            {
                throw new RunPreconditionException($"Command '{savedCmd.Label}' has no executable configured.");
            }

            label = savedCmd.Label;
            rawExecutable = savedCmd.Executable.Trim();
            args = [.. savedCmd.Arguments];
            if (string.IsNullOrWhiteSpace(savedCmd.WorkingDirectory))
            {
                workingDir = repoRoot;
            }
            else
            {
                if (!PathGuard.TryResolveInsideRoot(repoRoot, savedCmd.WorkingDirectory, out var resolvedWd, out var wdError))
                {
                    throw new RunPreconditionException(
                        wdError ?? $"Working directory '{savedCmd.WorkingDirectory}' escapes repository root '{repoRoot}'.");
                }
                if (!string.IsNullOrWhiteSpace(app.RootPath) &&
                    !PathGuard.TryResolveInsideRoot(app.RootPath, resolvedWd, out _, out var rootWdError))
                {
                    throw new RunPreconditionException(
                        rootWdError ?? $"Working directory '{savedCmd.WorkingDirectory}' escapes project root '{app.RootPath}'.");
                }
                workingDir = resolvedWd;
            }
            approvalKey = $"cmd:{savedCmd.Id}";
        }
        else if (!string.IsNullOrWhiteSpace(request.ProjectPath))
        {
            if (!PathGuard.TryResolveInsideRoot(repoRoot, request.ProjectPath, out var fullProj, out var projError) ||
                (!string.IsNullOrWhiteSpace(app.RootPath) && !PathGuard.TryResolveInsideRoot(app.RootPath, fullProj, out _, out projError)) ||
                !File.Exists(fullProj))
            {
                throw new RunPreconditionException(projError ?? "Selected project file does not exist inside the repository folder.", 404);
            }

            var projDir = Path.GetDirectoryName(fullProj) ?? repoRoot;
            workingDir = projDir;

            if (fullProj.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                var xml = await File.ReadAllTextAsync(fullProj, cancellationToken).ConfigureAwait(false);
                var classified = ProjectDiscoveryService.ClassifyCsproj(Path.GetFileName(fullProj), fullProj, projDir, xml);
                if (!classified.CanRun)
                {
                    var message = classified.Kind switch
                    {
                        "dotnetFrameworkMvc" => "Legacy .NET Framework MVC projects cannot be started with dotnet run. Open the solution in Visual Studio and press F5.",
                        "dotnetFramework" => "Legacy .NET Framework projects cannot be started with dotnet run. Open the solution in Visual Studio and press F5.",
                        "dotnetTest" => $"Test project '{Path.GetFileName(fullProj)}' cannot be started with normal Run actions. Run tests in Visual Studio or with 'dotnet test'.",
                        "dotnetLibrary" => $"Class library '{Path.GetFileName(fullProj)}' is not a runnable .NET application.",
                        _ => $"Project '{Path.GetFileName(fullProj)}' is not a runnable .NET application."
                    };
                    throw new RunPreconditionException(message);
                }

                label = Path.GetFileNameWithoutExtension(fullProj);
                rawExecutable = "dotnet";
                args = ["run", "--project", Path.GetFileName(fullProj)];
                approvalKey = $"proj:{repo.Id}:{fullProj}";
            }
            else if (Path.GetFileName(fullProj).Equals("package.json", StringComparison.OrdinalIgnoreCase))
            {
                var script = request.ScriptName?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(script) || !ProjectDiscoveryService.SafeScriptNameRegex().IsMatch(script))
                {
                    throw new RunPreconditionException(
                        "Script name is invalid. Only characters matching ^[A-Za-z0-9:_.-]+$ are allowed.");
                }

                var pm = ProjectDiscoveryService.DetectPackageManager(projDir, repoRoot);
                label = $"{pm}: {script}";
                rawExecutable = pm;
                args = pm == "npm" && script.Equals("start", StringComparison.OrdinalIgnoreCase)
                    ? ["start"]
                    : ["run", script];
                approvalKey = $"npm:{repo.Id}:{fullProj}:{script}";
            }
            else
            {
                throw new RunPreconditionException("Only runnable .NET .csproj (ASP.NET Core, console, worker) or package.json targets can be run.");
            }
        }
        else
        {
            throw new RunPreconditionException("Specify either commandId or projectPath to run.");
        }

        if (!Directory.Exists(workingDir))
        {
            throw new RunPreconditionException($"Working directory does not exist: '{workingDir}'.", 404);
        }

        var (resolvedExe, usesCmdShell) = await ValidateRuntimePrerequisitesAndResolveExecutableAsync(
            rawExecutable, args, workingDir, repoRoot, state, cancellationToken).ConfigureAwait(false);

        var hash = ComputeApprovalHash(resolvedExe, args, workingDir);
        var resolvedCommand = new ResolvedRunCommand(
            Label: label,
            ApplicationId: app.Id,
            ApplicationName: app.Name,
            RepositoryId: repo.Id,
            RepositoryName: repo.Name,
            ApprovalKey: approvalKey,
            ApprovalHash: hash,
            Executable: resolvedExe,
            Arguments: args,
            WorkingDirectory: workingDir,
            UsesCmdShell: usesCmdShell);

        if (!state.CommandApprovals.TryGetValue(approvalKey, out var approvedHash) ||
            !string.Equals(approvedHash, hash, StringComparison.Ordinal))
        {
            if (!request.Approve)
            {
                throw new RunApprovalRequiredException(resolvedCommand);
            }

            state.CommandApprovals[approvalKey] = hash;
            await _storage.SaveStateAsync(state, cancellationToken).ConfigureAwait(false);
        }

        return resolvedCommand;
    }

    private async Task<(string ResolvedExe, bool UsesCmdShell)> ValidateRuntimePrerequisitesAndResolveExecutableAsync(
        string rawExecutable,
        IReadOnlyList<string> args,
        string workingDir,
        string repoRoot,
        UserState state,
        CancellationToken ct)
    {
        var exeName = Path.GetFileName(rawExecutable);

        if (exeName.Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
            exeName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            var sdkCheck = await _toolDetector.CheckGlobalJsonAndDotNetAsync(workingDir, repoRoot, state, ct)
                .ConfigureAwait(false);
            if (!sdkCheck.DotNetAvailable || !sdkCheck.IsSatisfied)
            {
                throw new RunPreconditionException(
                    sdkCheck.Message ?? "Required .NET SDK is not installed.");
            }

            var dotnetTool = await _toolDetector.DetectSingleAsync("dotnet", state, ct).ConfigureAwait(false);
            return (dotnetTool.ResolvedPath ?? rawExecutable, false);
        }

        if (exeName is "npm" or "npm.cmd" or "pnpm" or "pnpm.cmd" or "yarn" or "yarn.cmd")
        {
            var nodeTool = await _toolDetector.DetectSingleAsync("node", state, ct).ConfigureAwait(false);
            if (!nodeTool.Available || string.IsNullOrEmpty(nodeTool.ResolvedPath))
            {
                throw new RunPreconditionException(
                    "Node.js was not found. Install Node.js (or configure its path in Settings) before running frontend scripts.");
            }

            ValidateCmdArguments(args);

            var baseName = exeName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                ? exeName[..^4]
                : exeName;
            var cmdFileName = $"{baseName}.cmd";
            var nodeDir = Path.GetDirectoryName(nodeTool.ResolvedPath)!;
            var pmPath = ToolDetector.ResolveExecutable(null, cmdFileName, [
                Path.Combine(nodeDir, cmdFileName),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", cmdFileName)
            ]);

            if (pmPath is null)
            {
                throw new RunPreconditionException(
                    $"Package manager '{cmdFileName}' was not found. Ensure '{baseName}' is installed and available on PATH.");
            }

            return (pmPath, true);
        }

        if (exeName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
            exeName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            ValidateCmdArguments(args);
            return (rawExecutable, true);
        }

        return (rawExecutable, false);
    }

    internal static void ValidateCmdArguments(IEnumerable<string> args)
    {
        foreach (var arg in args)
        {
            if (string.IsNullOrWhiteSpace(arg) || arg.IndexOfAny(ForbiddenShellChars) >= 0)
            {
                throw new RunPreconditionException(
                    $"Argument '{arg}' contains characters disallowed when invoking Windows command scripts.");
            }
        }
    }

    public static string ComputeApprovalHash(string executable, IReadOnlyList<string> arguments, string workingDirectory)
    {
        var canonical = new StringBuilder();
        canonical.Append(executable.Trim().ToLowerInvariant()).Append('\n');
        foreach (var arg in arguments)
        {
            canonical.Append(arg).Append('\n');
        }
        canonical.Append(Path.GetFullPath(workingDirectory).TrimEnd('\\', '/').ToLowerInvariant());

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()));
        return Convert.ToHexStringLower(digest);
    }
}
