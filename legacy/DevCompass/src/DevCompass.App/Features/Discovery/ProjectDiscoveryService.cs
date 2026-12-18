using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Storage;

namespace DevCompass.App.Features.Discovery;

public sealed record DiscoveredProject(
    string Kind,
    string Name,
    string FilePath,
    string DirectoryPath,
    string? PackageManager,
    IReadOnlyList<string> Scripts,
    bool CanRun,
    string? Note);

public sealed record RepositoryScanResult(
    string RootPath,
    IReadOnlyList<DiscoveredProject> Projects,
    GlobalJsonCheckResult DotNetCheck,
    ToolInfo NodeTool);

public sealed record MasterFolderScanResult(
    string MasterFolderPath,
    string SuggestedAppName,
    string BackendPath,
    string FrontendPath,
    string SqlPath,
    IReadOnlyList<DiscoveredProject> Projects);

public sealed record DiscoveredRepository(
    string Name,
    string LocalPath,
    string RelativePath,
    bool HasGit,
    string GitHubUrl,
    string DefaultBranch,
    string SuggestedType,
    string SuggestedIde,
    IReadOnlyList<DiscoveredProject> Projects);

public sealed record DiscoveredFolder(
    string Name,
    string LocalPath,
    string RelativePath,
    string Kind);

public sealed record ProjectDiscoveryResult(
    string RootPath,
    string SuggestedProjectName,
    IReadOnlyList<DiscoveredRepository> Repositories,
    IReadOnlyList<DiscoveredFolder> Folders);

