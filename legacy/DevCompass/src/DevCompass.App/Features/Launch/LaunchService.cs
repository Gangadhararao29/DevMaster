using System.Diagnostics;
using DevCompass.App.Features.Storage;

namespace DevCompass.App.Features.Launch;

public interface IProcessStarter
{
    void Start(ProcessStartInfo startInfo);
}

public sealed class SystemProcessStarter : IProcessStarter
{
    public void Start(ProcessStartInfo startInfo)
    {
        Process.Start(startInfo);
    }
}

public sealed record LaunchActionRequest(
    string ApplicationId,
    string? EnvironmentId = null,
    string? ResourceId = null,
    string? RepositoryId = null,
    string? FolderId = null,
    string? ProjectPath = null,
    string? LinkType = null,
    bool ConfirmProduction = false);

public sealed record LaunchActionResult(
    bool Launched,
    string Message,
    string? ServerNameToCopy = null,
    bool RemoteConnectionEstablished = false,
    bool RequiresManualCompletion = false,
    string? TargetHost = null,
    string? NextSteps = null);

public sealed class ActionValidationException : Exception
{
    public int StatusCode { get; }
    public bool RequiresProductionConfirmation { get; }

    public ActionValidationException(string message, int statusCode = 400, bool requiresProductionConfirmation = false)
        : base(message)
    {
        StatusCode = statusCode;
        RequiresProductionConfirmation = requiresProductionConfirmation;
    }
}

public sealed class LaunchService
{
    private readonly StorageService _storage;
    private readonly ToolDetector _toolDetector;
    private readonly IProcessStarter _processStarter;

    public LaunchService(StorageService storage, ToolDetector toolDetector, IProcessStarter processStarter)
    {
        _storage = storage;
        _toolDetector = toolDetector;
        _processStarter = processStarter;
    }

    public async Task<LaunchActionResult> ExecuteAsync(
        string action,
        LaunchActionRequest request,
        CancellationToken cancellationToken = default)
    {
        var configResult = await _storage.GetConfigAsync(cancellationToken).ConfigureAwait(false);
        if (configResult.IsCorrupt || configResult.Config is null)
        {
            throw new ActionValidationException("Configuration is corrupt. Restore from backup first.", 409);
        }

        var app = configResult.Config.Applications.FirstOrDefault(a =>
            string.Equals(a.Id, request.ApplicationId, StringComparison.OrdinalIgnoreCase))
            ?? throw new ActionValidationException("Application was not found.", 404);

        var state = await _storage.GetStateAsync(cancellationToken).ConfigureAwait(false);

        EnvironmentRecord? env = null;
        if (!string.IsNullOrWhiteSpace(request.EnvironmentId))
        {
            env = app.Environments.FirstOrDefault(e =>
                string.Equals(e.Id, request.EnvironmentId, StringComparison.OrdinalIgnoreCase))
                ?? throw new ActionValidationException("Environment was not found.", 404);
        }

        return action.ToLowerInvariant() switch
        {
            "url" => LaunchUrl(env, request),
            "github" => LaunchGitHub(app, request),
            "folder" => LaunchFolder(app, env, state, request),
            "visualstudio" => await LaunchVisualStudioAsync(app, state, request, cancellationToken).ConfigureAwait(false),
            "vscode" => await LaunchVsCodeAsync(app, state, request, cancellationToken).ConfigureAwait(false),
            "terminal" => await LaunchTerminalAsync(app, state, request, cancellationToken).ConfigureAwait(false),
            "ssms" => await LaunchSsmsAsync(app, env, state, request, cancellationToken).ConfigureAwait(false),
            "rdp" => await LaunchRdpAsync(env, state, request, cancellationToken).ConfigureAwait(false),
            "iis" => await LaunchIisAsync(env, state, request, cancellationToken).ConfigureAwait(false),
            _ => throw new ActionValidationException($"Unknown launch action '{action}'.", 404)
        };
    }

    private LaunchActionResult LaunchUrl(EnvironmentRecord? env, LaunchActionRequest request)
    {
        var resource = RequireResource(env, request.ResourceId);
        var url = resource.Kind.Equals("cloud", StringComparison.OrdinalIgnoreCase)
            ? resource.Fields.GetValueOrDefault("portalUrl")
            : resource.Fields.GetValueOrDefault("url");

        if (string.IsNullOrWhiteSpace(url) || !ConfigValidator.IsHttpOrHttpsUrl(url))
        {
            throw new ActionValidationException("Resource does not have a valid http or https URL.");
        }

        _processStarter.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return new LaunchActionResult(true, $"Opened {url}.");
    }

