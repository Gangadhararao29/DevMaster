using System.Text.RegularExpressions;

namespace DevMaster.Core.Validation;

/// <summary>
/// Redacts tokens, passwords, connection string credentials, and secret keys from logs and diagnostic reports.
/// </summary>
public static partial class SensitiveDataRedactor
{
    private const string Redacted = "[REDACTED]";

    public static string Redact(string? input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;

        var result = BearerOrTokenRegex().Replace(input, "$1" + Redacted);
        result = KeyValueSecretRegex().Replace(result, "$1$2" + Redacted);
        result = ConnectionStringSecretRegex().Replace(result, "$1=" + Redacted);
        result = UrlCredentialsRegex().Replace(result, "$1" + Redacted + "@");
        return result;
    }

    [GeneratedRegex(@"(?i)(Bearer\s+|Authorization:\s*Bearer\s+|ghp_|github_pat_|npm_|sk-[a-zA-Z0-9_-]{8,})([^\s""']+)", RegexOptions.CultureInvariant)]
    private static partial Regex BearerOrTokenRegex();

    [GeneratedRegex(@"(?i)((?:password|passwd|pwd|secret|token|api[_-]?key|access[_-]?key|client[_-]?secret|sas[_-]?token)\s*[:=]\s*[""']?)([^\s""';,]+)", RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueSecretRegex();

    [GeneratedRegex(@"(?i)(Password|Pwd|AccountKey|SharedAccessKey|SharedAccessSignature)=([^;\s""']+)", RegexOptions.CultureInvariant)]
    private static partial Regex ConnectionStringSecretRegex();

    [GeneratedRegex(@"(https?://)([^:@\s/]+:[^@\s/]+)@", RegexOptions.CultureInvariant)]
    private static partial Regex UrlCredentialsRegex();
}
