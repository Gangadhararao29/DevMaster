namespace DevMaster.Core.Validation;

/// <summary>
/// Enforces canonical path normalization, root-folder containment, and symlink/junction escape protection.
/// </summary>
public static class PathGuard
{
    public static bool TryNormalizeRootPath(string? rootPath, out string normalizedRoot, out string? error)
    {
        normalizedRoot = string.Empty;
        error = null;

        var trimmed = rootPath?.Trim().Trim('"') ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            error = "Root folder path is required.";
            return false;
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            error = $"Root folder path '{trimmed}' must be a fully qualified path.";
            return false;
        }

        try
        {
            var candidate = TrimTrailingSeparators(Path.GetFullPath(trimmed));
            if (File.Exists(candidate))
            {
                error = $"Root folder path '{trimmed}' points to a file, not a folder.";
                return false;
            }

            if (TryGetReparsePointAttributes(candidate, out var attrs))
            {
                if ((attrs & FileAttributes.Directory) == 0)
                {
                    error = $"Root folder path '{trimmed}' points to a file, not a folder.";
                    return false;
                }

                try
                {
                    var resolvedTarget = Directory.ResolveLinkTarget(candidate, returnFinalTarget: true);
                    if (resolvedTarget is null)
                    {
                        var info = new DirectoryInfo(candidate);
                        if (info.LinkTarget is not null)
                        {
                            error = $"Root folder path '{trimmed}' points to an unresolvable symbolic link.";
                            return false;
                        }
                    }
                    else if (!Directory.Exists(resolvedTarget.FullName))
                    {
                        error = $"Root folder path '{trimmed}' points to a missing symbolic link target '{resolvedTarget.FullName}'.";
                        return false;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    error = $"Root folder path '{trimmed}' cannot be resolved: {ex.Message}";
                    return false;
                }
            }

            normalizedRoot = candidate;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Root folder path '{trimmed}' is invalid: {ex.Message}";
            return false;
        }
    }

