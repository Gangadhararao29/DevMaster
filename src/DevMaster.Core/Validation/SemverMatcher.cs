using System.Text.RegularExpressions;
using DevMaster.Core.Models;

namespace DevMaster.Core.Validation;

public sealed record ParsedSemver(
    int Major,
    int Minor,
    int Patch,
    string? Prerelease = null,
    string? Build = null,
    int Revision = 0) : IComparable<ParsedSemver>
{
    public int CompareTo(ParsedSemver? other)
    {
        if (other is null) return 1;
        var cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;
        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;
        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;
        cmp = Revision.CompareTo(other.Revision);
        if (cmp != 0) return cmp;

        if (string.IsNullOrEmpty(Prerelease) && string.IsNullOrEmpty(other.Prerelease)) return 0;
        if (string.IsNullOrEmpty(Prerelease)) return 1;
        if (string.IsNullOrEmpty(other.Prerelease)) return -1;

        var leftParts = Prerelease.Split('.');
        var rightParts = other.Prerelease.Split('.');
        var len = Math.Max(leftParts.Length, rightParts.Length);

        for (var i = 0; i < len; i++)
        {
            if (i >= leftParts.Length) return -1;
            if (i >= rightParts.Length) return 1;
            var lIsNum = int.TryParse(leftParts[i], out var lNum);
            var rIsNum = int.TryParse(rightParts[i], out var rNum);
            if (lIsNum && rIsNum)
            {
                cmp = lNum.CompareTo(rNum);
                if (cmp != 0) return cmp;
            }
            else if (lIsNum != rIsNum)
            {
                return lIsNum ? -1 : 1;
            }
            else
            {
                cmp = string.Compare(leftParts[i], rightParts[i], StringComparison.Ordinal);
                if (cmp != 0) return cmp;
            }
        }

        return 0;
    }

    public override string ToString()
    {
        var core = Revision > 0 ? $"{Major}.{Minor}.{Patch}.{Revision}" : $"{Major}.{Minor}.{Patch}";
        return string.IsNullOrEmpty(Prerelease) ? core : $"{core}-{Prerelease}";
    }
}