    private LaunchActionResult LaunchGitHub(ApplicationRecord app, LaunchActionRequest request)
    {
        var repo = RequireRepository(app, request.RepositoryId);
        if (string.IsNullOrWhiteSpace(repo.GitHubUrl) || !ConfigValidator.IsHttpOrHttpsUrl(repo.GitHubUrl))
        {
            throw new ActionValidationException($"Repository '{repo.Name}' does not have a valid http/https GitHub URL.");
        }

        var baseUrl = repo.GitHubUrl.Trim().TrimEnd('/');
        if (baseUrl.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            baseUrl = baseUrl[..^4];
        }

        var branch = Uri.EscapeDataString(string.IsNullOrWhiteSpace(repo.DefaultBranch) ? "main" : repo.DefaultBranch.Trim());
        var target = (request.LinkType ?? "repo").ToLowerInvariant() switch
        {
            "pulls" or "prs" => $"{baseUrl}/pulls",
            "branch" => $"{baseUrl}/tree/{branch}",
            "actions" => $"{baseUrl}/actions",
            _ => baseUrl
        };

        _processStarter.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        return new LaunchActionResult(true, $"Opened {target}.");
    }

    private LaunchActionResult LaunchFolder(
        ApplicationRecord app,
        EnvironmentRecord? env,
        UserState state,
        LaunchActionRequest request)
    {
        string? folderPath = null;

        if (!string.IsNullOrWhiteSpace(request.RepositoryId))
        {
            var repo = RequireRepository(app, request.RepositoryId);
            folderPath = ResolveRepositoryPath(app, repo, state);
        }
        else if (!string.IsNullOrWhiteSpace(request.FolderId))
        {
            folderPath = ResolveProjectFolderOrRootPath(app, request.FolderId);
        }
        else if (!string.IsNullOrWhiteSpace(request.ResourceId))
        {
            var resource = RequireResource(env, request.ResourceId);
            if (env?.IsProduction == true && !request.ConfirmProduction)
            {
                throw new ActionValidationException(
                    $"Opening '{resource.Label}' in PRODUCTION requires confirmation.",
                    409,
                    requiresProductionConfirmation: true);
            }

            folderPath = resource.Kind.Equals("server", StringComparison.OrdinalIgnoreCase)
                ? resource.Fields.GetValueOrDefault("physicalPath")
                : resource.Fields.GetValueOrDefault("path");
        }

        var fullPath = RequireExistingDirectory(folderPath, "Folder");
        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        psi.ArgumentList.Add(fullPath);
        _processStarter.Start(psi);
        return new LaunchActionResult(true, $"Opened folder '{fullPath}'.");
    }

