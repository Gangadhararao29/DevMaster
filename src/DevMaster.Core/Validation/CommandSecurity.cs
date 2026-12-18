using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevMaster.Core.Validation;

/// <summary>
/// Provides canonical command hashing, shell-injection blocking, and display formatting.
/// </summary>
public static partial class CommandSecurity
{
    private static readonly HashSet<string> BlockedShellExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "cmd.exe",
        "powershell", "powershell.exe",
        "pwsh", "pwsh.exe",
        "bash", "bash.exe",
        "sh", "sh.exe",
        "wsl", "wsl.exe",
        "wscript", "wscript.exe",
        "cscript", "cscript.exe",
        "mshta", "mshta.exe"
    };

    [GeneratedRegex(@"^[A-Za-z0-9:_.-]+$")]
    public static partial Regex SafeScriptNameRegex();

    public static bool IsSafeScriptName(string? scriptName) =>
        !string.IsNullOrWhiteSpace(scriptName) && SafeScriptNameRegex().IsMatch(scriptName.Trim());

    public static bool IsSafeHttpUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
         uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase));

    public static string ComputeCommandHash(string executable, IReadOnlyList<string> arguments, string workingDirectory)
    {
        var payload = JsonSerializer.Serialize(new
        {
            executable = executable.Trim(),
            arguments = arguments.ToArray(),
            workingDirectory = workingDirectory.Trim()
        });

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(bytes);
    }

    public static string BuildDisplayCommand(string executable, IReadOnlyList<string> arguments)
    {
        var parts = new List<string>(arguments.Count + 1)
        {
            QuoteForDisplay(executable)
        };

        foreach (var arg in arguments)
        {
            parts.Add(QuoteForDisplay(arg));
        }

        return string.Join(' ', parts);
    }

    public static bool TryValidateConfiguredCommand(
        string executable,
        IReadOnlyList<string> arguments,
        out string? error)
    {
        error = null;
        var trimmedExe = executable?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedExe))
        {
            error = "Executable is required.";
            return false;
        }

        if (trimmedExe.Contains('\r') || trimmedExe.Contains('\n') || trimmedExe.Contains('\0'))
        {
            error = "Executable contains invalid control characters.";
            return false;
        }

        if (trimmedExe.IndexOfAny(['&', '|', ';', '<', '>', '`', '$']) >= 0)
        {
            error = $"Executable '{trimmedExe}' contains disallowed shell metacharacters.";
            return false;
        }

        var fileName = Path.GetFileName(trimmedExe);
        if (BlockedShellExecutables.Contains(fileName))
        {
            error = $"Direct shell interpreter '{fileName}' is blocked. Configure the underlying tool executable directly.";
            return false;
        }

        foreach (var arg in arguments)
        {
            if (arg is null) continue;
            if (arg.Contains('\r') || arg.Contains('\n') || arg.Contains('\0'))
            {
                error = "Command arguments contain disallowed newline or null characters.";
                return false;
            }
        }

        return true;
    }

    private static string QuoteForDisplay(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "\"\"";
        }

        return value.Any(char.IsWhiteSpace) || value.Contains('"')
            ? $"\"{value.Replace("\"", "\\\"")}\""
            : value;
    }
}