    public static bool TryResolveInsideRoot(
        string rootPath,
        string? candidatePath,
        out string resolvedPath,
        out string? error)
    {
        resolvedPath = string.Empty;
        error = null;

        if (!TryNormalizeRootPath(rootPath, out var normalizedRoot, out var rootError))
        {
            error = rootError;
            return false;
        }

        var trimmedCandidate = candidatePath?.Trim().Trim('"') ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedCandidate))
        {
            error = "Folder path is required.";
            return false;
        }

        if (Path.IsPathRooted(trimmedCandidate) && !Path.IsPathFullyQualified(trimmedCandidate))
        {
            error = $"Path '{trimmedCandidate}' is not allowed because it is a partial rooted path.";
            return false;
        }

        string fullCandidate;
        try
        {
            fullCandidate = Path.IsPathFullyQualified(trimmedCandidate)
                ? TrimTrailingSeparators(Path.GetFullPath(trimmedCandidate))
                : TrimTrailingSeparators(Path.GetFullPath(Path.Combine(normalizedRoot, trimmedCandidate)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Path '{trimmedCandidate}' is invalid: {ex.Message}";
            return false;
        }

        if (!IsSubPathOrEqual(fullCandidate, normalizedRoot))
        {
            error = $"Path '{trimmedCandidate}' escapes the allowed root folder '{normalizedRoot}'.";
            return false;
        }

        var canonicalRoot = ResolveCanonicalDirectoryRoot(normalizedRoot);
        if (HasEscapingSymlink(normalizedRoot, canonicalRoot, fullCandidate, out var symlinkError))
        {
            error = symlinkError;
            return false;
        }

        resolvedPath = fullCandidate;
        return true;
    }

    public static bool IsPathInside(string candidatePath, string rootPath) =>
        TryResolveInsideRoot(rootPath, candidatePath, out _, out _);

    public static bool IsSubPathOrEqual(string candidateFullPath, string rootFullPath)
    {
        var candidate = TrimTrailingSeparators(candidateFullPath);
        var root = TrimTrailingSeparators(rootFullPath);

        if (string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        return candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
    }

    public static string TrimTrailingSeparators(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        var root = Path.GetPathRoot(path);
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.IsNullOrEmpty(root) && trimmed.Length < root.Length)
        {
            return root;
        }

        return trimmed;
    }

    private static string ResolveCanonicalDirectoryRoot(string normalizedRoot)
    {
        var pathRoot = Path.GetPathRoot(normalizedRoot);
        if (string.IsNullOrEmpty(pathRoot))
        {
            return normalizedRoot;
        }

        var relative = Path.GetRelativePath(pathRoot, normalizedRoot);
        if (relative == ".")
        {
            return normalizedRoot;
        }

        var segments = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        var current = pathRoot;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            if (!Directory.Exists(current))
            {
                return normalizedRoot;
            }

            try
            {
                var info = new DirectoryInfo(current);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null)
                {
                    var target = Directory.ResolveLinkTarget(current, returnFinalTarget: true);
                    if (target is not null)
                    {
                        current = TrimTrailingSeparators(Path.GetFullPath(target.FullName));
                    }
                }
            }
            catch
            {
                return normalizedRoot;
            }
        }

        return TrimTrailingSeparators(Path.GetFullPath(current));
    }

    private static bool TryGetReparsePointAttributes(string path, out FileAttributes attributes)
    {
        attributes = default;
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                attributes = attrs;
                return true;
            }
        }
        catch
        {
            // Ignore inaccessible entries.
        }

        return false;
    }

    private static bool HasEscapingSymlink(
        string normalizedRoot,
        string canonicalRoot,
        string fullCandidate,
        out string? error)
    {
        error = null;

        var relative = Path.GetRelativePath(normalizedRoot, fullCandidate);
        if (relative == ".")
        {
            return false;
        }

        var segments = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        var current = normalizedRoot;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);

            var isDir = Directory.Exists(current);
            var isFile = !isDir && File.Exists(current);
            var isReparse = TryGetReparsePointAttributes(current, out var reparseAttrs);
            if (!isDir && !isFile && !isReparse)
            {
                break;
            }

            try
            {
                var treatAsDirectory = isDir || (isReparse && (reparseAttrs & FileAttributes.Directory) != 0);
                FileSystemInfo info = treatAsDirectory ? new DirectoryInfo(current) : new FileInfo(current);
                if (isReparse || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null)
                {
                    FileSystemInfo? finalTarget = treatAsDirectory
                        ? Directory.ResolveLinkTarget(current, returnFinalTarget: true)
                        : File.ResolveLinkTarget(current, returnFinalTarget: true);

                    var resolvedTargetPath = finalTarget?.FullName;
                    if (string.IsNullOrEmpty(resolvedTargetPath) && !string.IsNullOrEmpty(info.LinkTarget))
                    {
                        var parent = Path.GetDirectoryName(current) ?? normalizedRoot;
                        resolvedTargetPath = Path.GetFullPath(Path.Combine(parent, info.LinkTarget));
                    }

                    if (!string.IsNullOrEmpty(resolvedTargetPath))
                    {
                        var fullTarget = TrimTrailingSeparators(Path.GetFullPath(resolvedTargetPath));
                        if (!IsSubPathOrEqual(fullTarget, normalizedRoot) && !IsSubPathOrEqual(fullTarget, canonicalRoot))
                        {
                            error = $"Path '{fullCandidate}' traverses a symbolic link or junction pointing outside '{normalizedRoot}'.";
                            return true;
                        }

                        current = fullTarget;
                    }
                    else if (info.LinkTarget is not null)
                    {
                        error = $"Path '{fullCandidate}' traverses an unresolvable symbolic link.";
                        return true;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = $"Unable to verify path '{current}': {ex.Message}";
                return true;
            }
        }

        return false;
    }
}
