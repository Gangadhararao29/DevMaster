using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Application.Dependencies;

/// <summary>
/// Read-only dependency parser extracting direct & transitive packages from npm/pnpm/yarn manifests & lockfiles,
/// plus .NET .csproj / Directory.Build.props / Directory.Packages.props (CPM) / packages.lock.json.
/// </summary>
public sealed class ManifestDependencyParser : IManifestDependencyParser
{
    private const int MaxDepth = 3;
    private const long MaxManifestBytes = 5L * 1024 * 1024;
    private const int MaxFiles = 300;

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", "bin", "obj", "dist", "build", "out", ".next", ".nuxt", ".vs"
    };

    public async Task<ProjectDependencyContext> ParseAsync(
        string projectPath,
        CancellationToken cancellationToken = default)
    {
        if (!PathGuard.TryNormalizeRootPath(projectPath, out var normalizedRoot, out var err) || !Directory.Exists(normalizedRoot))
        {
            throw new DomainValidationException([err ?? $"Project folder '{projectPath}' does not exist."]);
        }

        var discovered = DiscoverDependencyFiles(normalizedRoot, cancellationToken);
        var warnings = new List<string>();
        var detectedManifests = new List<string>();
        var detectedLockfiles = new List<string>();
        var missingLockfiles = new List<string>();
        var packageManagers = new HashSet<PackageManagerKind>();

        var manifestDeps = new List<ParsedManifestDependency>();
        var lockfileEntries = new List<ParsedLockfileEntry>();
        var nodeEnginesByDir = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dotnetTfms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directNodeScopesByDir = new Dictionary<string, Dictionary<string, DependencyScope>>(StringComparer.OrdinalIgnoreCase);
        var nodeAuditScopes = new List<NodeAuditScope>();
        var dotnetAuditTargets = new List<DotnetAuditTarget>();

        // 1. Central Package Management (Directory.Packages.props) & Directory.Build.props
        var cpmVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in discovered.Where(f => f.Name.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase)))
        {
            detectedManifests.Add(file.RelPath);
            await ParseCpmPropsAsync(file, cpmVersions, warnings, cancellationToken).ConfigureAwait(false);
        }

        var sharedBuildTfms = new List<string>();
        foreach (var file in discovered.Where(f => f.Name.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase)))
        {
            detectedManifests.Add(file.RelPath);
            await ParseDirectoryBuildPropsAsync(file, sharedBuildTfms, warnings, cancellationToken).ConfigureAwait(false);
        }
        foreach (var tfm in sharedBuildTfms) dotnetTfms.Add(tfm);

        // 2. package.json files
        var packageJsonFiles = discovered.Where(f => f.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var pkgFile in packageJsonFiles)
        {
            detectedManifests.Add(pkgFile.RelPath);
            var parsed = await ParsePackageJsonAsync(pkgFile, warnings, cancellationToken).ConfigureAwait(false);
            packageManagers.Add(parsed.PackageManager);

            if (!string.IsNullOrWhiteSpace(parsed.NodeEngine))
            {
                nodeEnginesByDir[pkgFile.DirRel] = parsed.NodeEngine!;
            }

            manifestDeps.AddRange(parsed.Dependencies);
            var scopeMap = new Dictionary<string, DependencyScope>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in parsed.Dependencies)
            {
                scopeMap[d.Name] = d.Scope;
            }
            directNodeScopesByDir[pkgFile.DirRel] = scopeMap;

            var dirAbs = Path.GetDirectoryName(pkgFile.FullPath) ?? normalizedRoot;
            var lockCandidates = new[]
            {
                ("package-lock.json", PackageManagerKind.Npm),
                ("pnpm-lock.yaml", PackageManagerKind.Pnpm),
                ("yarn.lock", PackageManagerKind.Yarn)
            };

            string? matchedLockRel = null;
            var matchedPm = parsed.PackageManager;
            foreach (var (lockName, pmKind) in lockCandidates)
            {
                var sameDirLock = Path.Combine(dirAbs, lockName);
                var rootLock = Path.Combine(normalizedRoot, lockName);
                if (File.Exists(sameDirLock))
                {
                    matchedLockRel = Path.GetRelativePath(normalizedRoot, sameDirLock).Replace('\\', '/');
                    matchedPm = pmKind;
                    break;
                }
                if (File.Exists(rootLock))
                {
                    matchedLockRel = lockName;
                    matchedPm = pmKind;
                    break;
                }
            }

            if (matchedLockRel is not null)
            {
                nodeAuditScopes.Add(new NodeAuditScope(pkgFile.DirRel, matchedPm, true, matchedLockRel));
            }
            else
            {
                nodeAuditScopes.Add(new NodeAuditScope(pkgFile.DirRel, parsed.PackageManager, false, null));
                missingLockfiles.Add(string.IsNullOrEmpty(pkgFile.DirRel) ? "package-lock.json" : $"{pkgFile.DirRel}/package-lock.json");
            }
        }

        // 3. Node lockfiles
        foreach (var lockFile in discovered.Where(f => f.Name.Equals("package-lock.json", StringComparison.OrdinalIgnoreCase)))
        {
            detectedLockfiles.Add(lockFile.RelPath);
            packageManagers.Add(PackageManagerKind.Npm);
            var parsedLock = await ParsePackageLockJsonAsync(lockFile, directNodeScopesByDir, warnings, cancellationToken).ConfigureAwait(false);
            lockfileEntries.AddRange(parsedLock);
        }

        foreach (var lockFile in discovered.Where(f => f.Name.Equals("pnpm-lock.yaml", StringComparison.OrdinalIgnoreCase)))
        {
            detectedLockfiles.Add(lockFile.RelPath);
            packageManagers.Add(PackageManagerKind.Pnpm);
            var parsedLock = await ParsePnpmLockAsync(lockFile, directNodeScopesByDir, cancellationToken).ConfigureAwait(false);
            lockfileEntries.AddRange(parsedLock);
        }

        foreach (var lockFile in discovered.Where(f => f.Name.Equals("yarn.lock", StringComparison.OrdinalIgnoreCase)))
        {
            detectedLockfiles.Add(lockFile.RelPath);
            packageManagers.Add(PackageManagerKind.Yarn);
            var parsedLock = await ParseYarnLockAsync(lockFile, directNodeScopesByDir, cancellationToken).ConfigureAwait(false);
            lockfileEntries.AddRange(parsedLock);
        }

        // 4. .csproj / .fsproj files
        var dotnetProjects = discovered
            .Where(f => f.Name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var projFile in dotnetProjects)
        {
            detectedManifests.Add(projFile.RelPath);
            packageManagers.Add(PackageManagerKind.NuGet);
            dotnetAuditTargets.Add(new DotnetAuditTarget(projFile.RelPath, [projFile.RelPath]));

            await ParseDotNetProjectAsync(projFile, cpmVersions, sharedBuildTfms, dotnetTfms, manifestDeps, warnings, cancellationToken).ConfigureAwait(false);

            var projDir = Path.GetDirectoryName(projFile.FullPath) ?? normalizedRoot;
            var lockPath = Path.Combine(projDir, "packages.lock.json");
            if (!File.Exists(lockPath))
            {
                missingLockfiles.Add(string.IsNullOrEmpty(projFile.DirRel) ? "packages.lock.json" : $"{projFile.DirRel}/packages.lock.json");
            }
        }

        // 5. packages.lock.json
        foreach (var dotNetLock in discovered.Where(f => f.Name.Equals("packages.lock.json", StringComparison.OrdinalIgnoreCase)))
        {
            detectedLockfiles.Add(dotNetLock.RelPath);
            packageManagers.Add(PackageManagerKind.NuGet);
            var entries = await ParsePackagesLockJsonAsync(dotNetLock, warnings, cancellationToken).ConfigureAwait(false);
            lockfileEntries.AddRange(entries);
        }

        nodeEnginesByDir.TryGetValue(string.Empty, out var rootNodeEngine);
        rootNodeEngine ??= nodeEnginesByDir.Values.FirstOrDefault();

        return new ProjectDependencyContext(
            ProjectPath: normalizedRoot,
            ProjectName: new DirectoryInfo(normalizedRoot).Name,
            PackageManagers: packageManagers.OrderBy(p => p.ToString()).ToList(),
            DetectedManifests: detectedManifests.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            DetectedLockfiles: detectedLockfiles.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            MissingLockfiles: missingLockfiles.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            NodeEngineConstraint: rootNodeEngine,
            NodeEngineConstraintsByDir: nodeEnginesByDir,
            DotnetTargetFrameworks: dotnetTfms.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
            ManifestDependencies: manifestDeps,
            LockfileEntries: lockfileEntries,
            NodeAuditScopes: nodeAuditScopes,
            DotnetAuditTargets: dotnetAuditTargets,
            Warnings: warnings);
    }

    private static async Task<(PackageManagerKind PackageManager, string? NodeEngine, List<ParsedManifestDependency> Dependencies)> ParsePackageJsonAsync(
        DepFileInfo file,
        List<string> warnings,
        CancellationToken ct)
    {
        var list = new List<ParsedManifestDependency>();
        var pm = PackageManagerKind.Npm;
        string? nodeEngine = null;

        try
        {
            var raw = await File.ReadAllTextAsync(file.FullPath, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            if (root.TryGetProperty("packageManager", out var pmEl) && pmEl.ValueKind == JsonValueKind.String)
            {
                var token = pmEl.GetString()?.Trim().ToLowerInvariant() ?? string.Empty;
                if (token.StartsWith("pnpm")) pm = PackageManagerKind.Pnpm;
                else if (token.StartsWith("yarn")) pm = PackageManagerKind.Yarn;
            }
            else
            {
                var dir = Path.GetDirectoryName(file.FullPath) ?? string.Empty;
                if (File.Exists(Path.Combine(dir, "pnpm-lock.yaml"))) pm = PackageManagerKind.Pnpm;
                else if (File.Exists(Path.Combine(dir, "yarn.lock"))) pm = PackageManagerKind.Yarn;
            }

            if (root.TryGetProperty("engines", out var engEl) &&
                engEl.ValueKind == JsonValueKind.Object &&
                engEl.TryGetProperty("node", out var nodeEl) &&
                nodeEl.ValueKind == JsonValueKind.String)
            {
                nodeEngine = nodeEl.GetString()?.Trim();
            }

            void ReadDepObject(string propName, DependencyScope scope)
            {
                if (!root.TryGetProperty(propName, out var obj) || obj.ValueKind != JsonValueKind.Object) return;
                foreach (var prop in obj.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.String) continue;
                    list.Add(new ParsedManifestDependency(
                        Ecosystem: Ecosystem.NodeJs,
                        PackageManager: pm,
                        Name: prop.Name,
                        DeclaredVersion: prop.Value.GetString()?.Trim(),
                        Scope: scope,
                        SourceManifest: file.RelPath,
                        ManifestDir: file.DirRel,
                        NodeEngineConstraint: nodeEngine));
                }
            }

            ReadDepObject("dependencies", DependencyScope.Production);
            ReadDepObject("optionalDependencies", DependencyScope.Production);
            ReadDepObject("devDependencies", DependencyScope.Development);
        }
        catch (Exception ex)
        {
            warnings.Add($"Invalid JSON in {file.RelPath}: {ex.Message}");
        }

        return (pm, nodeEngine, list);
    }

    private static async Task<List<ParsedLockfileEntry>> ParsePackageLockJsonAsync(
        DepFileInfo file,
        IReadOnlyDictionary<string, Dictionary<string, DependencyScope>> directScopesByDir,
        List<string> warnings,
        CancellationToken ct)
    {
        var entries = new List<ParsedLockfileEntry>();
        try
        {
            var raw = await File.ReadAllTextAsync(file.FullPath, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            directScopesByDir.TryGetValue(file.DirRel, out var directScopes);

            if (root.TryGetProperty("packages", out var pkgs) && pkgs.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in pkgs.EnumerateObject())
                {
                    var key = prop.Name;
                    if (string.IsNullOrEmpty(key) || !key.Contains("node_modules/")) continue;
                    if (prop.Value.TryGetProperty("link", out var linkEl) && linkEl.ValueKind == JsonValueKind.True) continue;
                    if (!prop.Value.TryGetProperty("version", out var verEl) || verEl.ValueKind != JsonValueKind.String) continue;

                    var lastNm = key.LastIndexOf("node_modules/", StringComparison.Ordinal);
                    var pkgName = key[(lastNm + "node_modules/".Length)..];
                    if (string.IsNullOrWhiteSpace(pkgName)) continue;

                    var version = verEl.GetString()!;
                    var isTopLevel = key.IndexOf("node_modules/", StringComparison.Ordinal) == lastNm;
                    var isDirect = isTopLevel && (directScopes?.ContainsKey(pkgName) ?? false);
                    var isDev = prop.Value.TryGetProperty("dev", out var devEl) && devEl.ValueKind == JsonValueKind.True;
                    var scope = directScopes is not null && directScopes.TryGetValue(pkgName, out var s)
                        ? s
                        : (isDev ? DependencyScope.Development : DependencyScope.Production);

                    entries.Add(new ParsedLockfileEntry(
                        Ecosystem: Ecosystem.NodeJs,
                        Name: pkgName,
                        ResolvedVersion: version,
                        Classification: isDirect ? DependencyClassification.Direct : DependencyClassification.Transitive,
                        Scope: scope,
                        LockfilePath: file.RelPath,
                        PackageManager: PackageManagerKind.Npm,
                        LockfileDir: file.DirRel));
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not parse {file.RelPath}: {ex.Message}");
        }

        return entries;
    }

    private static async Task<List<ParsedLockfileEntry>> ParsePnpmLockAsync(
        DepFileInfo file,
        IReadOnlyDictionary<string, Dictionary<string, DependencyScope>> directScopesByDir,
        CancellationToken ct)
    {
        var entries = new List<ParsedLockfileEntry>();
        directScopesByDir.TryGetValue(file.DirRel, out var directScopes);

        var lines = await File.ReadAllLinesAsync(file.FullPath, ct).ConfigureAwait(false);
        var inPackages = false;
        foreach (var raw in lines)
        {
            if (raw.StartsWith("packages:", StringComparison.Ordinal)) { inPackages = true; continue; }
            if (inPackages && raw.Length > 0 && !char.IsWhiteSpace(raw[0])) { inPackages = false; }
            if (!inPackages) continue;

            var trimmed = raw.Trim();
            if (!trimmed.StartsWith('\'') && !trimmed.StartsWith('"') && !trimmed.StartsWith('/')) continue;
            trimmed = trimmed.TrimEnd(':').Trim('\'', '"').TrimStart('/');
            var atIdx = trimmed.LastIndexOf('@');
            if (atIdx <= 0) continue;
            var name = trimmed[..atIdx];
            var versionPart = trimmed[(atIdx + 1)..];
            var parenIdx = versionPart.IndexOf('(');
            if (parenIdx > 0) versionPart = versionPart[..parenIdx];

            var isDirect = directScopes?.ContainsKey(name) ?? false;
            var scope = isDirect && directScopes!.TryGetValue(name, out var s) ? s : DependencyScope.Production;

            entries.Add(new ParsedLockfileEntry(
                Ecosystem.NodeJs,
                name,
                versionPart,
                isDirect ? DependencyClassification.Direct : DependencyClassification.Transitive,
                scope,
                file.RelPath,
                PackageManagerKind.Pnpm,
                file.DirRel));
        }

        return entries;
    }

    private static async Task<List<ParsedLockfileEntry>> ParseYarnLockAsync(
        DepFileInfo file,
        IReadOnlyDictionary<string, Dictionary<string, DependencyScope>> directScopesByDir,
        CancellationToken ct)
    {
        var entries = new List<ParsedLockfileEntry>();
        directScopesByDir.TryGetValue(file.DirRel, out var directScopes);
        var lines = await File.ReadAllLinesAsync(file.FullPath, ct).ConfigureAwait(false);

        string? currentPkg = null;
        foreach (var raw in lines)
        {
            if (!raw.StartsWith(' ') && !raw.StartsWith('#') && raw.TrimEnd().EndsWith(':'))
            {
                var spec = raw.Trim().TrimEnd(':').Split(',')[0].Trim().Trim('"');
                var atIdx = spec.LastIndexOf('@');
                currentPkg = atIdx > 0 ? spec[..atIdx] : null;
                continue;
            }

            if (currentPkg is not null && raw.TrimStart().StartsWith("version ", StringComparison.Ordinal))
            {
                var ver = raw.Trim()["version ".Length..].Trim('"', ' ');
                var isDirect = directScopes?.ContainsKey(currentPkg) ?? false;
                var scope = isDirect && directScopes!.TryGetValue(currentPkg, out var s) ? s : DependencyScope.Production;

                entries.Add(new ParsedLockfileEntry(
                    Ecosystem.NodeJs,
                    currentPkg,
                    ver,
                    isDirect ? DependencyClassification.Direct : DependencyClassification.Transitive,
                    scope,
                    file.RelPath,
                    PackageManagerKind.Yarn,
                    file.DirRel));
                currentPkg = null;
            }
        }

        return entries;
    }

    private static async Task ParseCpmPropsAsync(
        DepFileInfo file,
        Dictionary<string, string> cpmVersions,
        List<string> warnings,
        CancellationToken ct)
    {
        try
        {
            var raw = await File.ReadAllTextAsync(file.FullPath, ct).ConfigureAwait(false);
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var sr = new StringReader(raw);
            using var xr = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(xr);
            if (doc.Root is null) return;

            foreach (var el in doc.Root.Descendants())
            {
                if (!el.Name.LocalName.Equals("PackageVersion", StringComparison.OrdinalIgnoreCase)) continue;
                var inc = el.Attribute("Include")?.Value?.Trim();
                var ver = el.Attribute("Version")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(inc) && !string.IsNullOrWhiteSpace(ver))
                {
                    cpmVersions[inc] = ver;
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not parse {file.RelPath}: {ex.Message}");
        }
    }

    private static async Task ParseDirectoryBuildPropsAsync(
        DepFileInfo file,
        List<string> sharedTfms,
        List<string> warnings,
        CancellationToken ct)
    {
        try
        {
            var raw = await File.ReadAllTextAsync(file.FullPath, ct).ConfigureAwait(false);
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var sr = new StringReader(raw);
            using var xr = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(xr);
            var root = doc.Root;
            if (root is null) return;

            var tfms = root.Descendants()
                .Where(e => e.Name.LocalName.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                            e.Name.LocalName.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                .SelectMany(e => e.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var tfm in tfms)
            {
                if (!sharedTfms.Contains(tfm, StringComparer.OrdinalIgnoreCase))
                {
                    sharedTfms.Add(tfm);
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not parse {file.RelPath}: {ex.Message}");
        }
    }

    private static async Task ParseDotNetProjectAsync(
        DepFileInfo file,
        IReadOnlyDictionary<string, string> cpmVersions,
        IReadOnlyList<string> sharedBuildTfms,
        HashSet<string> dotnetTfms,
        List<ParsedManifestDependency> deps,
        List<string> warnings,
        CancellationToken ct)
    {
        try
        {
            var raw = await File.ReadAllTextAsync(file.FullPath, ct).ConfigureAwait(false);
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var sr = new StringReader(raw);
            using var xr = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(xr);
            var root = doc.Root;
            if (root is null) return;

            var projTfms = root.Descendants()
                .Where(e => e.Name.LocalName.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                            e.Name.LocalName.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                .SelectMany(e => e.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (projTfms.Count == 0 && sharedBuildTfms.Count > 0)
            {
                projTfms = sharedBuildTfms.ToList();
            }

            foreach (var tfm in projTfms) dotnetTfms.Add(tfm);

            var projDirAbs = Path.GetDirectoryName(file.FullPath) ?? string.Empty;
            foreach (var el in root.Descendants())
            {
                if (el.Name.LocalName.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase))
                {
                    var refInclude = el.Attribute("Include")?.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(refInclude))
                    {
                        var resolvedRef = Path.GetFullPath(Path.Combine(projDirAbs, refInclude.Replace('\\', Path.DirectorySeparatorChar)));
                        if (!File.Exists(resolvedRef))
                        {
                            warnings.Add($"Missing ProjectReference '{refInclude}' in {file.RelPath}.");
                        }
                    }
                    continue;
                }

                if (!el.Name.LocalName.Equals("PackageReference", StringComparison.OrdinalIgnoreCase)) continue;
                var pkgName = el.Attribute("Include")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(pkgName)) continue;

                var versionAttr = el.Attribute("Version")?.Value?.Trim()
                    ?? el.Attribute("VersionOverride")?.Value?.Trim()
                    ?? el.Elements().FirstOrDefault(x => x.Name.LocalName.Equals("Version", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();

                var centrallyManaged = false;
                if (string.IsNullOrWhiteSpace(versionAttr) && cpmVersions.TryGetValue(pkgName, out var cpmVer))
                {
                    versionAttr = cpmVer;
                    centrallyManaged = true;
                }

                deps.Add(new ParsedManifestDependency(
                    Ecosystem: Ecosystem.DotNet,
                    PackageManager: PackageManagerKind.NuGet,
                    Name: pkgName,
                    DeclaredVersion: versionAttr,
                    Scope: DependencyScope.Production,
                    SourceManifest: file.RelPath,
                    ManifestDir: file.DirRel,
                    CentrallyManaged: centrallyManaged,
                    TargetFrameworks: projTfms));
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not parse {file.RelPath}: {ex.Message}");
        }
    }

    private static async Task<List<ParsedLockfileEntry>> ParsePackagesLockJsonAsync(
        DepFileInfo file,
        List<string> warnings,
        CancellationToken ct)
    {
        var list = new List<ParsedLockfileEntry>();
        try
        {
            var raw = await File.ReadAllTextAsync(file.FullPath, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("dependencies", out var depsObj) || depsObj.ValueKind != JsonValueKind.Object)
            {
                return list;
            }

            foreach (var tfmProp in depsObj.EnumerateObject())
            {
                if (tfmProp.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (var pkgProp in tfmProp.Value.EnumerateObject())
                {
                    var pkgObj = pkgProp.Value;
                    var resolved = pkgObj.TryGetProperty("resolved", out var rEl) && rEl.ValueKind == JsonValueKind.String
                        ? rEl.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(resolved)) continue;

                    var typeStr = pkgObj.TryGetProperty("type", out var tEl) ? tEl.GetString() : "Direct";
                    if (string.Equals(typeStr, "Project", StringComparison.OrdinalIgnoreCase)) continue;
                    var cls = string.Equals(typeStr, "Direct", StringComparison.OrdinalIgnoreCase)
                        ? DependencyClassification.Direct
                        : DependencyClassification.Transitive;

                    list.Add(new ParsedLockfileEntry(
                        Ecosystem.DotNet,
                        pkgProp.Name,
                        resolved!,
                        cls,
                        DependencyScope.Production,
                        file.RelPath,
                        PackageManagerKind.NuGet,
                        file.DirRel));
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not parse {file.RelPath}: {ex.Message}");
        }
        return list;
    }

    private static List<DepFileInfo> DiscoverDependencyFiles(string rootPath, CancellationToken ct)
    {
        var files = new List<DepFileInfo>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootPath, 0));

        while (queue.Count > 0 && files.Count < MaxFiles)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = queue.Dequeue();

            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    var info = new FileInfo(f);
                    if (info.Length > MaxManifestBytes) continue;
                    var name = info.Name;
                    if (name.Equals("package.json", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("package-lock.json", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("pnpm-lock.yaml", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("yarn.lock", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("packages.lock.json", StringComparison.OrdinalIgnoreCase) ||
                        name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
                        name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase))
                    {
                        var rel = Path.GetRelativePath(rootPath, f).Replace('\\', '/');
                        var dirRel = Path.GetDirectoryName(rel)?.Replace('\\', '/') ?? string.Empty;
                        files.Add(new DepFileInfo(name, f, rel, dirRel));
                    }
                }

                if (depth < MaxDepth)
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        if (SkipDirs.Contains(Path.GetFileName(sub))) continue;
                        if (!PathGuard.TryResolveInsideRoot(rootPath, sub, out var safeSub, out _)) continue;
                        queue.Enqueue((safeSub, depth + 1));
                    }
                }
            }
            catch
            {
                // Skip inaccessible directories
            }
        }

        return files;
    }

    private sealed record DepFileInfo(string Name, string FullPath, string RelPath, string DirRel);
}