    private async Task<LaunchActionResult> LaunchVisualStudioAsync(
        ApplicationRecord app,
        UserState state,
        LaunchActionRequest request,
        CancellationToken ct)
    {
        var repo = RequireRepository(app, request.RepositoryId);
        var repoPath = RequireExistingDirectory(ResolveRepositoryPath(app, repo, state), $"Repository '{repo.Name}'");

        string targetPath;
        if (!string.IsNullOrWhiteSpace(request.ProjectPath))
        {
            if (!PathGuard.TryResolveInsideRoot(repoPath, request.ProjectPath, out var candidate, out var pathError) ||
                (!string.IsNullOrWhiteSpace(app.RootPath) && !PathGuard.TryResolveInsideRoot(app.RootPath, candidate, out _, out pathError)) ||
                !File.Exists(candidate))
            {
                throw new ActionValidationException(pathError ?? "Selected solution/project file does not exist inside the repository folder.");
            }
            var ext = Path.GetExtension(candidate);
            if (!ext.Equals(".sln", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                throw new ActionValidationException("Visual Studio can only open .sln, .slnx, or .csproj files.");
            }
            targetPath = candidate;
        }
        else
        {
            targetPath = Directory.EnumerateFiles(repoPath, "*.sln", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(repoPath, "*.slnx", SearchOption.AllDirectories))
                .Concat(Directory.EnumerateFiles(repoPath, "*.csproj", SearchOption.AllDirectories))
                .FirstOrDefault(p =>
                    !IsIgnoredBuildPath(p) &&
                    PathGuard.IsPathInside(p, repoPath) &&
                    (string.IsNullOrWhiteSpace(app.RootPath) || PathGuard.IsPathInside(p, app.RootPath)))
                ?? throw new ActionValidationException($"No .sln, .slnx, or .csproj file was found under '{repoPath}'.");
        }

        var vs = await _toolDetector.DetectSingleAsync("visualStudio", state, ct).ConfigureAwait(false);
        if (!vs.Available || string.IsNullOrEmpty(vs.ResolvedPath))
        {
            throw new ActionValidationException(vs.Note ?? "Visual Studio was not found. Configure its path in Settings.");
        }

        var psi = new ProcessStartInfo(vs.ResolvedPath) { UseShellExecute = false };
        psi.ArgumentList.Add(targetPath);
        _processStarter.Start(psi);
        return new LaunchActionResult(true, $"Opened '{Path.GetFileName(targetPath)}' in Visual Studio.");
    }

    private async Task<LaunchActionResult> LaunchVsCodeAsync(
        ApplicationRecord app,
        UserState state,
        LaunchActionRequest request,
        CancellationToken ct)
    {
        string targetName;
        string targetPath;
        if (!string.IsNullOrWhiteSpace(request.FolderId))
        {
            (targetName, targetPath) = ResolveProjectFolderOrRootTarget(app, request.FolderId);
        }
        else
        {
            var repo = RequireRepository(app, request.RepositoryId);
            targetName = repo.Name;
            targetPath = RequireExistingDirectory(ResolveRepositoryPath(app, repo, state), $"Repository '{repo.Name}'");
        }

        var code = await _toolDetector.DetectSingleAsync("vsCode", state, ct).ConfigureAwait(false);
        if (!code.Available || string.IsNullOrEmpty(code.ResolvedPath))
        {
            throw new ActionValidationException(code.Note ?? "VS Code (Code.exe) was not found. Configure its path in Settings.");
        }

        var psi = new ProcessStartInfo(code.ResolvedPath) { UseShellExecute = false };
        psi.ArgumentList.Add(targetPath);
        _processStarter.Start(psi);
        return new LaunchActionResult(true, $"Opened '{targetName}' in VS Code.");
    }

    private async Task<LaunchActionResult> LaunchTerminalAsync(
        ApplicationRecord app,
        UserState state,
        LaunchActionRequest request,
        CancellationToken ct)
    {
        string targetPath;
        if (!string.IsNullOrWhiteSpace(request.FolderId))
        {
            (_, targetPath) = ResolveProjectFolderOrRootTarget(app, request.FolderId);
        }
        else
        {
            var repo = RequireRepository(app, request.RepositoryId);
            targetPath = RequireExistingDirectory(ResolveRepositoryPath(app, repo, state), $"Repository '{repo.Name}'");
        }

        var terminal = await _toolDetector.DetectSingleAsync("terminal", state, ct).ConfigureAwait(false);
        if (!terminal.Available || string.IsNullOrEmpty(terminal.ResolvedPath))
        {
            throw new ActionValidationException(terminal.Note ?? "No terminal executable was found.");
        }

        var psi = new ProcessStartInfo(terminal.ResolvedPath)
        {
            UseShellExecute = false,
            WorkingDirectory = targetPath
        };

        if (Path.GetFileName(terminal.ResolvedPath).Equals("wt.exe", StringComparison.OrdinalIgnoreCase))
        {
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(targetPath);
        }
        else if (Path.GetFileName(terminal.ResolvedPath).Contains("powershell", StringComparison.OrdinalIgnoreCase) ||
                 Path.GetFileName(terminal.ResolvedPath).Equals("pwsh.exe", StringComparison.OrdinalIgnoreCase))
        {
            psi.ArgumentList.Add("-NoExit");
        }

        _processStarter.Start(psi);
        return new LaunchActionResult(true, $"Opened terminal in '{targetPath}'.");
    }

    private async Task<LaunchActionResult> LaunchSsmsAsync(
        ApplicationRecord app,
        EnvironmentRecord? env,
        UserState state,
        LaunchActionRequest request,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(request.RepositoryId) && string.IsNullOrWhiteSpace(request.ResourceId))
        {
            var repo = RequireRepository(app, request.RepositoryId);
            var repoPath = RequireExistingDirectory(ResolveRepositoryPath(app, repo, state), $"Repository '{repo.Name}'");

            var repoSsms = await _toolDetector.DetectSingleAsync("ssms", state, ct).ConfigureAwait(false);
            if (!repoSsms.Available || string.IsNullOrEmpty(repoSsms.ResolvedPath))
            {
                throw new ActionValidationException(repoSsms.Note ?? "SSMS (Ssms.exe) was not found. Configure its path in Settings.");
            }

            var targetFile = Directory.EnumerateFiles(repoPath, "*.ssmssln", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(repoPath, "*.sql", SearchOption.AllDirectories))
                .FirstOrDefault(p =>
                    !IsIgnoredBuildPath(p) &&
                    PathGuard.IsPathInside(p, repoPath) &&
                    (string.IsNullOrWhiteSpace(app.RootPath) || PathGuard.IsPathInside(p, app.RootPath)));

            var repoPsi = new ProcessStartInfo(repoSsms.ResolvedPath)
            {
                UseShellExecute = false,
                WorkingDirectory = repoPath
            };
            if (!string.IsNullOrEmpty(targetFile))
            {
                repoPsi.ArgumentList.Add(targetFile);
            }
            _processStarter.Start(repoPsi);
            return new LaunchActionResult(
                true,
                targetFile is not null
                    ? $"Opened '{Path.GetFileName(targetFile)}' in SSMS."
                    : $"Opened SSMS for repository '{repo.Name}'.");
        }

        var resource = RequireResource(env, request.ResourceId);
        if (env?.IsProduction == true && !request.ConfirmProduction)
        {
            throw new ActionValidationException(
                $"Launching SSMS against PRODUCTION database '{resource.Label}' requires confirmation.",
                409,
                requiresProductionConfirmation: true);
        }

        var server = resource.Fields.GetValueOrDefault("server")?.Trim();
        if (string.IsNullOrWhiteSpace(server))
        {
            throw new ActionValidationException($"SQL resource '{resource.Label}' has no server configured.");
        }

        var ssms = await _toolDetector.DetectSingleAsync("ssms", state, ct).ConfigureAwait(false);
        if (!ssms.Available || string.IsNullOrEmpty(ssms.ResolvedPath))
        {
            throw new ActionValidationException(ssms.Note ?? "SSMS (Ssms.exe) was not found. Configure its path in Settings.");
        }

        var instance = resource.Fields.GetValueOrDefault("instance")?.Trim();
        var port = resource.Fields.GetValueOrDefault("port")?.Trim();
        var database = resource.Fields.GetValueOrDefault("database")?.Trim();
        var auth = resource.Fields.GetValueOrDefault("auth")?.Trim();

        var serverTarget = server;
        if (!string.IsNullOrWhiteSpace(instance))
        {
            serverTarget += $"\\{instance}";
        }
        if (!string.IsNullOrWhiteSpace(port))
        {
            serverTarget += $",{port}";
        }

        var psi = new ProcessStartInfo(ssms.ResolvedPath) { UseShellExecute = false };
        psi.ArgumentList.Add("-S");
        psi.ArgumentList.Add(serverTarget);
        if (!string.IsNullOrWhiteSpace(database))
        {
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(database);
        }
        if (string.IsNullOrWhiteSpace(auth) || auth.Equals("windows", StringComparison.OrdinalIgnoreCase))
        {
            psi.ArgumentList.Add("-E");
        }

        _processStarter.Start(psi);
        return new LaunchActionResult(true, $"Launched SSMS for {serverTarget}.");
    }

