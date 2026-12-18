using System.Text;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Application.Discovery;

/// <summary>
/// Resolves repository README markdown and relative image assets strictly inside repository boundaries.
/// </summary>
public sealed class RepositoryReadmeService : IRepositoryReadmeService
{
    private const long MaxReadmeBytes = 2L * 1024 * 1024;
    private const long MaxAssetBytes = 10L * 1024 * 1024;

    private static readonly string[] ReadmeCandidates =
    [
        "README.md",
        "Readme.md",
        "readme.md",
        "README.markdown",
        "README.txt",
        "README"
    ];

    private static readonly Dictionary<string, string> AllowedImageMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp",
        [".ico"] = "image/x-icon"
    };

    private readonly IDevMasterStore _store;

    public RepositoryReadmeService(IDevMasterStore store)
    {
        _store = store;
    }

    public async Task<ReadmeResult> GetRepositoryReadmeAsync(
        string projectId,
        string repositoryId,
        CancellationToken cancellationToken = default)
    {
        var (repoRoot, errorResult) = await ResolveRepositoryRootAsync(projectId, repositoryId, cancellationToken)
            .ConfigureAwait(false);
        if (errorResult is not null)
        {
            return errorResult;
        }

        try
        {
            foreach (var candidate in ReadmeCandidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!PathGuard.TryResolveInsideRoot(repoRoot!, candidate, out var resolvedFile, out var resolveError))
                {
                    if (resolveError is not null && resolveError.Contains("escapes", StringComparison.OrdinalIgnoreCase))
                    {
                        return new ReadmeResult(false, null, null, null, ReadmeErrorKind.PathEscape, resolveError);
                    }
                    continue;
                }

                if (!File.Exists(resolvedFile))
                {
                    continue;
                }

                var info = new FileInfo(resolvedFile);
                if (info.Length > MaxReadmeBytes)
                {
                    return new ReadmeResult(
                        false,
                        info.Name,
                        candidate,
                        null,
                        ReadmeErrorKind.TooLarge,
                        $"README file '{info.Name}' exceeds the 2 MB preview limit.");
                }

                var content = await File.ReadAllTextAsync(resolvedFile, Encoding.UTF8, cancellationToken)
                    .ConfigureAwait(false);
                var relative = Path.GetRelativePath(repoRoot!, resolvedFile).Replace('\\', '/');

                return new ReadmeResult(true, info.Name, relative, content, ReadmeErrorKind.None, null);
            }

            return new ReadmeResult(
                false,
                null,
                null,
                null,
                ReadmeErrorKind.NotFound,
                "No README file found in the repository root.");
        }
        catch (UnauthorizedAccessException ex)
        {
            return new ReadmeResult(false, null, null, null, ReadmeErrorKind.AccessDenied, ex.Message);
        }
        catch (IOException ex)
        {
            return new ReadmeResult(false, null, null, null, ReadmeErrorKind.IoError, ex.Message);
        }
    }

    public async Task<ReadmeAssetResult> GetReadmeAssetAsync(
        string projectId,
        string repositoryId,
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return new ReadmeAssetResult(false, null, null, null, ReadmeErrorKind.NotFound, "Asset path is required.");
        }

        var cleaned = relativePath.Trim().TrimStart('/');
        var queryIdx = cleaned.IndexOfAny(['?', '#']);
        if (queryIdx >= 0)
        {
            cleaned = cleaned[..queryIdx];
        }

        cleaned = Uri.UnescapeDataString(cleaned);

        var (repoRoot, readmeErr) = await ResolveRepositoryRootAsync(projectId, repositoryId, cancellationToken)
            .ConfigureAwait(false);
        if (readmeErr is not null)
        {
            return new ReadmeAssetResult(false, null, null, null, readmeErr.ErrorKind, readmeErr.Message);
        }

        if (!PathGuard.TryResolveInsideRoot(repoRoot!, cleaned, out var resolvedAsset, out var resolveError))
        {
            return new ReadmeAssetResult(
                false,
                null,
                null,
                null,
                ReadmeErrorKind.PathEscape,
                resolveError ?? "Asset path escapes repository root.");
        }

        var ext = Path.GetExtension(resolvedAsset);
        if (!AllowedImageMimeTypes.TryGetValue(ext, out var mimeType))
        {
            return new ReadmeAssetResult(
                false,
                null,
                null,
                null,
                ReadmeErrorKind.NotFound,
                $"Unsupported README image format '{ext}'.");
        }

        if (!File.Exists(resolvedAsset))
        {
            return new ReadmeAssetResult(false, resolvedAsset, mimeType, null, ReadmeErrorKind.NotFound, "Asset file not found.");
        }

        try
        {
            var info = new FileInfo(resolvedAsset);
            if (info.Length > MaxAssetBytes)
            {
                return new ReadmeAssetResult(false, resolvedAsset, mimeType, null, ReadmeErrorKind.TooLarge, "Image exceeds 10 MB limit.");
            }

            var bytes = await File.ReadAllBytesAsync(resolvedAsset, cancellationToken).ConfigureAwait(false);
            return new ReadmeAssetResult(true, resolvedAsset, mimeType, bytes, ReadmeErrorKind.None, null);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new ReadmeAssetResult(false, resolvedAsset, mimeType, null, ReadmeErrorKind.AccessDenied, ex.Message);
        }
        catch (IOException ex)
        {
            return new ReadmeAssetResult(false, resolvedAsset, mimeType, null, ReadmeErrorKind.IoError, ex.Message);
        }
    }

    private async Task<(string? RepoRoot, ReadmeResult? ErrorResult)> ResolveRepositoryRootAsync(
        string projectId,
        string repositoryId,
        CancellationToken cancellationToken)
    {
        var project = await _store.GetProjectAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (project is null)
        {
            return (null, new ReadmeResult(false, null, null, null, ReadmeErrorKind.NotConfigured, $"Project '{projectId}' was not found."));
        }

        var repo = project.Repositories.FirstOrDefault(r => r.Id.Equals(repositoryId, StringComparison.Ordinal));
        if (repo is null)
        {
            return (null, new ReadmeResult(false, null, null, null, ReadmeErrorKind.NotConfigured, $"Repository '{repositoryId}' was not found."));
        }

        var overrides = await _store.GetRepositoryPathOverridesAsync(cancellationToken).ConfigureAwait(false);
        var effectivePath = overrides.TryGetValue(repo.Id, out var overridePath) && !string.IsNullOrWhiteSpace(overridePath)
            ? overridePath
            : repo.LocalPath;

        if (string.IsNullOrWhiteSpace(effectivePath))
        {
            return (null, new ReadmeResult(false, null, null, null, ReadmeErrorKind.NotConfigured, "Repository local path is not configured."));
        }

        if (!PathGuard.TryNormalizeRootPath(effectivePath, out var normalizedRepoRoot, out var rootErr))
        {
            return (null, new ReadmeResult(false, null, null, null, ReadmeErrorKind.InvalidRoot, rootErr));
        }

        if (!Directory.Exists(normalizedRepoRoot))
        {
            return (null, new ReadmeResult(false, null, null, null, ReadmeErrorKind.NotFound, $"Repository folder '{normalizedRepoRoot}' does not exist."));
        }

        return (normalizedRepoRoot, null);
    }
}
