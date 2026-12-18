using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Storage;

namespace DevCompass.App.Features.Discovery;

public sealed record RepositoryReadmeResponse(
    string RepositoryId,
    string RepositoryName,
    string FileName,
    string RelativePath,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc,
    bool IsEmpty,
    string Content);

public sealed record RepositoryReadmeAssetResult(
    byte[] Bytes,
    string ContentType,
    string FileName);

public sealed class ReadmeAccessException : Exception
{
    public int StatusCode { get; }
    public string Title { get; }

    public ReadmeAccessException(int statusCode, string title, string message)
        : base(message)
    {
        StatusCode = statusCode;
        Title = title;
    }
}

public sealed class RepositoryReadmeService
{
    private const long MaxReadmeBytes = 2 * 1024 * 1024;
    private const long MaxAssetBytes = 5 * 1024 * 1024;

    private static readonly string[] PreferredReadmeNames =
    [
        "README.md",
        "readme.md",
        "Readme.md"
    ];

    private static readonly Dictionary<string, string> AllowedImageContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".ico"] = "image/x-icon"
    };

    public async Task<RepositoryReadmeResponse> GetReadmeAsync(
        ApplicationRecord app,
        RepositoryRecord repo,
        UserState state,
        string? relativePath,
        CancellationToken cancellationToken = default)
    {
        var repoRoot = ResolveValidatedRepoDirectory(app, repo, state);

        string targetFile;
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            targetFile = DiscoverDefaultReadme(repoRoot, repo.Name);
        }
        else
        {
            targetFile = ResolveRelativeMarkdownFile(app, repoRoot, relativePath);
        }

        // Re-verify canonical containment and symlink safety on the resolved file.
        var relativeToRepo = Path.GetRelativePath(repoRoot, targetFile).Replace('\\', '/');
        if (!PathGuard.TryResolveInsideRoot(repoRoot, relativeToRepo, out var safeFile, out var repoErr))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status403Forbidden,
                "Invalid README path",
                repoErr ?? "README path escapes the repository root.");
        }

        if (!string.IsNullOrWhiteSpace(app.RootPath) &&
            !PathGuard.TryResolveInsideRoot(app.RootPath, safeFile, out _, out var rootErr))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status403Forbidden,
                "Invalid README path",
                rootErr ?? "README path escapes the project root.");
        }

        FileInfo info;
        try
        {
            info = new FileInfo(safeFile);
            if (!info.Exists)
            {
                throw new ReadmeAccessException(
                    StatusCodes.Status404NotFound,
                    "README not found",
                    $"File '{relativeToRepo}' was not found in repository '{repo.Name}'.");
            }
        }
        catch (ReadmeAccessException)
        {
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            throw new ReadmeAccessException(
                StatusCodes.Status403Forbidden,
                "Cannot access README",
                $"Unable to access '{relativeToRepo}': {ex.Message}");
        }

        if (info.Length > MaxReadmeBytes)
        {
            throw new ReadmeAccessException(
                StatusCodes.Status413PayloadTooLarge,
                "README file too large",
                $"'{info.Name}' exceeds the 2 MB viewer limit.");
        }

        string content;
        try
        {
            content = await File.ReadAllTextAsync(safeFile, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new ReadmeAccessException(
                StatusCodes.Status403Forbidden,
                "Cannot read README",
                $"Could not read '{info.Name}': {ex.Message}");
        }

        return new RepositoryReadmeResponse(
            RepositoryId: repo.Id,
            RepositoryName: repo.Name,
            FileName: info.Name,
            RelativePath: relativeToRepo,
            SizeBytes: info.Length,
            LastModifiedUtc: new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
            IsEmpty: string.IsNullOrWhiteSpace(content),
            Content: content);
    }

    public async Task<RepositoryReadmeAssetResult> GetRelativeAssetAsync(
        ApplicationRecord app,
        RepositoryRecord repo,
        UserState state,
        string? relativePath,
        CancellationToken cancellationToken = default)
    {
        var repoRoot = ResolveValidatedRepoDirectory(app, repo, state);
        var normalizedRel = NormalizeSafeRelativeInput(relativePath);

        if (!PathGuard.TryResolveInsideRoot(repoRoot, normalizedRel, out var safeAsset, out var repoErr))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status403Forbidden,
                "Invalid asset path",
                repoErr ?? "Asset path escapes the repository root.");
        }

        if (!string.IsNullOrWhiteSpace(app.RootPath) &&
            !PathGuard.TryResolveInsideRoot(app.RootPath, safeAsset, out _, out var rootErr))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status403Forbidden,
                "Invalid asset path",
                rootErr ?? "Asset path escapes the project root.");
        }

        var ext = Path.GetExtension(safeAsset);
        if (!AllowedImageContentTypes.TryGetValue(ext, out var contentType))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status400BadRequest,
                "Unsupported asset type",
                "Only safe raster image files (.png, .jpg, .jpeg, .gif, .webp, .ico) can be loaded.");
        }

        var info = new FileInfo(safeAsset);
        if (!info.Exists)
        {
            throw new ReadmeAccessException(
                StatusCodes.Status404NotFound,
                "Asset not found",
                "Referenced image asset was not found inside the repository.");
        }

        if (info.Length > MaxAssetBytes)
        {
            throw new ReadmeAccessException(
                StatusCodes.Status413PayloadTooLarge,
                "Asset too large",
                "Referenced image asset exceeds the 5 MB limit.");
        }

        try
        {
            var bytes = await File.ReadAllBytesAsync(safeAsset, cancellationToken).ConfigureAwait(false);
            return new RepositoryReadmeAssetResult(bytes, contentType, info.Name);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new ReadmeAccessException(
                StatusCodes.Status403Forbidden,
                "Cannot read asset",
                $"Could not read image asset: {ex.Message}");
        }
    }

    private static string ResolveValidatedRepoDirectory(
        ApplicationRecord app,
        RepositoryRecord repo,
        UserState state)
    {
        string effectivePath;
        try
        {
            effectivePath = LaunchService.ResolveRepositoryPath(app, repo, state);
        }
        catch (ActionValidationException ex)
        {
            throw new ReadmeAccessException(
                StatusCodes.Status403Forbidden,
                "Invalid repository path",
                ex.Message);
        }

        if (string.IsNullOrWhiteSpace(effectivePath))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status404NotFound,
                "Repository folder not configured",
                $"Repository '{repo.Name}' has no local folder configured.");
        }

        if (!Directory.Exists(effectivePath))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status404NotFound,
                "Repository folder missing",
                $"Repository folder does not exist: '{effectivePath}'.");
        }

        return effectivePath;
    }

    private static string DiscoverDefaultReadme(string repoRoot, string repoName)
    {
        List<string> topLevelFiles;
        try
        {
            topLevelFiles = Directory.EnumerateFiles(repoRoot, "*", SearchOption.TopDirectoryOnly).ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new ReadmeAccessException(
                StatusCodes.Status403Forbidden,
                "Cannot inspect repository",
                $"Unable to enumerate files in repository '{repoName}': {ex.Message}");
        }

        // Exact preference order: README.md -> readme.md -> Readme.md
        foreach (var preferred in PreferredReadmeNames)
        {
            var exact = topLevelFiles.FirstOrDefault(f =>
                string.Equals(Path.GetFileName(f), preferred, StringComparison.Ordinal));
            if (exact is not null)
            {
                return exact;
            }
        }

        // Predictable fallback only for README.md casing variants (e.g. ReadMe.md)
        var caseInsensitive = topLevelFiles.FirstOrDefault(f =>
            string.Equals(Path.GetFileName(f), "README.md", StringComparison.OrdinalIgnoreCase));
        if (caseInsensitive is not null)
        {
            return caseInsensitive;
        }

        throw new ReadmeAccessException(
            StatusCodes.Status404NotFound,
            "README not found",
            $"No README.md file was found in repository '{repoName}'.");
    }

    private static string ResolveRelativeMarkdownFile(
        ApplicationRecord app,
        string repoRoot,
        string relativePath)
    {
        var normalizedRel = NormalizeSafeRelativeInput(relativePath);
        var ext = Path.GetExtension(normalizedRel);
        if (!ext.Equals(".md", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status400BadRequest,
                "Unsupported document type",
                "Only Markdown (.md / .markdown) files inside the repository can be opened in the README viewer.");
        }

        if (!PathGuard.TryResolveInsideRoot(repoRoot, normalizedRel, out var safeFile, out var err))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status403Forbidden,
                "Invalid README path",
                err ?? "Requested document path escapes the repository root.");
        }

        if (!string.IsNullOrWhiteSpace(app.RootPath) &&
            !PathGuard.TryResolveInsideRoot(app.RootPath, safeFile, out _, out var rootErr))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status403Forbidden,
                "Invalid README path",
                rootErr ?? "Requested document path escapes the project root.");
        }

        if (!File.Exists(safeFile))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status404NotFound,
                "Document not found",
                $"Markdown file '{normalizedRel}' was not found inside the repository.");
        }

        return safeFile;
    }

    private static string NormalizeSafeRelativeInput(string? rawPath)
    {
        var trimmed = rawPath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Contains('\0'))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status400BadRequest,
                "Path required",
                "A valid relative path inside the repository is required.");
        }

        var normalized = trimmed.Replace('/', Path.DirectorySeparatorChar).Trim();
        if (Path.IsPathRooted(normalized) ||
            normalized.StartsWith(Path.DirectorySeparatorChar) ||
            normalized.StartsWith(Path.AltDirectorySeparatorChar) ||
            normalized.Contains(':'))
        {
            throw new ReadmeAccessException(
                StatusCodes.Status403Forbidden,
                "Invalid relative path",
                "Absolute or drive-qualified paths are not permitted.");
        }

        return normalized;
    }
}