    private async Task<LaunchActionResult> LaunchRdpAsync(
        EnvironmentRecord? env,
        UserState state,
        LaunchActionRequest request,
        CancellationToken ct)
    {
        var resource = RequireResource(env, request.ResourceId);
        if (env?.IsProduction == true && !request.ConfirmProduction)
        {
            throw new ActionValidationException(
                $"Connecting via Remote Desktop to PRODUCTION server '{resource.Label}' requires confirmation.",
                409,
                requiresProductionConfirmation: true);
        }

        var host = resource.Fields.GetValueOrDefault("host")?.Trim();
        if (string.IsNullOrWhiteSpace(host) || host.Any(char.IsWhiteSpace))
        {
            throw new ActionValidationException($"Server resource '{resource.Label}' does not have a valid host name.");
        }

        var rdp = await _toolDetector.DetectSingleAsync("remoteDesktop", state, ct).ConfigureAwait(false);
        if (!rdp.Available || string.IsNullOrEmpty(rdp.ResolvedPath))
        {
            throw new ActionValidationException(rdp.Note ?? "mstsc.exe was not found.");
        }

        var psi = new ProcessStartInfo(rdp.ResolvedPath) { UseShellExecute = false };
        psi.ArgumentList.Add($"/v:{host}");
        _processStarter.Start(psi);
        return new LaunchActionResult(true, $"Launched Remote Desktop to {host}.");
    }

