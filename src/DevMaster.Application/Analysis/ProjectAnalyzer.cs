using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Application.Analysis;

/// <summary>
/// Read-only bounded workspace scanner extracting project runtime/SDK requirements
/// and comparing them against workstation detections.
/// </summary>
public sealed partial class ProjectAnalyzer : IProjectAnalyzer
{
    private const int MaxDepth = 3;
    private const long MaxFileSizeBytes = 512L * 1024;
    private const int MaxVisitedFiles = 200;

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", "bin", "obj", "dist", "build", "out",
        ".next", ".nuxt", ".vs", ".vscode", ".idea", "TestResults", "__pycache__", ".venv", "venv"
    };

    public async Task<ProjectAnalysisReport> AnalyzeAsync(
        string projectPath,
        IReadOnlyList<DetectionResult> detections,
        CancellationToken cancellationToken = default)
    {
        if (!PathGuard.TryNormalizeRootPath(projectPath, out var normalizedRoot, out var err) || !Directory.Exists(normalizedRoot))
        {
            throw new DomainValidationException([err ?? $"Project folder '{projectPath}' does not exist."]);
        }

        var files = DiscoverFiles(normalizedRoot, cancellationToken);
        var detectedRelFiles = files.Select(f => f.RelPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        var techSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var requirements = new List<ProjectRequirement>();
        var warnings = new List<string>();
        var hasSolutionFile = false;

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = file.Name;

            if (name.Equals("global.json", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add(".NET");
                await ParseGlobalJsonAsync(file, requirements, warnings, cancellationToken).ConfigureAwait(false);
            }
            else if (name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add(".NET");
                hasSolutionFile = true;
            }
            else if (name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
                     name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add(".NET");
                await ParseDotNetProjectAsync(file, techSet, requirements, warnings, cancellationToken).ConfigureAwait(false);
            }
            else if (name.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add(".NET");
            }
            else if (name.Equals("package.json", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add("Node.js");
                await ParsePackageJsonAsync(file, techSet, requirements, warnings, cancellationToken).ConfigureAwait(false);
            }
            else if (name.Equals("pnpm-lock.yaml", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add("Node.js");
                techSet.Add("pnpm");
            }
            else if (name.Equals("yarn.lock", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add("Node.js");
                techSet.Add("Yarn");
            }
            else if (name.Equals(".nvmrc", StringComparison.OrdinalIgnoreCase) || name.Equals(".node-version", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add("Node.js");
                var raw = (await File.ReadAllTextAsync(file.FullPath, cancellationToken).ConfigureAwait(false)).Trim();
                var ver = SemverMatcher.ExtractFirstVersion(raw) ?? raw.TrimStart('v');
                if (!string.IsNullOrWhiteSpace(ver))
                {
                    requirements.Add(new ProjectRequirement(
                        Id: $"req-node-{file.RelPath}",
                        ToolId: "node",
                        DisplayName: "Node.js",
                        SourceFile: file.RelPath,
                        RequiredExpression: ver.Contains('.') ? $"^{ver}" : $"{ver}.x",
                        RequiredKind: "semver-range",
                        Explanation: $"{file.RelPath} pins Node.js '{raw}'."));
                }
            }
            else if (name.Equals("angular.json", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add("Angular");
                requirements.Add(new ProjectRequirement(
                    Id: $"req-angular-cli-{file.RelPath}",
                    ToolId: "angular-cli",
                    DisplayName: "Angular CLI",
                    SourceFile: file.RelPath,
                    RequiredExpression: "*",
                    RequiredKind: "presence",
                    Explanation: $"Angular workspace manifest detected in {file.RelPath}."));
            }
            else if (name.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("docker-compose.yml", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("docker-compose.yaml", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("compose.yaml", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add("Docker");
                requirements.Add(new ProjectRequirement(
                    Id: $"req-docker-{file.RelPath}",
                    ToolId: "docker",
                    DisplayName: "Docker CLI",
                    SourceFile: file.RelPath,
                    RequiredExpression: "*",
                    RequiredKind: "presence",
                    Explanation: $"Container configuration detected in {file.RelPath}."));
            }
            else if (name.Equals("pyproject.toml", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("requirements.txt", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals(".python-version", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add("Python");
                await ParsePythonRequirementAsync(file, requirements, cancellationToken).ConfigureAwait(false);
            }
            else if (name.Equals("Chart.yaml", StringComparison.OrdinalIgnoreCase) || name.Equals("helmfile.yaml", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add("Kubernetes / Helm");
                requirements.Add(new ProjectRequirement($"req-helm-{file.RelPath}", "helm", "Helm", file.RelPath, "*", "presence"));
                requirements.Add(new ProjectRequirement($"req-kubectl-{file.RelPath}", "kubectl", "Kubernetes CLI (kubectl)", file.RelPath, "*", "presence"));
            }
            else if (name.EndsWith(".tf", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add("Terraform");
                requirements.Add(new ProjectRequirement($"req-tf-{file.RelPath}", "terraform", "Terraform", file.RelPath, "*", "presence"));
            }
            else if (name.Equals("pom.xml", StringComparison.OrdinalIgnoreCase) || name.Equals("build.gradle", StringComparison.OrdinalIgnoreCase) || name.Equals("build.gradle.kts", StringComparison.OrdinalIgnoreCase))
            {
                techSet.Add("Java");
                await ParseJavaRequirementAsync(file, requirements, cancellationToken).ConfigureAwait(false);
                if (name.StartsWith("build.gradle", StringComparison.OrdinalIgnoreCase))
                {
                    requirements.Add(new ProjectRequirement($"req-gradle-{file.RelPath}", "gradle", "Gradle", file.RelPath, "*", "presence"));
                }
            }
        }

        if (techSet.Contains("Node.js") && !requirements.Any(r => r.ToolId.Equals("node", StringComparison.OrdinalIgnoreCase)))
        {
            var pkgFile = detectedRelFiles.FirstOrDefault(f => Path.GetFileName(f).Equals("package.json", StringComparison.OrdinalIgnoreCase)) ?? "package.json";
            requirements.Add(new ProjectRequirement(
                Id: $"req-node-presence-{pkgFile}",
                ToolId: "node",
                DisplayName: "Node.js",
                SourceFile: pkgFile,
                RequiredExpression: "*",
                RequiredKind: "presence",
                Explanation: $"Node.js manifest detected at {pkgFile}."));
        }

        if ((hasSolutionFile || techSet.Contains(".NET")) && !requirements.Any(r => r.ToolId.Equals("dotnet", StringComparison.OrdinalIgnoreCase)))
        {
            var slnFile = detectedRelFiles.FirstOrDefault(f =>
                f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) ?? ".";
            requirements.Add(new ProjectRequirement(
                Id: $"req-dotnet-presence-{slnFile}",
                ToolId: "dotnet",
                DisplayName: ".NET SDK",
                SourceFile: slnFile,
                RequiredExpression: "*",
                RequiredKind: "presence",
                Explanation: $".NET project or solution detected at {slnFile}."));
        }

        // Deduplicate by requirement id
        var deduped = requirements
            .GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        var checks = deduped.Select(r => EvaluateRequirement(r, detections)).ToList();
        var ready = checks.All(c => c.Status == RequirementStatus.Satisfied);

        return new ProjectAnalysisReport(
            ProjectPath: normalizedRoot,
            ProjectName: new DirectoryInfo(normalizedRoot).Name,
            AnalyzedAt: DateTimeOffset.UtcNow.ToString("O"),
            DetectedFiles: detectedRelFiles,
            Technologies: techSet.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
            Requirements: deduped,
            Checks: checks,
            Ready: ready,
            Warnings: warnings);
    }

    private static async Task ParseGlobalJsonAsync(
        DiscoveredFileInfo file,
        List<ProjectRequirement> requirements,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        try
        {
            var raw = await File.ReadAllTextAsync(file.FullPath, cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("sdk", out var sdk) && sdk.ValueKind == JsonValueKind.Object)
            {
                var ver = sdk.TryGetProperty("version", out var vEl) ? vEl.GetString() : null;
                var rf = sdk.TryGetProperty("rollForward", out var rfEl) ? rfEl.GetString() : "latestPatch";
                var allowPre = !sdk.TryGetProperty("allowPrerelease", out var apEl) || apEl.ValueKind != JsonValueKind.False;

                if (!string.IsNullOrWhiteSpace(ver))
                {
                    requirements.Add(new ProjectRequirement(
                        Id: $"req-dotnet-globaljson-{file.RelPath}",
                        ToolId: "dotnet",
                        DisplayName: ".NET SDK",
                        SourceFile: file.RelPath,
                        RequiredExpression: ver!,
                        RequiredKind: "dotnet-global-json",
                        RollForward: rf ?? "latestPatch",
                        AllowPrerelease: allowPre,
                        Explanation: $"{file.RelPath} pins .NET SDK {ver} (rollForward: {rf ?? "latestPatch"})."));
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not parse {file.RelPath}: {ex.Message}");
        }
    }

    private static async Task ParseDotNetProjectAsync(
        DiscoveredFileInfo file,
        HashSet<string> techSet,
        List<ProjectRequirement> requirements,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        try
        {
            var raw = await File.ReadAllTextAsync(file.FullPath, cancellationToken).ConfigureAwait(false);
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var sr = new StringReader(raw);
            using var xr = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(xr);
            var root = doc.Root;
            if (root is null) return;

            var sdkAttr = root.Attribute("Sdk")?.Value ?? string.Empty;
            if (sdkAttr.Contains("Web", StringComparison.OrdinalIgnoreCase)) techSet.Add("ASP.NET Core");
            if (raw.Contains("<UseWPF>true</UseWPF>", StringComparison.OrdinalIgnoreCase)) techSet.Add("WPF");

            var tfmVals = root.Descendants()
                .Where(e => e.Name.LocalName.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                            e.Name.LocalName.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                .SelectMany(e => e.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var tfm in tfmVals)
            {
                var minSdk = MapTfmToMinSdkRange(tfm);
                if (minSdk is not null)
                {
                    requirements.Add(new ProjectRequirement(
                        Id: $"req-dotnet-tfm-{file.RelPath}-{tfm}",
                        ToolId: "dotnet",
                        DisplayName: ".NET SDK",
                        SourceFile: file.RelPath,
                        RequiredExpression: minSdk,
                        RequiredKind: "dotnet-tfm",
                        Explanation: $"{file.RelPath} targets '{tfm}' requiring .NET SDK {minSdk}."));
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not parse {file.RelPath}: {ex.Message}");
        }
    }

    private static async Task ParsePackageJsonAsync(
        DiscoveredFileInfo file,
        HashSet<string> techSet,
        List<ProjectRequirement> requirements,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        try
        {
            var raw = await File.ReadAllTextAsync(file.FullPath, cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            if (root.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Object)
            {
                if (deps.TryGetProperty("@angular/core", out _)) techSet.Add("Angular");
                if (deps.TryGetProperty("react", out _)) techSet.Add("React");
                if (deps.TryGetProperty("vue", out _)) techSet.Add("Vue");
                if (deps.TryGetProperty("typescript", out _)) techSet.Add("TypeScript");
            }
            if (root.TryGetProperty("devDependencies", out var devDeps) && devDeps.ValueKind == JsonValueKind.Object)
            {
                if (devDeps.TryGetProperty("typescript", out _)) techSet.Add("TypeScript");
                if (devDeps.TryGetProperty("vite", out _)) techSet.Add("Vite");
            }

            if (root.TryGetProperty("engines", out var engines) && engines.ValueKind == JsonValueKind.Object)
            {
                if (engines.TryGetProperty("node", out var nodeEng) && nodeEng.ValueKind == JsonValueKind.String)
                {
                    var expr = nodeEng.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(expr))
                    {
                        requirements.Add(new ProjectRequirement(
                            Id: $"req-node-engine-{file.RelPath}",
                            ToolId: "node",
                            DisplayName: "Node.js",
                            SourceFile: file.RelPath,
                            RequiredExpression: expr,
                            RequiredKind: "semver-range",
                            Explanation: $"{file.RelPath} engines.node specifies '{expr}'."));
                    }
                }
                if (engines.TryGetProperty("npm", out var npmEng) && npmEng.ValueKind == JsonValueKind.String)
                {
                    var expr = npmEng.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(expr))
                    {
                        requirements.Add(new ProjectRequirement(
                            Id: $"req-npm-engine-{file.RelPath}",
                            ToolId: "npm",
                            DisplayName: "npm CLI",
                            SourceFile: file.RelPath,
                            RequiredExpression: expr,
                            RequiredKind: "semver-range"));
                    }
                }
            }

            if (root.TryGetProperty("packageManager", out var pmEl) && pmEl.ValueKind == JsonValueKind.String)
            {
                var pmVal = pmEl.GetString()?.Trim() ?? string.Empty;
                var atIdx = pmVal.IndexOf('@');
                var toolName = (atIdx > 0 ? pmVal[..atIdx] : pmVal).ToLowerInvariant();
                var pmVer = atIdx > 0 ? SemverMatcher.ExtractFirstVersion(pmVal[(atIdx + 1)..]) : null;
                if (toolName is "pnpm" or "yarn" or "npm")
                {
                    requirements.Add(new ProjectRequirement(
                        Id: $"req-pm-{file.RelPath}-{toolName}",
                        ToolId: toolName,
                        DisplayName: toolName,
                        SourceFile: file.RelPath,
                        RequiredExpression: pmVer is not null ? $"^{pmVer}" : "*",
                        RequiredKind: pmVer is not null ? "semver-range" : "presence",
                        Explanation: $"{file.RelPath} declares packageManager '{pmVal}'."));
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not parse {file.RelPath}: {ex.Message}");
        }
    }

    private static string? MapTfmToMinSdkRange(string tfm)
    {
        var lower = tfm.ToLowerInvariant();
        if (lower.StartsWith("net10.0")) return ">=10.0.100";
        if (lower.StartsWith("net9.0")) return ">=9.0.100";
        if (lower.StartsWith("net8.0")) return ">=8.0.100";
        if (lower.StartsWith("net7.0")) return ">=7.0.100";
        if (lower.StartsWith("net6.0")) return ">=6.0.100";
        if (lower.StartsWith("net5.0")) return ">=5.0.100";
        return null;
    }

    private static RequirementCheckRow EvaluateRequirement(
        ProjectRequirement req,
        IReadOnlyList<DetectionResult> detections)
    {
        var explanation = req.Explanation ?? $"{req.SourceFile} declares {req.DisplayName} {req.RequiredExpression}.";
        var detection = detections.FirstOrDefault(d => d.ToolId.Equals(req.ToolId, StringComparison.OrdinalIgnoreCase));
        if (detection is null || detection.Status == DetectionStatus.Unknown)
        {
            return new RequirementCheckRow(
                req,
                DetectionStatus.Unknown,
                null,
                null,
                RequirementStatus.Unknown,
                detection?.Warnings.FirstOrDefault() ?? $"{req.DisplayName} status is unknown.",
                explanation,
                req.SuggestedResolution ?? $"Verify {req.DisplayName} ({req.RequiredExpression}) is installed and accessible on PATH.");
        }

        if (detection.Status == DetectionStatus.Missing)
        {
            return new RequirementCheckRow(
                req,
                DetectionStatus.Missing,
                null,
                null,
                RequirementStatus.Missing,
                $"{req.DisplayName} is not installed (requires {req.RequiredExpression}).",
                explanation,
                req.SuggestedResolution ?? $"Install {req.DisplayName} to satisfy {req.RequiredExpression}.");
        }

        if (detection.Status == DetectionStatus.Unhealthy)
        {
            return new RequirementCheckRow(
                req,
                DetectionStatus.Unhealthy,
                detection.ActiveVersion,
                detection.ActivePath,
                RequirementStatus.Mismatch,
                detection.Warnings.FirstOrDefault() ?? $"{req.DisplayName} installation is unhealthy.",
                explanation,
                req.SuggestedResolution ?? $"Repair {req.DisplayName} installation.");
        }

        var candidates = req.ToolId.Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? detection.Versions.Where(v => v.Kind == DetectedVersionKind.Sdk).ToList()
            : detection.Versions.ToList();

        if (candidates.Count == 0 && !string.IsNullOrWhiteSpace(detection.ActiveVersion))
        {
            candidates.Add(new DetectedVersion(detection.ActiveVersion!, detection.ActivePath ?? string.Empty, true, DetectedVersionKind.Cli));
        }

        if (candidates.Count == 0)
        {
            return new RequirementCheckRow(
                req,
                detection.Status,
                detection.ActiveVersion,
                detection.ActivePath,
                RequirementStatus.Missing,
                $"No matching {req.DisplayName} version detected (requires {req.RequiredExpression}).",
                explanation,
                req.SuggestedResolution ?? $"Install {req.DisplayName} satisfying {req.RequiredExpression}.");
        }

        var matches = candidates.Where(c => VersionMatches(c.Version, req)).ToList();
        if (matches.Count > 0)
        {
            var preferred = matches.FirstOrDefault(m => m.IsActive)
                ?? matches.OrderByDescending(m => SemverMatcher.ParseSemver(m.Version)).First();

            var offPath = preferred.IsActive ? string.Empty : " (off-PATH / inactive version)";
            return new RequirementCheckRow(
                req,
                detection.Status,
                preferred.Version,
                preferred.Path,
                RequirementStatus.Satisfied,
                $"Matched {preferred.Version}{offPath}",
                explanation,
                preferred.IsActive ? null : $"Add '{preferred.Path}' to PATH or switch active version.");
        }

        var active = candidates.FirstOrDefault(c => c.IsActive) ?? candidates[0];
        return new RequirementCheckRow(
            req,
            detection.Status,
            active.Version,
            active.Path,
            RequirementStatus.Mismatch,
            $"Found {active.Version}, requires {req.RequiredExpression}.",
            explanation,
            req.SuggestedResolution ?? $"Install or activate {req.DisplayName} satisfying {req.RequiredExpression}.");
    }

    private static async Task ParsePythonRequirementAsync(
        DiscoveredFileInfo file,
        List<ProjectRequirement> requirements,
        CancellationToken ct)
    {
        var raw = await File.ReadAllTextAsync(file.FullPath, ct).ConfigureAwait(false);
        string? constraint = null;

        if (file.Name.Equals("pyproject.toml", StringComparison.OrdinalIgnoreCase))
        {
            var match = Regex.Match(raw, @"requires-python\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                constraint = match.Groups[1].Value.Trim();
            }
        }
        else if (file.Name.Equals(".python-version", StringComparison.OrdinalIgnoreCase))
        {
            var ver = SemverMatcher.ExtractFirstVersion(raw.Trim());
            if (!string.IsNullOrWhiteSpace(ver))
            {
                constraint = $"^{ver}";
            }
        }

        if (!string.IsNullOrWhiteSpace(constraint))
        {
            requirements.Add(new ProjectRequirement(
                Id: $"req-python-{file.RelPath}",
                ToolId: "python",
                DisplayName: "Python",
                SourceFile: file.RelPath,
                RequiredExpression: constraint,
                RequiredKind: "semver-range",
                Explanation: $"{file.RelPath} declares Python requirement '{constraint}'."));
        }
        else
        {
            requirements.Add(new ProjectRequirement(
                Id: $"req-python-{file.RelPath}",
                ToolId: "python",
                DisplayName: "Python",
                SourceFile: file.RelPath,
                RequiredExpression: "*",
                RequiredKind: "presence",
                Explanation: $"Python project manifest detected at {file.RelPath} (no explicit Python version constraint declared)."));
        }
    }

    private static async Task ParseJavaRequirementAsync(
        DiscoveredFileInfo file,
        List<ProjectRequirement> requirements,
        CancellationToken ct)
    {
        var raw = await File.ReadAllTextAsync(file.FullPath, ct).ConfigureAwait(false);
        string? majorVer = null;

        if (file.Name.Equals("pom.xml", StringComparison.OrdinalIgnoreCase))
        {
            var match = Regex.Match(raw, @"<(?:java\.version|maven\.compiler\.(?:source|release))>\s*(?:1\.)?(\d+)\s*</", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                majorVer = match.Groups[1].Value;
            }
        }
        else
        {
            var match = Regex.Match(raw, @"(?:JavaLanguageVersion\.of\(|sourceCompatibility\s*=\s*['""]?(?:JavaVersion\.VERSION_)?(?:1\.)?)(\d+)", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                majorVer = match.Groups[1].Value;
            }
        }

        if (!string.IsNullOrWhiteSpace(majorVer))
        {
            requirements.Add(new ProjectRequirement(
                Id: $"req-java-{file.RelPath}",
                ToolId: "java",
                DisplayName: "Java JDK",
                SourceFile: file.RelPath,
                RequiredExpression: $">={majorVer}.0.0",
                RequiredKind: "semver-range",
                Explanation: $"{file.RelPath} targets Java {majorVer}."));
        }
        else
        {
            requirements.Add(new ProjectRequirement(
                Id: $"req-java-{file.RelPath}",
                ToolId: "java",
                DisplayName: "Java JDK",
                SourceFile: file.RelPath,
                RequiredExpression: "*",
                RequiredKind: "presence",
                Explanation: $"Java build manifest detected at {file.RelPath} (no explicit JDK version parsed)."));
        }
    }

    private static bool VersionMatches(string version, ProjectRequirement req) =>
        req.RequiredKind switch
        {
            "presence" => req.RequiredExpression == "*" || SemverMatcher.SatisfiesRange(version, req.RequiredExpression),
            "dotnet-global-json" => SemverMatcher.SatisfiesDotNetGlobalJson(version, req.RequiredExpression, req.RollForward, req.AllowPrerelease),
            _ => SemverMatcher.SatisfiesRange(version, req.RequiredExpression)
        };

    private static List<DiscoveredFileInfo> DiscoverFiles(string rootPath, CancellationToken cancellationToken)
    {
        var files = new List<DiscoveredFileInfo>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootPath, 0));

        while (queue.Count > 0 && files.Count < MaxVisitedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (dir, depth) = queue.Dequeue();

            try
            {
                foreach (var filePath in Directory.EnumerateFiles(dir))
                {
                    if (files.Count >= MaxVisitedFiles) break;
                    var info = new FileInfo(filePath);
                    if (info.Length > MaxFileSizeBytes) continue;
                    var rel = Path.GetRelativePath(rootPath, filePath).Replace('\\', '/');
                    files.Add(new DiscoveredFileInfo(info.Name, filePath, rel));
                }

                if (depth < MaxDepth)
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        var subName = Path.GetFileName(sub);
                        if (SkipDirs.Contains(subName)) continue;
                        if (!PathGuard.TryResolveInsideRoot(rootPath, sub, out var safeSub, out _)) continue;
                        queue.Enqueue((safeSub, depth + 1));
                    }
                }
            }
            catch
            {
                // Best-effort read-only walk
            }
        }

        return files;
    }

    private sealed record DiscoveredFileInfo(string Name, string FullPath, string RelPath);
}