public sealed partial class ProjectDiscoveryService
{
    public const int MaxScanDepth = 4;

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", "bin", "obj", "node_modules", "dist", "packages"
    };

    private readonly ToolDetector _toolDetector;

    public ProjectDiscoveryService(ToolDetector toolDetector)
    {
        _toolDetector = toolDetector;
    }

    public async Task<RepositoryScanResult> ScanDirectoryAsync(
        string rootPath,
        UserState state,
        CancellationToken cancellationToken = default)
    {
        if (!PathGuard.TryNormalizeRootPath(rootPath, out var fullRoot, out var pathError))
        {
            throw new DirectoryNotFoundException(pathError ?? $"Invalid directory: '{rootPath}'.");
        }

        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"Directory does not exist: '{fullRoot}'.");
        }

        var projects = await Task.Run(
            () => ScanRecursive(fullRoot, fullRoot, depth: 0, excludedSubRoots: null, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        var dotNetCheck = await _toolDetector.CheckGlobalJsonAndDotNetAsync(fullRoot, fullRoot, state, cancellationToken)
            .ConfigureAwait(false);
        var nodeTool = await _toolDetector.DetectSingleAsync("node", state, cancellationToken)
            .ConfigureAwait(false);

        return new RepositoryScanResult(fullRoot, projects, dotNetCheck, nodeTool);
    }

    public async Task<ProjectDiscoveryResult> DiscoverProjectAsync(
        string rootPath,
        CancellationToken cancellationToken = default)
    {
        if (!PathGuard.TryNormalizeRootPath(rootPath, out var fullRoot, out var pathError))
        {
            throw new DirectoryNotFoundException(pathError ?? $"Invalid project root: '{rootPath}'.");
        }

        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"Project root folder does not exist: '{fullRoot}'.");
        }

        return await Task.Run(
            () => DiscoverProjectCore(fullRoot, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<MasterFolderScanResult> ScanMasterFolderAsync(
        string masterFolderPath,
        UserState state,
        CancellationToken cancellationToken = default)
    {
        var scan = await ScanDirectoryAsync(masterFolderPath, state, cancellationToken).ConfigureAwait(false);

        var backendProj = scan.Projects.FirstOrDefault(p => p.Kind is "solution")
            ?? scan.Projects.FirstOrDefault(p => p.Kind is
                "aspnetCore" or "aspnetCoreMvc" or "dotnetWorker" or "dotnetConsole" or
                "dotnetFrameworkMvc" or "dotnetFramework" or "dotnetLibrary" or "dotnetTest" or "dotnetProject");

        var frontendProj = scan.Projects.FirstOrDefault(p => p.Kind is "packageJson");
        var sqlProj = scan.Projects.FirstOrDefault(p => p.Kind is "sqlProject");

        var suggestedName = new DirectoryInfo(scan.RootPath).Name;

        return new MasterFolderScanResult(
            MasterFolderPath: scan.RootPath,
            SuggestedAppName: suggestedName,
            BackendPath: backendProj?.DirectoryPath ?? string.Empty,
            FrontendPath: frontendProj?.DirectoryPath ?? string.Empty,
            SqlPath: sqlProj?.DirectoryPath ?? string.Empty,
            Projects: scan.Projects);
    }

    private static ProjectDiscoveryResult DiscoverProjectCore(string fullRoot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var gitRepoDirs = new List<string>();
        FindGitRepositoriesRecursive(fullRoot, depth: 0, gitRepoDirs, cancellationToken);

        var repoDirs = new List<string>();
        if (gitRepoDirs.Count > 0)
        {
            repoDirs.AddRange(gitRepoDirs.Distinct(StringComparer.OrdinalIgnoreCase));
        }
        else
        {
            // Fallback when no .git directories exist under the project root.
            var directFiles = ScanDirectProjectFiles(fullRoot, fullRoot);
            if (directFiles.Count > 0)
            {
                repoDirs.Add(fullRoot);
            }
            else
            {
                foreach (var childDir in EnumerateSafeSubdirectories(fullRoot))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var childProjects = ScanRecursive(childDir.FullName, childDir.FullName, depth: 0, excludedSubRoots: null, cancellationToken);
                    if (childProjects.Count > 0)
                    {
                        repoDirs.Add(childDir.FullName);
                    }
                }
            }
        }

        var repoDirSet = new HashSet<string>(repoDirs.Select(PathGuard.TrimTrailingSeparators), StringComparer.OrdinalIgnoreCase);

        var discoveredRepos = new List<DiscoveredRepository>();
        foreach (var repoDir in repoDirs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var normalizedRepoDir = PathGuard.TrimTrailingSeparators(repoDir);

            // Exclude nested repository roots when scanning this repository's project files.
            var nestedRepos = repoDirSet
                .Where(other => !string.Equals(other, normalizedRepoDir, StringComparison.OrdinalIgnoreCase) &&
                                PathGuard.IsSubPathOrEqual(other, normalizedRepoDir))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var projects = ScanRecursive(normalizedRepoDir, normalizedRepoDir, depth: 0, nestedRepos, cancellationToken);
            var hasGit = HasGitMarker(normalizedRepoDir);
            var (gitHubUrl, defaultBranch) = hasGit ? ReadGitMetadata(normalizedRepoDir) : (string.Empty, string.Empty);

            var relative = Path.GetRelativePath(fullRoot, normalizedRepoDir);
            var repoName = new DirectoryInfo(normalizedRepoDir).Name;
            var suggestedType = InferSuggestedType(projects);
            var suggestedIde = InferSuggestedIde(projects);

            discoveredRepos.Add(new DiscoveredRepository(
                Name: repoName,
                LocalPath: normalizedRepoDir,
                RelativePath: relative,
                HasGit: hasGit,
                GitHubUrl: gitHubUrl,
                DefaultBranch: defaultBranch,
                SuggestedType: suggestedType,
                SuggestedIde: suggestedIde,
                Projects: projects));
        }

        var discoveredFolders = new List<DiscoveredFolder>();
        if (!repoDirSet.Contains(fullRoot))
        {
            foreach (var childDir in EnumerateSafeSubdirectories(fullRoot))
            {
                var childFull = PathGuard.TrimTrailingSeparators(childDir.FullName);
                if (repoDirSet.Contains(childFull))
                {
                    continue;
                }

                // Do not treat parent grouping folders (e.g., "services/" containing "services/api/.git") as standalone folders.
                var containsAnyRepo = repoDirSet.Any(r => PathGuard.IsSubPathOrEqual(r, childFull));
                if (containsAnyRepo)
                {
                    continue;
                }

                discoveredFolders.Add(new DiscoveredFolder(
                    Name: childDir.Name,
                    LocalPath: childFull,
                    RelativePath: Path.GetRelativePath(fullRoot, childFull),
                    Kind: InferFolderKind(childDir.Name)));
            }
        }

        return new ProjectDiscoveryResult(
            RootPath: fullRoot,
            SuggestedProjectName: new DirectoryInfo(fullRoot).Name,
            Repositories: discoveredRepos.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            Folders: discoveredFolders.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static void FindGitRepositoriesRecursive(
        string currentDir,
        int depth,
        List<string> results,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (HasGitMarker(currentDir))
        {
            results.Add(PathGuard.TrimTrailingSeparators(currentDir));
        }

        if (depth >= MaxScanDepth)
        {
            return;
        }

        foreach (var subDir in EnumerateSafeSubdirectories(currentDir))
        {
            FindGitRepositoriesRecursive(subDir.FullName, depth + 1, results, cancellationToken);
        }
    }

    private static bool HasGitMarker(string dirPath)
    {
        var gitPath = Path.Combine(dirPath, ".git");
        return Directory.Exists(gitPath) || File.Exists(gitPath);
    }

    private static IEnumerable<DirectoryInfo> EnumerateSafeSubdirectories(string dirPath)
    {
        IEnumerable<DirectoryInfo> dirs;
        try
        {
            dirs = new DirectoryInfo(dirPath).EnumerateDirectories();
        }
        catch (UnauthorizedAccessException)
        {
            yield break;
        }
        catch (IOException)
        {
            yield break;
        }

        foreach (var dir in dirs)
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0 || dir.LinkTarget is not null)
            {
                continue;
            }

            if (SkippedDirectories.Contains(dir.Name))
            {
                continue;
            }

            yield return dir;
        }
    }

    private static (string GitHubUrl, string DefaultBranch) ReadGitMetadata(string repoDir)
    {
        var gitHubUrl = string.Empty;
        var defaultBranch = string.Empty;

        var gitDir = Path.Combine(repoDir, ".git");
        if (!Directory.Exists(gitDir))
        {
            return (gitHubUrl, defaultBranch);
        }

        var headPath = Path.Combine(gitDir, "HEAD");
        if (File.Exists(headPath))
        {
            try
            {
                var headText = File.ReadAllText(headPath).Trim();
                const string refPrefix = "ref: refs/heads/";
                if (headText.StartsWith(refPrefix, StringComparison.Ordinal))
                {
                    defaultBranch = headText[refPrefix.Length..].Trim();
                }
            }
            catch
            {
                // Best effort only.
            }
        }

        var configPath = Path.Combine(gitDir, "config");
        if (File.Exists(configPath))
        {
            try
            {
                var lines = File.ReadAllLines(configPath);
                var inOriginSection = false;
                string? firstRemoteUrl = null;
                string? originUrl = null;

                foreach (var rawLine in lines)
                {
                    var line = rawLine.Trim();
                    if (line.StartsWith('['))
                    {
                        inOriginSection = line.Equals("[remote \"origin\"]", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }

                    if (!line.StartsWith("url", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var eqIdx = line.IndexOf('=');
                    if (eqIdx <= 0)
                    {
                        continue;
                    }

                    var key = line[..eqIdx].Trim();
                    if (!key.Equals("url", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var val = line[(eqIdx + 1)..].Trim();
                    firstRemoteUrl ??= val;
                    if (inOriginSection)
                    {
                        originUrl = val;
                        break;
                    }
                }

                gitHubUrl = NormalizeRemoteUrl(originUrl ?? firstRemoteUrl);
            }
            catch
            {
                // Best effort only.
            }
        }

        return (gitHubUrl, defaultBranch);
    }

    private static string NormalizeRemoteUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return string.Empty;
        }

        var trimmed = rawUrl.Trim();
        if (trimmed.StartsWith("git@github.com:", StringComparison.OrdinalIgnoreCase))
        {
            var repoPart = trimmed["git@github.com:".Length..].TrimStart('/');
            if (repoPart.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            {
                repoPart = repoPart[..^4];
            }
            return $"https://github.com/{repoPart}";
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            if (string.Equals(uri.Scheme, "ssh", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            {
                var path = uri.AbsolutePath.Trim('/');
                if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                {
                    path = path[..^4];
                }
                return $"https://github.com/{path}";
            }

            if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                // Never preserve embedded credentials from git remote URLs.
                var builder = new UriBuilder(uri)
                {
                    UserName = string.Empty,
                    Password = string.Empty
                };
                var clean = builder.Uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
                if (clean.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                {
                    clean = clean[..^4];
                }
                return clean;
            }
        }

        return string.Empty;
    }

    private static string InferSuggestedType(IReadOnlyList<DiscoveredProject> projects)
    {
        if (projects.Count == 0)
        {
            return string.Empty;
        }

        var hasFrontend = projects.Any(p => p.Kind is "packageJson");
        var hasWebApi = projects.Any(p => p.Kind is "aspnetCore" or "aspnetCoreMvc" or "dotnetFrameworkMvc");
        var hasWorker = projects.Any(p => p.Kind is "dotnetWorker");
        var hasSql = projects.Any(p => p.Kind is "sqlProject");
        var hasOtherDotnet = projects.Any(p => p.Kind is "solution" or "dotnetConsole" or "dotnetLibrary" or "dotnetTest" or "dotnetFramework" or "dotnetProject");

        var categoryCount = (hasFrontend ? 1 : 0) + (hasWebApi || hasWorker || hasOtherDotnet ? 1 : 0) + (hasSql ? 1 : 0);
        if (categoryCount > 1)
        {
            // Monorepo / single repository with multiple layers: do not force an artificial UI/API/DB role.
            return string.Empty;
        }

        if (hasFrontend) return "ui";
        if (hasSql) return "database";
        if (hasWebApi) return "api";
        if (hasWorker && !hasOtherDotnet) return "worker";
        return string.Empty;
    }

    private static string InferSuggestedIde(IReadOnlyList<DiscoveredProject> projects)
    {
        if (projects.Any(p => p.Kind is
            "solution" or "aspnetCore" or "aspnetCoreMvc" or "dotnetWorker" or "dotnetConsole" or
            "dotnetLibrary" or "dotnetTest" or "dotnetFrameworkMvc" or "dotnetFramework" or "dotnetProject"))
        {
            return "visualStudio";
        }
        if (projects.Any(p => p.Kind is "sqlProject"))
        {
            return "ssms";
        }
        if (projects.Any(p => p.Kind is "packageJson"))
        {
            return "vsCode";
        }
        return string.Empty;
    }

    private static string InferFolderKind(string name)
    {
        var lower = name.ToLowerInvariant();
        if (lower.Contains("doc")) return "docs";
        if (lower.Contains("script") || lower.Contains("tool")) return "scripts";
        if (lower.Contains("config") || lower.Contains("infra")) return "config";
        return "folder";
    }

    private static List<DiscoveredProject> ScanDirectProjectFiles(string rootPath, string dirPath)
    {
        var results = new List<DiscoveredProject>();
        IEnumerable<FileInfo> files;
        try
        {
            files = new DirectoryInfo(dirPath).EnumerateFiles();
        }
        catch
        {
            return results;
        }

        foreach (var file in files)
        {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }
            var item = InspectProjectFile(file, rootPath, dirPath);
            if (item is not null)
            {
                results.Add(item);
            }
        }
        return results;
    }

    internal static List<DiscoveredProject> ScanRecursive(
        string rootPath,
        string currentDir,
        int depth,
        CancellationToken cancellationToken)
    {
        return ScanRecursive(rootPath, currentDir, depth, excludedSubRoots: null, cancellationToken);
    }

    private static List<DiscoveredProject> ScanRecursive(
        string rootPath,
        string currentDir,
        int depth,
        IReadOnlySet<string>? excludedSubRoots,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var results = new List<DiscoveredProject>();

        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = new DirectoryInfo(currentDir).EnumerateFileSystemInfos();
        }
        catch (UnauthorizedAccessException)
        {
            return results;
        }
        catch (IOException)
        {
            return results;
        }

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.LinkTarget is not null)
            {
                continue;
            }

            if (entry is DirectoryInfo subDir)
            {
                if (depth < MaxScanDepth && !SkippedDirectories.Contains(subDir.Name))
                {
                    var normalizedSub = PathGuard.TrimTrailingSeparators(subDir.FullName);
                    if (excludedSubRoots is not null && excludedSubRoots.Contains(normalizedSub))
                    {
                        continue;
                    }
                    results.AddRange(ScanRecursive(rootPath, subDir.FullName, depth + 1, excludedSubRoots, cancellationToken));
                }
                continue;
            }

            if (entry is not FileInfo file)
            {
                continue;
            }

            var discovered = InspectProjectFile(file, rootPath, currentDir);
            if (discovered is not null)
            {
                results.Add(discovered);
            }
        }

        return results;
    }

    private static DiscoveredProject? InspectProjectFile(FileInfo file, string rootPath, string currentDir)
    {
        var ext = file.Extension;
        if (ext.Equals(".sln", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            return new DiscoveredProject(
                Kind: "solution",
                Name: file.Name,
                FilePath: file.FullName,
                DirectoryPath: file.DirectoryName ?? currentDir,
                PackageManager: null,
                Scripts: [],
                CanRun: false,
                Note: "Open in Visual Studio");
        }

        if (ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            return InspectCsproj(file);
        }

        if (file.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase))
        {
            return InspectPackageJson(file, rootPath);
        }

        if (ext.Equals(".sqlproj", StringComparison.OrdinalIgnoreCase))
        {
            return new DiscoveredProject(
                Kind: "sqlProject",
                Name: file.Name,
                FilePath: file.FullName,
                DirectoryPath: file.DirectoryName ?? currentDir,
                PackageManager: null,
                Scripts: [],
                CanRun: false,
                Note: "SQL Database project");
        }

        return null;
    }

    private static DiscoveredProject InspectCsproj(FileInfo file)
    {
        var dir = file.DirectoryName ?? string.Empty;
        string raw;
        try
        {
            raw = File.ReadAllText(file.FullName);
        }
        catch
        {
            return new DiscoveredProject("dotnetProject", file.Name, file.FullName, dir, null, [], false, "Could not read project file.");
        }

        return ClassifyCsproj(file.Name, file.FullName, dir, raw);
    }

    internal static DiscoveredProject ClassifyCsproj(string fileName, string filePath, string dir, string raw)
    {
        if (TryParseXmlProperties(raw, out var sdkNames, out var outputTypes, out var targetFrameworks, out var hasTargetFrameworkVersion, out var isTestProjectFlag, out var packageIncludes, out var referenceIncludes, out var importProjects))
        {
            var isLegacyMvc = referenceIncludes.Any(r =>
                                  r.Equals("System.Web.Mvc", StringComparison.OrdinalIgnoreCase) ||
                                  r.Equals("Microsoft.AspNet.Mvc", StringComparison.OrdinalIgnoreCase)) ||
                              packageIncludes.Any(p => p.Equals("Microsoft.AspNet.Mvc", StringComparison.OrdinalIgnoreCase));

            if (isLegacyMvc)
            {
                return new DiscoveredProject(
                    Kind: "dotnetFrameworkMvc",
                    Name: fileName,
                    FilePath: filePath,
                    DirectoryPath: dir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: false,
                    Note: "Legacy .NET Framework MVC — open in Visual Studio and press F5.");
            }

            var isTestProject = isTestProjectFlag ||
                                sdkNames.Any(s => StartsWithSdk(s, "MSTest.Sdk")) ||
                                packageIncludes.Any(IsTestPackageName) ||
                                referenceIncludes.Any(IsTestPackageName);

            if (isTestProject)
            {
                return new DiscoveredProject(
                    Kind: "dotnetTest",
                    Name: fileName,
                    FilePath: filePath,
                    DirectoryPath: dir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: false,
                    Note: "Test project (run via Visual Studio Test Explorer or dotnet test).");
            }

            var isLegacyFramework = hasTargetFrameworkVersion ||
                                    importProjects.Any(p => p.Contains("Microsoft.CSharp.targets", StringComparison.OrdinalIgnoreCase) ||
                                                            p.Contains("Microsoft.WebApplication.targets", StringComparison.OrdinalIgnoreCase)) ||
                                    (targetFrameworks.Count > 0 && targetFrameworks.All(IsLegacyNetFrameworkMoniker));

            if (isLegacyFramework)
            {
                return new DiscoveredProject(
                    Kind: "dotnetFramework",
                    Name: fileName,
                    FilePath: filePath,
                    DirectoryPath: dir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: false,
                    Note: "Legacy .NET Framework project — open in Visual Studio and press F5.");
            }

            if (sdkNames.Any(s => StartsWithSdk(s, "Microsoft.NET.Sdk.Web")))
            {
                var isMvc = !string.IsNullOrEmpty(dir) && Directory.Exists(Path.Combine(dir, "Views"));
                return new DiscoveredProject(
                    Kind: isMvc ? "aspnetCoreMvc" : "aspnetCore",
                    Name: fileName,
                    FilePath: filePath,
                    DirectoryPath: dir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: true,
                    Note: isMvc ? "ASP.NET Core MVC" : "ASP.NET Core");
            }

            if (sdkNames.Any(s => StartsWithSdk(s, "Microsoft.NET.Sdk.Worker")))
            {
                return new DiscoveredProject(
                    Kind: "dotnetWorker",
                    Name: fileName,
                    FilePath: filePath,
                    DirectoryPath: dir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: true,
                    Note: ".NET Worker Service");
            }

            if (outputTypes.Any(o => o.Equals("Exe", StringComparison.OrdinalIgnoreCase)))
            {
                return new DiscoveredProject(
                    Kind: "dotnetConsole",
                    Name: fileName,
                    FilePath: filePath,
                    DirectoryPath: dir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: true,
                    Note: ".NET Console application");
            }

            if (sdkNames.Any(s => StartsWithSdk(s, "Microsoft.NET.Sdk")) &&
                (outputTypes.Count == 0 || outputTypes.Any(o => o.Equals("Library", StringComparison.OrdinalIgnoreCase))))
            {
                return new DiscoveredProject(
                    Kind: "dotnetLibrary",
                    Name: fileName,
                    FilePath: filePath,
                    DirectoryPath: dir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: false,
                    Note: "Class library (not directly runnable).");
            }

            return new DiscoveredProject(
                Kind: "dotnetProject",
                Name: fileName,
                FilePath: filePath,
                DirectoryPath: dir,
                PackageManager: null,
                Scripts: [],
                CanRun: false,
                Note: ".NET project (open in Visual Studio)");
        }

        // Fallback string-based classification for malformed XML project files.
        if (raw.Contains("System.Web.Mvc", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("Microsoft.AspNet.Mvc", StringComparison.OrdinalIgnoreCase))
        {
            return new DiscoveredProject(
                Kind: "dotnetFrameworkMvc",
                Name: fileName,
                FilePath: filePath,
                DirectoryPath: dir,
                PackageManager: null,
                Scripts: [],
                CanRun: false,
                Note: "Legacy .NET Framework MVC — open in Visual Studio and press F5.");
        }

        if (raw.Contains("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase))
        {
            return new DiscoveredProject(
                Kind: "dotnetTest",
                Name: fileName,
                FilePath: filePath,
                DirectoryPath: dir,
                PackageManager: null,
                Scripts: [],
                CanRun: false,
                Note: "Test project (run via Visual Studio Test Explorer or dotnet test).");
        }

        if (raw.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase))
        {
            var isMvc = !string.IsNullOrEmpty(dir) && Directory.Exists(Path.Combine(dir, "Views"));
            return new DiscoveredProject(
                Kind: isMvc ? "aspnetCoreMvc" : "aspnetCore",
                Name: fileName,
                FilePath: filePath,
                DirectoryPath: dir,
                PackageManager: null,
                Scripts: [],
                CanRun: true,
                Note: isMvc ? "ASP.NET Core MVC" : "ASP.NET Core");
        }

        if (raw.Contains("Microsoft.NET.Sdk.Worker", StringComparison.OrdinalIgnoreCase))
        {
            return new DiscoveredProject(
                Kind: "dotnetWorker",
                Name: fileName,
                FilePath: filePath,
                DirectoryPath: dir,
                PackageManager: null,
                Scripts: [],
                CanRun: true,
                Note: ".NET Worker Service");
        }

        return new DiscoveredProject(
            Kind: "dotnetProject",
            Name: fileName,
            FilePath: filePath,
            DirectoryPath: dir,
            PackageManager: null,
            Scripts: [],
            CanRun: false,
            Note: ".NET project (open in Visual Studio)");
    }

    private static bool TryParseXmlProperties(
        string raw,
        out List<string> sdkNames,
        out List<string> outputTypes,
        out List<string> targetFrameworks,
        out bool hasTargetFrameworkVersion,
        out bool isTestProjectFlag,
        out List<string> packageIncludes,
        out List<string> referenceIncludes,
        out List<string> importProjects)
    {
        sdkNames = [];
        outputTypes = [];
        targetFrameworks = [];
        hasTargetFrameworkVersion = false;
        isTestProjectFlag = false;
        packageIncludes = [];
        referenceIncludes = [];
        importProjects = [];

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            using var stringReader = new StringReader(raw);
            using var xmlReader = XmlReader.Create(stringReader, settings);
            var doc = XDocument.Load(xmlReader);
            var root = doc.Root;
            if (root is null)
            {
                return false;
            }

            var rootSdk = root.Attribute("Sdk")?.Value?.Trim();
            if (!string.IsNullOrEmpty(rootSdk))
            {
                foreach (var part in rootSdk.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    sdkNames.Add(part);
                }
            }

            foreach (var el in root.Descendants())
            {
                var name = el.Name.LocalName;
                if (name.Equals("Sdk", StringComparison.OrdinalIgnoreCase))
                {
                    var sdkAttr = el.Attribute("Name")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(sdkAttr))
                    {
                        sdkNames.Add(sdkAttr);
                    }
                }
                else if (name.Equals("OutputType", StringComparison.OrdinalIgnoreCase))
                {
                    var val = el.Value.Trim();
                    if (!string.IsNullOrEmpty(val))
                    {
                        outputTypes.Add(val);
                    }
                }
                else if (name.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                         name.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var tfm in el.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        targetFrameworks.Add(tfm);
                    }
                }
                else if (name.Equals("TargetFrameworkVersion", StringComparison.OrdinalIgnoreCase))
                {
                    hasTargetFrameworkVersion = true;
                }
                else if (name.Equals("IsTestProject", StringComparison.OrdinalIgnoreCase))
                {
                    if (bool.TryParse(el.Value.Trim(), out var flag) && flag)
                    {
                        isTestProjectFlag = true;
                    }
                }
                else if (name.Equals("PackageReference", StringComparison.OrdinalIgnoreCase))
                {
                    var inc = el.Attribute("Include")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(inc))
                    {
                        packageIncludes.Add(inc);
                    }
                }
                else if (name.Equals("Reference", StringComparison.OrdinalIgnoreCase))
                {
                    var inc = el.Attribute("Include")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(inc))
                    {
                        var shortName = inc.Split(',')[0].Trim();
                        if (!string.IsNullOrEmpty(shortName))
                        {
                            referenceIncludes.Add(shortName);
                        }
                    }
                }
                else if (name.Equals("Import", StringComparison.OrdinalIgnoreCase))
                {
                    var projAttr = el.Attribute("Project")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(projAttr))
                    {
                        importProjects.Add(projAttr);
                    }
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool StartsWithSdk(string sdkValue, string expectedSdk)
    {
        var baseName = sdkValue.Split('/')[0].Trim();
        return baseName.Equals(expectedSdk, StringComparison.OrdinalIgnoreCase) ||
               baseName.StartsWith(expectedSdk + ".", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTestPackageName(string packageName)
    {
        return packageName.Equals("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase) ||
               packageName.Equals("MSTest.TestFramework", StringComparison.OrdinalIgnoreCase) ||
               packageName.Equals("MSTest.TestAdapter", StringComparison.OrdinalIgnoreCase) ||
               packageName.Equals("MSTest", StringComparison.OrdinalIgnoreCase) ||
               packageName.Equals("NUnit", StringComparison.OrdinalIgnoreCase) ||
               packageName.Equals("NUnit3TestAdapter", StringComparison.OrdinalIgnoreCase) ||
               packageName.Equals("xunit", StringComparison.OrdinalIgnoreCase) ||
               packageName.Equals("xunit.core", StringComparison.OrdinalIgnoreCase) ||
               packageName.Equals("xunit.v3", StringComparison.OrdinalIgnoreCase) ||
               packageName.Equals("TUnit", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLegacyNetFrameworkMoniker(string tfm)
    {
        return LegacyNetFrameworkRegex().IsMatch(tfm.Trim());
    }

    [GeneratedRegex(@"^net[1-4]\d*$", RegexOptions.IgnoreCase)]
    private static partial Regex LegacyNetFrameworkRegex();

    private static DiscoveredProject InspectPackageJson(FileInfo file, string rootPath)
    {
        var dir = file.DirectoryName ?? string.Empty;
        var pm = DetectPackageManager(dir, rootPath);
        var scripts = new List<string>();
        string? note = null;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file.FullName));
            if (doc.RootElement.TryGetProperty("scripts", out var scriptsEl) &&
                scriptsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in scriptsEl.EnumerateObject())
                {
                    if (SafeScriptNameRegex().IsMatch(prop.Name))
                    {
                        scripts.Add(prop.Name);
                    }
                }
            }
        }
        catch (JsonException)
        {
            note = "Could not parse package.json.";
        }

        // Order dev / start first if present.
        var ordered = scripts
            .OrderBy(s => s.Equals("dev", StringComparison.OrdinalIgnoreCase) ? 0
                : s.Equals("start", StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new DiscoveredProject(
            Kind: "packageJson",
            Name: file.Name,
            FilePath: file.FullName,
            DirectoryPath: dir,
            PackageManager: pm,
            Scripts: ordered,
            CanRun: ordered.Count > 0,
            Note: note ?? (ordered.Count == 0 ? "No runnable scripts found in package.json." : null));
    }

    internal static string DetectPackageManager(string projectDir, string rootPath)
    {
        foreach (var dir in new[] { projectDir, rootPath }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            if (File.Exists(Path.Combine(dir, "pnpm-lock.yaml"))) return "pnpm";
            if (File.Exists(Path.Combine(dir, "yarn.lock"))) return "yarn";
        }
        return "npm";
    }

    [GeneratedRegex(@"^[A-Za-z0-9:_.-]+$")]
    public static partial Regex SafeScriptNameRegex();
}