    private async Task<LaunchActionResult> LaunchIisAsync(
        EnvironmentRecord? env,
        UserState state,
        LaunchActionRequest request,
        CancellationToken ct)
    {
        var resource = RequireResource(env, request.ResourceId);
        if (env?.IsProduction == true && !request.ConfirmProduction)
        {
            throw new ActionValidationException(
                $"Opening IIS Manager for PRODUCTION server '{resource.Label}' requires confirmation.",
                409,
                requiresProductionConfirmation: true);
        }

        var host = resource.Fields.GetValueOrDefault("host")?.Trim();
        if (string.IsNullOrWhiteSpace(host) || host.Any(char.IsWhiteSpace))
        {
            throw new ActionValidationException(
                $"Server resource '{resource.Label}' does not have a valid host name for IIS connection.");
        }

        var port = resource.Fields.GetValueOrDefault("port")?.Trim();
        if (!string.IsNullOrWhiteSpace(port) && (!int.TryParse(port, out var portNum) || portNum is < 1 or > 65535))
        {
            throw new ActionValidationException(
                $"Server resource '{resource.Label}' has an invalid IIS management port '{port}'.");
        }

        var iis = await _toolDetector.DetectSingleAsync("iisManager", state, ct).ConfigureAwait(false);
        if (!iis.Available || string.IsNullOrEmpty(iis.ResolvedPath))
        {
            var note = string.IsNullOrWhiteSpace(iis.Note)
                ? "IIS Manager (InetMgr.exe) is not installed."
                : iis.Note;
            throw new ActionValidationException(
                $"{note} Install IIS Management Console or use Remote Desktop as fallback.");
        }

        // InetMgr.exe does not accept a remote server hostname on the command line (only /mmc and /reset),
        // so launch IIS Manager locally and guide the user through Connect to a Server.
        var psi = new ProcessStartInfo(iis.ResolvedPath) { UseShellExecute = false };
        _processStarter.Start(psi);

        var siteName = resource.Fields.GetValueOrDefault("siteName")?.Trim();
        var siteHint = string.IsNullOrWhiteSpace(siteName) ? string.Empty : $", then select site '{siteName}'";
        var isLocalHost = IsLocalHostName(host);

        if (isLocalHost)
        {
            var localNextSteps = string.IsNullOrWhiteSpace(siteName)
                ? "Expand the local server node in the Connections pane."
                : $"Expand the local server node in the Connections pane and select site '{siteName}'.";

            return new LaunchActionResult(
                Launched: true,
                Message: $"Opened local IIS Manager for '{host}'. Automatic site selection is not supported by InetMgr.exe.",
                ServerNameToCopy: host,
                RemoteConnectionEstablished: false,
                RequiresManualCompletion: !string.IsNullOrWhiteSpace(siteName),
                TargetHost: host,
                NextSteps: localNextSteps);
        }

        var portHint = string.IsNullOrWhiteSpace(port) ? " (default WMSVC port 8172)" : $" (WMSVC port {port})";
        var nextSteps =
            $"In IIS Manager: 1) Choose File -> Connect to a Server... (or Connections -> Connect to a Server). " +
            $"2) Enter server name '{host}'{portHint}{siteHint} and complete authentication. " +
            $"If 'Connect to a Server' is unavailable locally, install 'IIS Manager for Remote Administration' or use Remote Desktop.";

        return new LaunchActionResult(
            Launched: true,
            Message: $"Opened local IIS Manager. Automatic remote connection is not supported by InetMgr.exe — finish connecting to '{host}' manually.",
            ServerNameToCopy: host,
            RemoteConnectionEstablished: false,
            RequiresManualCompletion: true,
            TargetHost: host,
            NextSteps: nextSteps);
    }

    private static bool IsLocalHostName(string host)
    {
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("::1", StringComparison.OrdinalIgnoreCase) ||
               host.Equals(".", StringComparison.OrdinalIgnoreCase) ||
               host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }

