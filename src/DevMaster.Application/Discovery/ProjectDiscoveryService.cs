using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using Microsoft.Extensions.Logging;

namespace DevMaster.Application.Discovery;

/// <summary>
/// Read-only project discovery service scanning folder layouts, Git repositories,
/// .NET solutions/projects, and package.json runnable scripts inside a root directory.
/// </summary>
public sealed partial class ProjectDiscoveryService : IProjectDiscoveryService
{
    private const int MaxDiscoveryDepth = 4;
    private const int MaxDirectoriesVisited = 500;

    private static readonly HashSet<string> SkipDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".vscode", ".idea", "node_modules", "bin", "obj",
        "dist", "build", "out", "coverage", ".next", ".nuxt", "packages",
        "TestResults", "__pycache__", ".venv", "venv", "target", ".terraform"
    };

    private static readonly HashSet<string> NoiseRootFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".vscode", ".idea", "node_modules", ".github", "tmp", "temp"
    };

    private readonly ILogger<ProjectDiscoveryService> _logger;

    public ProjectDiscoveryService(ILogger<ProjectDiscoveryService> logger)
    {
        _logger = logger;
    }

    public Task<DiscoverySuggestion> DiscoverAsync(string rootPath, CancellationToken cancellationToken = default)
    {
        if (!PathGuard.TryNormalizeRootPath(rootPath, out var normalizedRoot, out var rootError))
        {
            throw new DomainValidationException([rootError ?? "Root path is invalid."]);
        }

        if (!Directory.Exists(normalizedRoot))
        {
            throw new DomainValidationException([$"Root folder '{normalizedRoot}' does not exist."]);
        }

        return Task.Run(() => DiscoverInternal(normalizedRoot, cancellationToken), cancellationToken);
    }

    public Task<IReadOnlyList<DiscoveredProject>> DiscoverRunnableProjectsAsync(
        string rootPath,
        string? subPath = null,
        CancellationToken cancellationToken = default)
    {
        if (!PathGuard.TryNormalizeRootPath(rootPath, out var normalizedRoot, out var rootError))
        {
            throw new DomainValidationException([rootError ?? "Root path is invalid."]);
        }

        var searchRoot = normalizedRoot;
        if (!string.IsNullOrWhiteSpace(subPath))
        {
            if (!PathGuard.TryResolveInsideRoot(normalizedRoot, subPath, out var resolvedSub, out var subError))
            {
                throw new DomainValidationException([subError ?? "Sub-path escapes the project root."]);
            }

            if (Directory.Exists(resolvedSub))
            {
                searchRoot = resolvedSub;
            }
        }

        return Task.Run<IReadOnlyList<DiscoveredProject>>(
            () => ScanRunnableProjects(searchRoot, normalizedRoot, cancellationToken),
            cancellationToken);
    }

    private DiscoverySuggestion DiscoverInternal(string normalizedRoot, CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        var folders = new List<DiscoveredFolder>();
        var repos = new List<DiscoveredRepo>();
        var rootIsGitRepo = Directory.Exists(Path.Combine(normalizedRoot, ".git"));

        var rootDirInfo = new DirectoryInfo(normalizedRoot);
        var suggestedName = string.IsNullOrWhiteSpace(rootDirInfo.Name) ? "Project" : rootDirInfo.Name;

        if (rootIsGitRepo)
        {
            var meta = ReadGitMetadata(normalizedRoot);
            repos.Add(new DiscoveredRepo(
                Id: CreateStableId("repo", normalizedRoot, normalizedRoot),
                Name: suggestedName,
                Type: InferRepoType(normalizedRoot),
                GitHubUrl: meta.RemoteUrl ?? string.Empty,
                DefaultBranch: meta.DefaultBranch ?? "main",
                LocalPath: normalizedRoot,
                SuggestedIde: DetectSuggestedIde(normalizedRoot)));
        }

        try
        {
            foreach (var subDir in rootDirInfo.EnumerateDirectories())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (NoiseRootFolders.Contains(subDir.Name) || SkipDirectories.Contains(subDir.Name))
                {
                    continue;
                }

                if ((subDir.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (!PathGuard.TryResolveInsideRoot(normalizedRoot, subDir.FullName, out _, out var linkErr))
                    {
                        warnings.Add($"Skipped '{subDir.Name}': {linkErr}");
                        continue;
                    }
                }

                var relative = Path.GetRelativePath(normalizedRoot, subDir.FullName).Replace('\\', '/');
                var hasGit = Directory.Exists(Path.Combine(subDir.FullName, ".git"));

                if (hasGit && !rootIsGitRepo)
                {
                    var meta = ReadGitMetadata(subDir.FullName);
                    repos.Add(new DiscoveredRepo(
                        Id: CreateStableId("repo", normalizedRoot, subDir.FullName),
                        Name: subDir.Name,
                        Type: InferRepoType(subDir.FullName),
                        GitHubUrl: meta.RemoteUrl ?? string.Empty,
                        DefaultBranch: meta.DefaultBranch ?? "main",
                        LocalPath: subDir.FullName,
                        SuggestedIde: DetectSuggestedIde(subDir.FullName)));
                }

                folders.Add(new DiscoveredFolder(
                    Id: CreateStableId("fld", normalizedRoot, subDir.FullName),
                    Name: subDir.Name,
                    RelativePath: relative,
                    LocalPath: subDir.FullName,
                    Kind: InferFolderKind(subDir.Name, hasGit)));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Discovery encountered access warning under {RootPath}", normalizedRoot);
            warnings.Add($"Partial folder scan: {ex.Message}");
        }

        var runnableProjects = ScanRunnableProjects(normalizedRoot, normalizedRoot, cancellationToken);

        return new DiscoverySuggestion(
            RootPath: normalizedRoot,
            SuggestedName: suggestedName,
            RootIsGitRepo: rootIsGitRepo,
            Folders: folders.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            Repositories: repos.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            RunnableProjects: runnableProjects,
            Warnings: warnings);
    }

    private List<DiscoveredProject> ScanRunnableProjects(
        string searchRoot,
        string containmentRoot,
        CancellationToken cancellationToken)
    {
        var results = new List<DiscoveredProject>();
        if (!Directory.Exists(searchRoot))
        {
            return results;
        }

        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((searchRoot, 0));
        var visitedDirs = 0;

        while (queue.Count > 0 && visitedDirs < MaxDirectoriesVisited)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (currentDir, depth) = queue.Dequeue();
            visitedDirs++;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(currentDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Skipping unreadable directory {Dir}", currentDir);
                continue;
            }

            foreach (var filePath in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fileName = Path.GetFileName(filePath);
                if (fileName.Equals("package.json", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(InspectPackageJson(new FileInfo(filePath), containmentRoot));
                }
                else if (fileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(InspectCsproj(new FileInfo(filePath)));
                }
            }

            if (depth >= MaxDiscoveryDepth)
            {
                continue;
            }

            try
            {
                foreach (var subDir in Directory.EnumerateDirectories(currentDir))
                {
                    var name = Path.GetFileName(subDir);
                    if (SkipDirectories.Contains(name))
                    {
                        continue;
                    }

                    if (!PathGuard.TryResolveInsideRoot(containmentRoot, subDir, out var safeSub, out _))
                    {
                        continue;
                    }

                    queue.Enqueue((safeSub, depth + 1));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Skipping subdirectories under {Dir}", currentDir);
            }
        }

        return results
            .OrderByDescending(p => p.CanRun)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static DiscoveredProject InspectCsproj(FileInfo file)
    {
        var dir = file.DirectoryName ?? string.Empty;
        var fileName = file.Name;
        var filePath = file.FullName;

        string raw;
        try
        {
            raw = File.ReadAllText(filePath);
        }
        catch
        {
            return new DiscoveredProject(
                Kind: "dotnetProject",
                Name: fileName,
                FilePath: filePath,
                DirectoryPath: dir,
                PackageManager: null,
                Scripts: [],
                CanRun: false,
                Note: "Unable to read .csproj file.");
        }

        if (TryParseXmlProperties(
                raw,
                out var sdkNames,
                out var outputTypes,
                out var targetFrameworks,
                out var hasTargetFrameworkVersion,
                out var isTestFlag,
                out var packageIncludes,
                out var referenceIncludes,
                out var importProjects))
        {
            if (isTestFlag || packageIncludes.Any(IsTestPackageName))
            {
                return new DiscoveredProject(
                    Kind: "dotnetTest",
                    Name: fileName,
                    FilePath: filePath,
                    DirectoryPath: dir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: false,
                    Note: "Test project (run via dotnet test or IDE Test Explorer).");
            }

            if (hasTargetFrameworkVersion || targetFrameworks.Any(IsLegacyNetFrameworkMoniker))
            {
                return new DiscoveredProject(
                    Kind: "netFramework",
                    Name: fileName,
                    FilePath: filePath,
                    DirectoryPath: dir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: false,
                    Note: ".NET Framework project (build/launch in Visual Studio or IIS).");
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

            if (sdkNames.Any(s => StartsWithSdk(s, "Microsoft.NET.Sdk.Razor")) ||
                importProjects.Any(i => i.Contains("Microsoft.WebApplication", StringComparison.OrdinalIgnoreCase)) ||
                referenceIncludes.Any(r => r.Equals("System.Web", StringComparison.OrdinalIgnoreCase)))
            {
                return new DiscoveredProject(
                    Kind: "dotnetWeb",
                    Name: fileName,
                    FilePath: filePath,
                    DirectoryPath: dir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: true,
                    Note: ".NET Web project");
            }

            if (outputTypes.Any(o => o.Equals("WinExe", StringComparison.OrdinalIgnoreCase)))
            {
                return new DiscoveredProject(
                    Kind: "dotnetDesktop",
                    Name: fileName,
                    FilePath: filePath,
                    DirectoryPath: dir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: true,
                    Note: ".NET Desktop App (WinExe)");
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
                    Note: ".NET Console Application");
            }

            return new DiscoveredProject(
                Kind: "dotnetLibrary",
                Name: fileName,
                FilePath: filePath,
                DirectoryPath: dir,
                PackageManager: null,
                Scripts: [],
                CanRun: false,
                Note: "Class library (referenced by host application)");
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
                    if (CommandSecurity.IsSafeScriptName(prop.Name))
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

    public static string DetectPackageManager(string projectDir, string rootPath)
    {
        foreach (var dir in new[] { projectDir, rootPath }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            if (File.Exists(Path.Combine(dir, "pnpm-lock.yaml"))) return "pnpm";
            if (File.Exists(Path.Combine(dir, "yarn.lock"))) return "yarn";
        }
        return "npm";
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
            if (root is null) return false;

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
                    if (!string.IsNullOrEmpty(sdkAttr)) sdkNames.Add(sdkAttr);
                }
                else if (name.Equals("OutputType", StringComparison.OrdinalIgnoreCase))
                {
                    var val = el.Value.Trim();
                    if (!string.IsNullOrEmpty(val)) outputTypes.Add(val);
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
                    if (bool.TryParse(el.Value.Trim(), out var flag) && flag) isTestProjectFlag = true;
                }
                else if (name.Equals("PackageReference", StringComparison.OrdinalIgnoreCase))
                {
                    var inc = el.Attribute("Include")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(inc)) packageIncludes.Add(inc);
                }
                else if (name.Equals("Reference", StringComparison.OrdinalIgnoreCase))
                {
                    var inc = el.Attribute("Include")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(inc))
                    {
                        var shortName = inc.Split(',')[0].Trim();
                        if (!string.IsNullOrEmpty(shortName)) referenceIncludes.Add(shortName);
                    }
                }
                else if (name.Equals("Import", StringComparison.OrdinalIgnoreCase))
                {
                    var projAttr = el.Attribute("Project")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(projAttr)) importProjects.Add(projAttr);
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

    private static bool IsTestPackageName(string packageName) =>
        packageName.Equals("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase) ||
        packageName.Equals("MSTest.TestFramework", StringComparison.OrdinalIgnoreCase) ||
        packageName.Equals("MSTest.TestAdapter", StringComparison.OrdinalIgnoreCase) ||
        packageName.Equals("MSTest", StringComparison.OrdinalIgnoreCase) ||
        packageName.Equals("NUnit", StringComparison.OrdinalIgnoreCase) ||
        packageName.Equals("NUnit3TestAdapter", StringComparison.OrdinalIgnoreCase) ||
        packageName.Equals("xunit", StringComparison.OrdinalIgnoreCase) ||
        packageName.Equals("xunit.core", StringComparison.OrdinalIgnoreCase) ||
        packageName.Equals("xunit.v3", StringComparison.OrdinalIgnoreCase) ||
        packageName.Equals("TUnit", StringComparison.OrdinalIgnoreCase);

    private static bool IsLegacyNetFrameworkMoniker(string tfm) =>
        LegacyNetFrameworkRegex().IsMatch(tfm.Trim());

    [GeneratedRegex(@"^net[1-4]\d*$", RegexOptions.IgnoreCase)]
    private static partial Regex LegacyNetFrameworkRegex();

    private static string DetectSuggestedIde(string directoryPath)
    {
        try
        {
                    if (Directory.EnumerateFiles(directoryPath, "*.sln").Any() ||
                Directory.EnumerateFiles(directoryPath, "*.slnx").Any() ||
                Directory.EnumerateFiles(directoryPath, "*.csproj", SearchOption.TopDirectoryOnly).Any())
            {
                return "visualStudio";
            }

            foreach (var sub in Directory.EnumerateDirectories(directoryPath))
            {
                var name = Path.GetFileName(sub);
                if (SkipDirectories.Contains(name)) continue;
                if (Directory.EnumerateFiles(sub, "*.sln").Any() ||
                    Directory.EnumerateFiles(sub, "*.slnx").Any())
                {
                    return "visualStudio";
                }
            }
        }
        catch
        {
            // Ignore permission issues
        }

        return "vsCode";
    }

    private static string InferRepoType(string directoryPath)
    {
        var name = Path.GetFileName(directoryPath);
        if (name.Contains("database", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("sql", StringComparison.OrdinalIgnoreCase) ||
            System.Text.RegularExpressions.Regex.IsMatch(name, "(^|[-_. ])db($|[-_. ])", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant) ||
            name.Contains("migration", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("schema", StringComparison.OrdinalIgnoreCase))
        {
            return "database";
        }

        if (name.Contains("ui", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("web", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("front", StringComparison.OrdinalIgnoreCase))
        {
            return "frontend";
        }

        if (name.Contains("api", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("server", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("back", StringComparison.OrdinalIgnoreCase))
        {
            return "backend";
        }

        if (Directory.Exists(Path.Combine(directoryPath, "src")) &&
            File.Exists(Path.Combine(directoryPath, "package.json")))
        {
            return "frontend";
        }

        return "other";
    }

    private static string InferFolderKind(string name, bool hasGit)
    {
        if (hasGit) return "folder";
        if (name.Contains("doc", StringComparison.OrdinalIgnoreCase)) return "docs";
        if (name.Contains("script", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("tool", StringComparison.OrdinalIgnoreCase)) return "scripts";
        if (name.Contains("sql", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("db", StringComparison.OrdinalIgnoreCase)) return "database";
        return "folder";
    }

    private static (string? RemoteUrl, string? DefaultBranch) ReadGitMetadata(string repoPath)
    {
        string? remoteUrl = null;
        string? defaultBranch = null;

        try
        {
            var gitDir = Path.Combine(repoPath, ".git");
            var headPath = Path.Combine(gitDir, "HEAD");
            if (File.Exists(headPath))
            {
                var headText = File.ReadAllText(headPath).Trim();
                const string prefix = "ref: refs/heads/";
                if (headText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    defaultBranch = headText[prefix.Length..].Trim();
                }
            }

            var configPath = Path.Combine(gitDir, "config");
            if (File.Exists(configPath))
            {
                var lines = File.ReadAllLines(configPath);
                var inOrigin = false;
                foreach (var rawLine in lines)
                {
                    var line = rawLine.Trim();
                    if (line.StartsWith('['))
                    {
                        inOrigin = line.Equals("[remote \"origin\"]", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }

                    if (inOrigin && line.StartsWith("url", StringComparison.OrdinalIgnoreCase))
                    {
                        var eqIdx = line.IndexOf('=');
                        if (eqIdx >= 0)
                        {
                            remoteUrl = NormalizeGitRemoteUrl(line[(eqIdx + 1)..].Trim());
                            break;
                        }
                    }
                }
            }
        }
        catch
        {
            // Safe fallback
        }

        return (remoteUrl, defaultBranch);
    }

    private static string NormalizeGitRemoteUrl(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return string.Empty;

        if (rawUrl.StartsWith("git@github.com:", StringComparison.OrdinalIgnoreCase))
        {
            var slug = rawUrl["git@github.com:".Length..];
            if (slug.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) slug = slug[..^4];
            return $"https://github.com/{slug}";
        }

        if (Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)))
        {
            var builder = new UriBuilder(uri)
            {
                UserName = string.Empty,
                Password = string.Empty
            };
            var clean = builder.Uri.ToString();
            return clean.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? clean[..^4] : clean;
        }

        return string.Empty;
    }

    private static string CreateStableId(string prefix, string rootPath, string itemPath)
    {
        var relative = Path.GetRelativePath(rootPath, itemPath).Replace('\\', '/');
        var hash = System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes($"{prefix}:{relative.ToLowerInvariant()}"));
        return $"{prefix}-{Convert.ToHexString(hash)[..8].ToLowerInvariant()}";
    }
}
