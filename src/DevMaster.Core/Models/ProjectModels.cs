using System.Text.Json.Serialization;

namespace DevMaster.Core.Models;

/// <summary>
/// Represents a managed developer project (migrated from DevCompass ApplicationRecord).
/// </summary>
public sealed class ProjectRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = [];

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = string.Empty;

    [JsonPropertyName("rootPath")]
    public string RootPath { get; set; } = string.Empty;

    [JsonPropertyName("isFavourite")]
    public bool IsFavourite { get; set; }

    [JsonPropertyName("lastOpenedAtUtc")]
    public DateTimeOffset? LastOpenedAtUtc { get; set; }

    [JsonPropertyName("revision")]
    public int Revision { get; set; } = 1;

    [JsonPropertyName("repositories")]
    public List<RepositoryRecord> Repositories { get; set; } = [];

    [JsonPropertyName("folders")]
    public List<ProjectFolderRecord> Folders { get; set; } = [];

    [JsonPropertyName("environments")]
    public List<EnvironmentRecord> Environments { get; set; } = [];
}

public sealed class ProjectFolderRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("localPath")]
    public string LocalPath { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "folder";

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = string.Empty;
}

public sealed class RepositoryRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("gitHubUrl")]
    public string GitHubUrl { get; set; } = string.Empty;

    [JsonPropertyName("defaultBranch")]
    public string DefaultBranch { get; set; } = string.Empty;

    [JsonPropertyName("localPath")]
    public string LocalPath { get; set; } = string.Empty;

    [JsonPropertyName("ide")]
    public string Ide { get; set; } = string.Empty;

    [JsonPropertyName("commands")]
    public List<CommandRecord> Commands { get; set; } = [];
}

public sealed class CommandRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("executable")]
    public string Executable { get; set; } = string.Empty;

    [JsonPropertyName("arguments")]
    public List<string> Arguments { get; set; } = [];

    [JsonPropertyName("workingDirectory")]
    public string WorkingDirectory { get; set; } = string.Empty;
}

public sealed class EnvironmentRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("order")]
    public int Order { get; set; }

    [JsonPropertyName("isProduction")]
    public bool IsProduction { get; set; }

    [JsonPropertyName("resources")]
    public List<ResourceRecord> Resources { get; set; } = [];
}

public sealed class ResourceRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "url";

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("fields")]
    public Dictionary<string, string> Fields { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = string.Empty;
}

/// <summary>
/// Represents the DevCompass config.json transfer format.
/// </summary>
public sealed class DevCompassConfigFile
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("revision")]
    public int Revision { get; set; } = 1;

    [JsonPropertyName("applications")]
    public List<ProjectRecord> Applications { get; set; } = [];
}

/// <summary>
/// Represents DevCompass state.json for importing personal overrides and preferences.
/// </summary>
public sealed class DevCompassUserState
{
    [JsonPropertyName("favourites")]
    public List<string> Favourites { get; set; } = [];

    [JsonPropertyName("recentApplicationIds")]
    public List<string> RecentApplicationIds { get; set; } = [];

    [JsonPropertyName("lastSelectedApplicationId")]
    public string? LastSelectedApplicationId { get; set; }

    [JsonPropertyName("lastSelectedEnvironmentByApp")]
    public Dictionary<string, string> LastSelectedEnvironmentByApp { get; set; } = new(StringComparer.Ordinal);

    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "light";

    [JsonPropertyName("toolPaths")]
    public Dictionary<string, string> ToolPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("localRepositoryPathOverrides")]
    public Dictionary<string, string> LocalRepositoryPathOverrides { get; set; } = new(StringComparer.Ordinal);

    [JsonPropertyName("commandApprovals")]
    public Dictionary<string, string> CommandApprovals { get; set; } = new(StringComparer.Ordinal);
}

public sealed record ImportPreviewResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> AddedProjects,
    IReadOnlyList<string> UpdatedProjects,
    int UnchangedCount,
    DevCompassConfigFile? NormalizedConfig);