    public static string ResolveRepositoryPath(RepositoryRecord repo, UserState state)
    {
        if (state.LocalRepositoryPathOverrides.TryGetValue(repo.Id, out var ov) && !string.IsNullOrWhiteSpace(ov))
        {
            return ov.Trim().Trim('"');
        }
        return repo.LocalPath.Trim().Trim('"');
    }

    public static string ResolveRepositoryPath(ApplicationRecord app, RepositoryRecord repo, UserState state)
    {
        var rawPath = ResolveRepositoryPath(repo, state);
        if (string.IsNullOrWhiteSpace(app.RootPath))
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return string.Empty;
            }

            if (!PathGuard.TryNormalizeRootPath(rawPath, out var normalized, out var normError))
            {
                throw new ActionValidationException(normError ?? $"Repository '{repo.Name}' path is invalid.");
            }

            return normalized;
        }

        if (!PathGuard.TryResolveInsideRoot(app.RootPath, rawPath, out var resolved, out var error))
        {
            throw new ActionValidationException(error ?? $"Repository '{repo.Name}' path escapes project root '{app.RootPath}'.");
        }

        return resolved;
    }

    private static string ResolveProjectFolderOrRootPath(ApplicationRecord app, string folderId)
    {
        if (string.Equals(folderId, "__root__", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(app.RootPath))
            {
                throw new ActionValidationException($"Project '{app.Name}' has no root folder configured.");
            }
            if (!PathGuard.TryNormalizeRootPath(app.RootPath, out var root, out var err))
            {
                throw new ActionValidationException(err ?? "Project root folder is invalid.");
            }
            return root;
        }

        var folder = app.Folders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.OrdinalIgnoreCase))
            ?? throw new ActionValidationException("Project folder was not found.", 404);

        if (string.IsNullOrWhiteSpace(app.RootPath))
        {
            if (string.IsNullOrWhiteSpace(folder.LocalPath))
            {
                return string.Empty;
            }
            if (!PathGuard.TryNormalizeRootPath(folder.LocalPath, out var normalized, out var normError))
            {
                throw new ActionValidationException(normError ?? $"Project folder '{folder.Name}' path is invalid.");
            }
            return normalized;
        }

        if (!PathGuard.TryResolveInsideRoot(app.RootPath, folder.LocalPath, out var resolved, out var error))
        {
            throw new ActionValidationException(error ?? $"Project folder '{folder.Name}' escapes project root.");
        }

        return resolved;
    }

    private static (string Name, string FullPath) ResolveProjectFolderOrRootTarget(ApplicationRecord app, string folderId)
    {
        var path = RequireExistingDirectory(ResolveProjectFolderOrRootPath(app, folderId), "Project folder");
        var name = string.Equals(folderId, "__root__", StringComparison.OrdinalIgnoreCase)
            ? app.Name
            : app.Folders.First(f => string.Equals(f.Id, folderId, StringComparison.OrdinalIgnoreCase)).Name;
        return (name, path);
    }

    private static RepositoryRecord RequireRepository(ApplicationRecord app, string? repositoryId)
    {
        if (string.IsNullOrWhiteSpace(repositoryId))
        {
            throw new ActionValidationException("repositoryId is required.");
        }
        return app.Repositories.FirstOrDefault(r => string.Equals(r.Id, repositoryId, StringComparison.OrdinalIgnoreCase))
            ?? throw new ActionValidationException("Repository was not found.", 404);
    }

    private static ResourceRecord RequireResource(EnvironmentRecord? env, string? resourceId)
    {
        if (env is null || string.IsNullOrWhiteSpace(resourceId))
        {
            throw new ActionValidationException("environmentId and resourceId are required.");
        }
        return env.Resources.FirstOrDefault(r => string.Equals(r.Id, resourceId, StringComparison.OrdinalIgnoreCase))
            ?? throw new ActionValidationException("Resource was not found.", 404);
    }

    private static string RequireExistingDirectory(string? path, string label)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ActionValidationException($"{label} has no local folder configured.");
        }
        if (!PathGuard.TryNormalizeRootPath(path, out var full, out var err))
        {
            throw new ActionValidationException(err ?? $"{label} path is invalid.");
        }
        if (!Directory.Exists(full))
        {
            throw new ActionValidationException($"{label} folder does not exist: '{full}'.", 404);
        }
        return full;
    }

    private static bool IsIgnoredBuildPath(string path)
    {
        var parts = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(p => p.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                              p.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                              p.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
                              p.Equals(".git", StringComparison.OrdinalIgnoreCase));
    }
}
