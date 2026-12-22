using System.Text.Json.Serialization;

namespace DevMaster.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DiagnosticCommandCategory
{
    BasicInformation,
    VersionInformation,
    EnvironmentDiagnostics,
    PathDiagnostics,
    Configuration,
    Connectivity,
    PackageManagerInformation
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DiagnosticCommandRisk
{
    ReadOnly,
    ConfigDisclosure
}

public sealed record DiagnosticCommandDefinition(
    string Id,
    string ToolId,
    string DisplayName,
    string Description,
    string Executable,
    IReadOnlyList<string> Arguments,
    DiagnosticCommandCategory Category,
    DiagnosticCommandRisk Risk,
    string ExpectedOutput,
    int TimeoutSeconds = 15)
{
    public string CommandPreview => Arguments.Count == 0
        ? Executable
        : $"{Executable} {string.Join(" ", Arguments)}";
}

public sealed record DiagnosticCommandResult(
    string CommandId,
    string CommandPreview,
    bool Succeeded,
    int ExitCode,
    string Output,
    bool Truncated,
    bool TimedOut,
    bool Cancelled,
    long DurationMs);