/// <summary>
/// Evaluates Semver, npm ranges, .NET global.json rollForward policies, NuGet intervals,
/// floating versions, and Target Framework Moniker (TFM) compatibility.
/// </summary>
public static partial class SemverMatcher
{
    [GeneratedRegex(@"^v?(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?(?:-([0-9A-Za-z.-]+))?(?:\+([0-9A-Za-z.-]+))?$")]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)")]
    private static partial Regex ExtractVersionRegex();

    public static ParsedSemver? ParseSemver(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var match = VersionRegex().Match(raw.Trim());
        if (!match.Success) return null;

        if (!int.TryParse(match.Groups[1].Value, out var major)) return null;
        var minor = match.Groups[2].Success && int.TryParse(match.Groups[2].Value, out var m) ? m : 0;
        var patch = match.Groups[3].Success && int.TryParse(match.Groups[3].Value, out var p) ? p : 0;
        var revision = match.Groups[4].Success && int.TryParse(match.Groups[4].Value, out var r) ? r : 0;
        var pre = match.Groups[5].Success ? match.Groups[5].Value : null;
        var build = match.Groups[6].Success ? match.Groups[6].Value : null;

        return new ParsedSemver(major, minor, patch, pre, build, revision);
    }

    public static string? ExtractFirstVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var match = ExtractVersionRegex().Match(raw);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static int CompareSemver(ParsedSemver a, ParsedSemver b) => a.CompareTo(b);

    public static bool SatisfiesRange(string versionStr, string rangeExpr)
    {
        var ver = ParseSemver(versionStr);
        if (ver is null) return false;

        var trimmed = rangeExpr?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed == "*" || trimmed.Equals("x", StringComparison.OrdinalIgnoreCase))
        {
            return string.IsNullOrEmpty(ver.Prerelease);
        }

        // Strip workspace: protocol prefix if present
        if (trimmed.StartsWith("workspace:", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["workspace:".Length..].Trim();
            if (trimmed is "*" or "^" or "~") return true;
        }

        // OR groups split on "||"
        var orClauses = trimmed.Split("||", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var clause in orClauses)
        {
            if (SatisfiesAndClause(ver, clause))
            {
                return true;
            }
        }

        return false;
    }

    public static bool SatisfiesDotNetGlobalJson(
        string installedVersion,
        string requestedVersion,
        string? rollForward = "latestPatch",
        bool allowPrerelease = true)
    {
        var inst = ParseSemver(installedVersion);
        var req = ParseSemver(requestedVersion);
        if (inst is null || req is null) return false;

        if (!allowPrerelease && !string.IsNullOrEmpty(inst.Prerelease))
        {
            return false;
        }

        var policy = (rollForward ?? "latestPatch").Trim().ToLowerInvariant();
        if (inst.CompareTo(req) < 0)
        {
            return false;
        }

        return policy switch
        {
            "disable" => inst.Major == req.Major && inst.Minor == req.Minor && inst.Patch == req.Patch,
            "patch" or "latestpatch" => inst.Major == req.Major && inst.Minor == req.Minor && (inst.Major * 100 + inst.Patch >= req.Patch) && (inst.Patch / 100 == req.Patch / 100),
            "feature" or "latestfeature" => inst.Major == req.Major && inst.Minor == req.Minor,
            "minor" or "latestminor" => inst.Major == req.Major,
            "major" or "latestmajor" => true,
            _ => inst.Major == req.Major && inst.Minor == req.Minor
        };
    }

    public static bool SatisfiesNuGetRange(string candidateVersion, string declaredRange)
    {
        var ver = ParseSemver(candidateVersion);
        if (ver is null) return false;

        var trimmed = declaredRange?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed)) return false;

        // Floating notation: 1.*, 1.2.*, *
        if (trimmed.Contains('*'))
        {
            if (trimmed == "*") return string.IsNullOrEmpty(ver.Prerelease);
            if (trimmed.EndsWith("-*", StringComparison.Ordinal))
            {
                var prefix = trimmed[..^2];
                return candidateVersion.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            }

            var prefixParts = trimmed.Replace(".*", string.Empty).Split('.');
            if (prefixParts.Length >= 1 && int.TryParse(prefixParts[0], out var maj) && ver.Major != maj) return false;
            if (prefixParts.Length >= 2 && int.TryParse(prefixParts[1], out var min) && ver.Minor != min) return false;
            return true;
        }

        // Interval notation: [1.0.0, 2.0.0), (1.0.0, ], [1.0.0]
        if ((trimmed.StartsWith('[') || trimmed.StartsWith('(')) &&
            (trimmed.EndsWith(']') || trimmed.EndsWith(')')))
        {
            var leftInclusive = trimmed[0] == '[';
            var rightInclusive = trimmed[^1] == ']';
            var inner = trimmed[1..^1].Trim();
            var parts = inner.Split(',');

            if (parts.Length == 1)
            {
                var exact = ParseSemver(parts[0]);
                return exact is not null && leftInclusive && rightInclusive && ver.CompareTo(exact) == 0;
            }

            var minVer = ParseSemver(parts[0]);
            var maxVer = ParseSemver(parts[1]);

            if (minVer is not null)
            {
                var cmpMin = ver.CompareTo(minVer);
                if (leftInclusive ? cmpMin < 0 : cmpMin <= 0) return false;
            }

            if (maxVer is not null)
            {
                var cmpMax = ver.CompareTo(maxVer);
                if (rightInclusive ? cmpMax > 0 : cmpMax >= 0) return false;
            }

            return true;
        }

        // Bare NuGet version: minimum inclusive >= declared
        var bare = ParseSemver(trimmed);
        return bare is not null && ver.CompareTo(bare) >= 0;
    }

    public static UpdateKind ClassifyUpdate(string? currentVersion, string? latestStable)
    {
        var cur = ParseSemver(currentVersion);
        var lat = ParseSemver(latestStable);
        if (cur is null || lat is null) return UpdateKind.Unknown;

        var cmp = lat.CompareTo(cur);
        if (cmp <= 0) return UpdateKind.UpToDate;
        if (!string.IsNullOrEmpty(lat.Prerelease)) return UpdateKind.Prerelease;
        if (lat.Major > cur.Major) return UpdateKind.Major;
        if (lat.Minor > cur.Minor) return UpdateKind.Minor;
        return UpdateKind.Patch;
    }

    public static (CompatibilityStatus Status, string Reason) EvaluateNuGetTfmCompatibility(
        IReadOnlyList<string> projectTfms,
        IReadOnlyList<string> packageTfms)
    {
        if (projectTfms.Count == 0 || packageTfms.Count == 0)
        {
            return (CompatibilityStatus.Unknown, "TFM metadata was unavailable.");
        }

        foreach (var projTfm in projectTfms)
        {
            var compat = packageTfms.Any(pkgTfm => IsSingleTfmCompatible(projTfm, pkgTfm));
            if (!compat)
            {
                return (
                    CompatibilityStatus.Incompatible,
                    $"Project TFM '{projTfm}' is not supported by package TFMs [{string.Join(", ", packageTfms)}].");
            }
        }

        return (CompatibilityStatus.Compatible, $"Compatible with project TFM(s) [{string.Join(", ", projectTfms)}].");
    }

    private static bool IsSingleTfmCompatible(string projectTfm, string packageTfm)
    {
        var p = StripPlatformSuffix(projectTfm);
        var k = StripPlatformSuffix(packageTfm);

        if (k.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase))
        {
            return p.StartsWith("net", StringComparison.OrdinalIgnoreCase);
        }

        var pVer = ParseTfmVersion(p);
        var kVer = ParseTfmVersion(k);
        if (pVer is null || kVer is null)
        {
            return p.Equals(k, StringComparison.OrdinalIgnoreCase);
        }

        // Legacy net4x frameworks only match other legacy net4x or netstandard
        var pLegacy = p.StartsWith("net4", StringComparison.OrdinalIgnoreCase) && !p.Contains('.');
        var kLegacy = k.StartsWith("net4", StringComparison.OrdinalIgnoreCase) && !k.Contains('.');
        if (pLegacy != kLegacy)
        {
            return false;
        }

        return pVer >= kVer;
    }

    private static string StripPlatformSuffix(string tfm)
    {
        var dashIdx = tfm.IndexOf('-');
        return dashIdx > 0 ? tfm[..dashIdx].Trim() : tfm.Trim();
    }

    private static Version? ParseTfmVersion(string tfm)
    {
        var lower = tfm.ToLowerInvariant();
        if (lower.StartsWith("netcoreapp"))
        {
            return Version.TryParse(lower["netcoreapp".Length..], out var v) ? v : null;
        }
        if (lower.StartsWith("net") && lower.Contains('.'))
        {
            return Version.TryParse(lower[3..], out var v) ? v : null;
        }
        if (lower.StartsWith("net") && int.TryParse(lower[3..], out _))
        {
            var digits = lower[3..];
            var major = int.Parse(digits[..1]);
            var minor = digits.Length > 1 ? int.Parse(digits[1..2]) : 0;
            return new Version(major, minor);
        }
        return null;
    }

    private static bool SatisfiesAndClause(ParsedSemver ver, string clause)
    {
        if (string.IsNullOrWhiteSpace(clause) || clause == "*")
        {
            return string.IsNullOrEmpty(ver.Prerelease);
        }

        // Hyphen range: A - B
        var hyphenParts = clause.Split(" - ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (hyphenParts.Length == 2)
        {
            var lo = ParseSemver(hyphenParts[0]);
            var hi = ParseSemver(hyphenParts[1]);
            if (lo is null || hi is null) return false;
            return ver.CompareTo(lo) >= 0 && ver.CompareTo(hi) <= 0;
        }

        var tokens = clause.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            if (!SatisfiesComparator(ver, token))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SatisfiesComparator(ParsedSemver ver, string token)
    {
        if (token == "*" || token.Equals("x", StringComparison.OrdinalIgnoreCase))
        {
            return string.IsNullOrEmpty(ver.Prerelease);
        }

        if (token.StartsWith('^'))
        {
            var baseVer = ParseSemver(token[1..]);
            if (baseVer is null) return false;
            if (!string.IsNullOrEmpty(ver.Prerelease) && ver.Major != baseVer.Major) return false;
            if (ver.CompareTo(baseVer) < 0) return false;

            var upper = baseVer.Major > 0
                ? new ParsedSemver(baseVer.Major + 1, 0, 0)
                : baseVer.Minor > 0
                    ? new ParsedSemver(0, baseVer.Minor + 1, 0)
                    : new ParsedSemver(0, 0, baseVer.Patch + 1);
            return ver.CompareTo(upper) < 0;
        }

        if (token.StartsWith('~'))
        {
            var baseVer = ParseSemver(token[1..]);
            if (baseVer is null) return false;
            if (ver.CompareTo(baseVer) < 0) return false;
            var upper = new ParsedSemver(baseVer.Major, baseVer.Minor + 1, 0);
            return ver.CompareTo(upper) < 0;
        }

        if (token.StartsWith(">=", StringComparison.Ordinal))
        {
            var cmp = ParseSemver(token[2..]);
            return cmp is not null && ver.CompareTo(cmp) >= 0;
        }
        if (token.StartsWith("<=", StringComparison.Ordinal))
        {
            var cmp = ParseSemver(token[2..]);
            return cmp is not null && ver.CompareTo(cmp) <= 0;
        }
        if (token.StartsWith('>'))
        {
            var cmp = ParseSemver(token[1..]);
            return cmp is not null && ver.CompareTo(cmp) > 0;
        }
        if (token.StartsWith('<'))
        {
            var cmp = ParseSemver(token[1..]);
            return cmp is not null && ver.CompareTo(cmp) < 0;
        }
        if (token.StartsWith('='))
        {
            var cmp = ParseSemver(token[1..]);
            return cmp is not null && ver.CompareTo(cmp) == 0;
        }

        // Handle wildcards like 20.x or 20
        var parts = token.Split('.');
        if (parts.Length <= 2 || parts.Any(p => p is "x" or "X" or "*"))
        {
            if (int.TryParse(parts[0], out var maj) && ver.Major != maj) return false;
            if (parts.Length >= 2 && int.TryParse(parts[1], out var min) && ver.Minor != min) return false;
            return true;
        }

        var exact = ParseSemver(token);
        return exact is not null && ver.CompareTo(exact) == 0;
    }
}
