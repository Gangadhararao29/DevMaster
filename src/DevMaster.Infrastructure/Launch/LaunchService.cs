using System.Diagnostics;
using System.Text.RegularExpressions;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using Microsoft.Extensions.Logging;

namespace DevMaster.Infrastructure.Launch;

/// <summary>
/// Safely launches IDEs, folders, terminals, URLs, SSMS, RDP, and IIS Manager
/// with strict path containment, URL validation, and production confirmation gates.
/// </summary>
public sealed partial class LaunchService : ILaunchService
{
    private readonly IDevMasterStore _store;
    private readonly ILaunchToolDetector _toolDetector;
    private readonly ILogger<LaunchService> _logger;

    public LaunchService(
        IDevMasterStore store,
        ILaunchToolDetector toolDetector,
        ILogger<LaunchService> logger)
    {
        _store = store;
        _toolDetector = toolDetector;
        _logger = logger;
    }

    public async Task<LaunchActionResult> ExecuteAsync(
        string action,
        LaunchActionRequest request,
        CancellationToken cancellationToken = default)
    {
        var project = await _store.GetProjectAsync(request.ProjectId, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainNotFoundException($"Project '{request.ProjectId}' was not found.");

        EnvironmentRecord? env = null;
        if (!string.IsNullOrWhiteSpace(request.EnvironmentId))
        {
            env = project.Environments.FirstOrDefault(e => e.Id.Equals(request.EnvironmentId, StringComparison.Ordinal))
                ?? throw new DomainNotFoundException($"Environment '{request.EnvironmentId}' was not found.");

            if (env.IsProduction && !request.ConfirmedProduction)
            {
                return new LaunchActionResult(
                    Succeeded: false,
                    RequiresProductionConfirmation: true,
                    Message: $"Confirmation required before launching '{action}' against production environment '{env.Name}'.");
            }
        }

        await _store.TouchProjectOpenedAsync(project.Id, cancellationToken).ConfigureAwait(false);

        return action.Trim().ToLowerInvariant() switch
        {
            "url" => LaunchResourceUrl(env, request),
            "github" => LaunchRepositoryGitHub(project, request),
            "folder" => await LaunchFolderAsync(project, env, request, cancellationToken).ConfigureAwait(false),
            "terminal" => await LaunchTerminalAsync(project, request, cancellationToken).ConfigureAwait(false),
            "ide" => await LaunchIdeAsync(project, request, cancellationToken).ConfigureAwait(false),
            "ssms" => await LaunchSsmsAsync(env, request, cancellationToken).ConfigureAwait(false),
            "rdp" => await LaunchRdpAsync(env, request, cancellationToken).ConfigureAwait(false),
            "iis" => await LaunchIisAsync(cancellationToken).ConfigureAwait(false),
            _ => new LaunchActionResult(false, false, $"Unsupported launch action '{action}'.")
        };
    }

    private LaunchActionResult LaunchResourceUrl(EnvironmentRecord? env, LaunchActionRequest request)
    {
        if (env is null || string.IsNullOrWhiteSpace(request.ResourceId))
        {
            return new LaunchActionResult(false, false, "Environment and resource ID are required to open a URL.");
        }

        var resource = env.Resources.FirstOrDefault(r => r.Id.Equals(request.ResourceId, StringComparison.Ordinal))
            ?? throw new DomainNotFoundException($"Resource '{request.ResourceId}' was not found.");

        resource.Fields.TryGetValue("url", out var url);
        if (string.IsNullOrWhiteSpace(url))
        {
            resource.Fields.TryGetValue("portalUrl", out url);
        }

        if (!CommandSecurity.IsSafeHttpUrl(url))
        {
            return new LaunchActionResult(false, false, "Resource URL must be a valid http:// or https:// address.");
        }

        StartShellUrl(url!);
        return new LaunchActionResult(true, false, $"Opened URL '{url}'.", url);
    }

    private LaunchActionResult LaunchRepositoryGitHub(ProjectRecord project, LaunchActionRequest request)
    {
        var repo = project.Repositories.FirstOrDefault(r => r.Id.Equals(request.RepositoryId, StringComparison.Ordinal))
            ?? throw new DomainNotFoundException($"Repository '{request.RepositoryId}' was not found.");

        if (!CommandSecurity.IsSafeHttpUrl(repo.GitHubUrl))
        {
            return new LaunchActionResult(false, false, $"Repository '{repo.Name}' does not have a valid http(s) remote URL.");
        }

        var targetUrl = repo.GitHubUrl;
        if (!string.IsNullOrWhiteSpace(request.Branch) && targetUrl.Contains("github.com", StringComparison.OrdinalIgnoreCase))
        {
            var trimmed = targetUrl.TrimEnd('/');
            targetUrl = $"{trimmed}/tree/{Uri.EscapeDataString(request.Branch.Trim())}";
        }

        StartShellUrl(targetUrl);
        return new LaunchActionResult(true, false, $"Opened repository page '{targetUrl}'.", targetUrl);
    }

    private async Task<LaunchActionResult> LaunchFolderAsync(
        ProjectRecord project,
        EnvironmentRecord? env,
        LaunchActionRequest request,
        CancellationToken cancellationToken)
    {
        string? rawTarget = null;

        if (!string.IsNullOrWhiteSpace(request.RepositoryId))
        {
            var repo = project.Repositories.FirstOrDefault(r => r.Id.Equals(request.RepositoryId, StringComparison.Ordinal))
                ?? throw new DomainNotFoundException($"Repository '{request.RepositoryId}' was not found.");
            var overrides = await _store.GetRepositoryPathOverridesAsync(cancellationToken).ConfigureAwait(false);
            rawTarget = overrides.TryGetValue(repo.Id, out var over) && !string.IsNullOrWhiteSpace(over) ? over : repo.LocalPath;
        }
        else if (!string.IsNullOrWhiteSpace(request.FolderId))
        {
            var folder = project.Folders.FirstOrDefault(f => f.Id.Equals(request.FolderId, StringComparison.Ordinal))
                ?? throw new DomainNotFoundException($"Folder '{request.FolderId}' was not found.");
            rawTarget = folder.LocalPath;
        }
        else if (env is not null && !string.IsNullOrWhiteSpace(request.ResourceId))
        {
            var res = env.Resources.FirstOrDefault(r => r.Id.Equals(request.ResourceId, StringComparison.Ordinal))
                ?? throw new DomainNotFoundException($"Resource '{request.ResourceId}' was not found.");
            res.Fields.TryGetValue("path", out rawTarget);
            if (string.IsNullOrWhiteSpace(rawTarget))
            {
                res.Fields.TryGetValue("physicalPath", out rawTarget);
            }
        }
        else
        {
            rawTarget = project.RootPath;
        }

        if (string.IsNullOrWhiteSpace(rawTarget))
        {
            return new LaunchActionResult(false, false, "Target folder path is not configured.");
        }

        string safeDir;
        if (env is not null && !string.IsNullOrWhiteSpace(request.ResourceId))
        {
            // Environment server/shared folders may be UNC paths or external deploy targets
            if (!Path.IsPathFullyQualified(rawTarget))
            {
                return new LaunchActionResult(false, false, $"Folder '{rawTarget}' must be a fully qualified path.");
            }
            safeDir = Path.GetFullPath(rawTarget);
        }
        else
        {
            if (!PathGuard.TryResolveInsideRoot(project.RootPath, rawTarget, out safeDir, out var err))
            {
                return new LaunchActionResult(false, false, err ?? "Folder escapes project root.");
            }
        }

        if (!Directory.Exists(safeDir))
        {
            return new LaunchActionResult(false, false, $"Folder '{safeDir}' does not exist on disk.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = "explorer.exe",
            UseShellExecute = false
        };
        psi.ArgumentList.Add(safeDir);
        Process.Start(psi);

        return new LaunchActionResult(true, false, $"Opened Explorer at '{safeDir}'.", safeDir);
    }

    private async Task<LaunchActionResult> LaunchTerminalAsync(
        ProjectRecord project,
        LaunchActionRequest request,
        CancellationToken cancellationToken)
    {
        var workingDir = await ResolveRepoOrRootDirectoryAsync(project, request.RepositoryId, cancellationToken)
            .ConfigureAwait(false);
        if (!Directory.Exists(workingDir))
        {
            return new LaunchActionResult(false, false, $"Directory '{workingDir}' does not exist.");
        }

        var terminalExe = await _toolDetector.ResolveExecutableAsync("terminal", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(terminalExe))
        {
            return new LaunchActionResult(false, false, "No supported terminal executable was found.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = terminalExe,
            WorkingDirectory = workingDir,
            UseShellExecute = false
        };

        var fileName = Path.GetFileName(terminalExe);
        if (fileName.Equals("wt.exe", StringComparison.OrdinalIgnoreCase))
        {
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(workingDir);
        }
        else
        {
            psi.ArgumentList.Add("-NoExit");
        }

        Process.Start(psi);
        return new LaunchActionResult(true, false, $"Opened terminal in '{workingDir}'.", workingDir);
    }

    private async Task<LaunchActionResult> LaunchIdeAsync(
        ProjectRecord project,
        LaunchActionRequest request,
        CancellationToken cancellationToken)
    {
        var repo = project.Repositories.FirstOrDefault(r => r.Id.Equals(request.RepositoryId, StringComparison.Ordinal))
            ?? throw new DomainNotFoundException($"Repository '{request.RepositoryId}' was not found.");

        var overrides = await _store.GetRepositoryPathOverridesAsync(cancellationToken).ConfigureAwait(false);
        var effectivePath = overrides.TryGetValue(repo.Id, out var over) && !string.IsNullOrWhiteSpace(over) ? over : repo.LocalPath;

        if (!PathGuard.TryResolveInsideRoot(project.RootPath, effectivePath, out var safeRepoPath, out var pathErr))
        {
            return new LaunchActionResult(false, false, pathErr ?? "Repository path escapes project root.");
        }

        if (!Directory.Exists(safeRepoPath))
        {
            return new LaunchActionResult(false, false, $"Repository path '{safeRepoPath}' does not exist.");
        }

        var ide = string.IsNullOrWhiteSpace(request.Ide) ? repo.Ide : request.Ide;
        ide = NormalizeIdeKey(ide);

        var toolExe = await _toolDetector.ResolveExecutableAsync(ide, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(toolExe))
        {
            return new LaunchActionResult(false, false, $"IDE '{ide}' is not installed or configured in Settings.");
        }

        var targetArg = safeRepoPath;
        if (ide == "visualStudio")
        {
            var sln = Directory.EnumerateFiles(safeRepoPath, "*.sln", SearchOption.TopDirectoryOnly).FirstOrDefault()
                ?? Directory.EnumerateFiles(safeRepoPath, "*.slnx", SearchOption.TopDirectoryOnly).FirstOrDefault()
                ?? Directory.EnumerateFiles(safeRepoPath, "*.sln", SearchOption.AllDirectories).FirstOrDefault()
                ?? Directory.EnumerateFiles(safeRepoPath, "*.slnx", SearchOption.AllDirectories).FirstOrDefault();
            if (!string.IsNullOrEmpty(sln))
            {
                targetArg = sln;
            }
        }

        var psi = new ProcessStartInfo
        {
            FileName = toolExe,
            WorkingDirectory = safeRepoPath,
            UseShellExecute = false
        };
        psi.ArgumentList.Add(targetArg);
        Process.Start(psi);

        return new LaunchActionResult(true, false, $"Opened '{Path.GetFileName(targetArg)}' in {ide.ToUpperInvariant()}.", targetArg);
    }

    private async Task<LaunchActionResult> LaunchSsmsAsync(
        EnvironmentRecord? env,
        LaunchActionRequest request,
        CancellationToken cancellationToken)
    {
        if (env is null || string.IsNullOrWhiteSpace(request.ResourceId))
        {
            return new LaunchActionResult(false, false, "SQL resource selection is required.");
        }

        var res = env.Resources.FirstOrDefault(r => r.Id.Equals(request.ResourceId, StringComparison.Ordinal))
            ?? throw new DomainNotFoundException($"Resource '{request.ResourceId}' was not found.");

        var ssmsExe = await _toolDetector.ResolveExecutableAsync("ssms", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(ssmsExe))
        {
            return new LaunchActionResult(false, false, "SQL Server Management Studio (Ssms.exe) was not found. Configure its path in Settings.");
        }

        res.Fields.TryGetValue("server", out var server);
        res.Fields.TryGetValue("database", out var database);

        if (string.IsNullOrWhiteSpace(server) || !SafeHostOrServerRegex().IsMatch(server.Trim()))
        {
            return new LaunchActionResult(false, false, "SQL server name is missing or contains invalid characters.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = ssmsExe,
            UseShellExecute = false
        };
        psi.ArgumentList.Add("-S");
        psi.ArgumentList.Add(server.Trim());
        if (!string.IsNullOrWhiteSpace(database))
        {
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(database.Trim());
        }
        psi.ArgumentList.Add("-E");

        Process.Start(psi);
        return new LaunchActionResult(true, false, $"Launched SSMS for '{server.Trim()}'.", server.Trim());
    }

    private async Task<LaunchActionResult> LaunchRdpAsync(
        EnvironmentRecord? env,
        LaunchActionRequest request,
        CancellationToken cancellationToken)
    {
        if (env is null || string.IsNullOrWhiteSpace(request.ResourceId))
        {
            return new LaunchActionResult(false, false, "Server resource selection is required.");
        }

        var res = env.Resources.FirstOrDefault(r => r.Id.Equals(request.ResourceId, StringComparison.Ordinal))
            ?? throw new DomainNotFoundException($"Resource '{request.ResourceId}' was not found.");

        var rdpExe = await _toolDetector.ResolveExecutableAsync("rdp", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(rdpExe))
        {
            return new LaunchActionResult(false, false, "mstsc.exe was not found.");
        }

        res.Fields.TryGetValue("host", out var host);
        if (string.IsNullOrWhiteSpace(host))
        {
            res.Fields.TryGetValue("server", out host);
        }

        if (string.IsNullOrWhiteSpace(host) || !SafeHostOrServerRegex().IsMatch(host.Trim()))
        {
            return new LaunchActionResult(false, false, "Server host name is missing or contains invalid characters.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = rdpExe,
            UseShellExecute = false
        };
        psi.ArgumentList.Add($"/v:{host.Trim()}");
        Process.Start(psi);

        return new LaunchActionResult(true, false, $"Launched Remote Desktop for '{host.Trim()}'.", host.Trim());
    }

    private async Task<LaunchActionResult> LaunchIisAsync(CancellationToken cancellationToken)
    {
        var iisExe = await _toolDetector.ResolveExecutableAsync("iis", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(iisExe))
        {
            return new LaunchActionResult(false, false, "IIS Manager (InetMgr.exe) is not installed on this machine.");
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = iisExe,
            UseShellExecute = false
        });

        return new LaunchActionResult(true, false, "Launched IIS Manager.", iisExe);
    }

    private async Task<string> ResolveRepoOrRootDirectoryAsync(
        ProjectRecord project,
        string? repositoryId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(repositoryId))
        {
            return project.RootPath;
        }

        var repo = project.Repositories.FirstOrDefault(r => r.Id.Equals(repositoryId, StringComparison.Ordinal));
        if (repo is null)
        {
            return project.RootPath;
        }

        var overrides = await _store.GetRepositoryPathOverridesAsync(cancellationToken).ConfigureAwait(false);
        var effective = overrides.TryGetValue(repo.Id, out var over) && !string.IsNullOrWhiteSpace(over) ? over : repo.LocalPath;
        return PathGuard.TryResolveInsideRoot(project.RootPath, effective, out var safePath, out _)
            ? safePath
            : project.RootPath;
    }

    private void StartShellUrl(string url)
    {
        _logger.LogInformation("Opening external HTTP/HTTPS URL {Url}", url);
        Process.Start(new ProcessStartInfo
        {
            FileName = url,
            UseShellExecute = true
        });
    }

    [GeneratedRegex(@"^[A-Za-z0-9._:\\,-]+$")]
    private static partial Regex SafeHostOrServerRegex();

    private static string NormalizeIdeKey(string? ide) =>
        ide?.Trim().ToLowerInvariant() switch
        {
            "vs" or "visualstudio" or "visual studio" => "visualStudio",
            "vscode" or "code" or "vs code" => "vsCode",
            "ssms" => "ssms",
            _ => "vsCode"
        };
}
