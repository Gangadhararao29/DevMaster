using System.Text.Json.Serialization;

namespace DevMaster.Core.Common;

/// <summary>
/// Persisted shell and application preferences stored in settings.json.
/// </summary>
public sealed class DesktopSettings
{
    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "Light";

    [JsonPropertyName("lastSelectedPage")]
    public string LastSelectedPage { get; set; } = "Overview";

    [JsonPropertyName("isNavigationCollapsed")]
    public bool IsNavigationCollapsed { get; set; }

    [JsonPropertyName("windowWidth")]
    public double WindowWidth { get; set; } = 1400;

    [JsonPropertyName("windowHeight")]
    public double WindowHeight { get; set; } = 900;

    [JsonPropertyName("windowLeft")]
    public double? WindowLeft { get; set; }

    [JsonPropertyName("windowTop")]
    public double? WindowTop { get; set; }

    [JsonPropertyName("isMaximized")]
    public bool IsMaximized { get; set; }

    [JsonPropertyName("minimizeToTrayOnClose")]
    public bool MinimizeToTrayOnClose { get; set; }

    [JsonPropertyName("showTrayIcon")]
    public bool ShowTrayIcon { get; set; } = true;

    [JsonPropertyName("startupPageBehavior")]
    public string StartupPageBehavior { get; set; } = "RestoreLast";

    [JsonPropertyName("defaultProjectId")]
    public string? DefaultProjectId { get; set; }

    [JsonPropertyName("lastSelectedProjectId")]
    public string? LastSelectedProjectId { get; set; }

    [JsonPropertyName("defaultIde")]
    public string DefaultIde { get; set; } = "vsCode";

    [JsonPropertyName("offlineMode")]
    public bool OfflineMode { get; set; }

    [JsonPropertyName("metadataCacheHours")]
    public int MetadataCacheHours { get; set; } = 12;

    [JsonPropertyName("historyRetentionDays")]
    public int HistoryRetentionDays { get; set; } = 90;

    [JsonPropertyName("backupRetentionCount")]
    public int BackupRetentionCount { get; set; } = 10;

    [JsonPropertyName("processOutputMaxLines")]
    public int ProcessOutputMaxLines { get; set; } = 5000;

    [JsonPropertyName("scanExclusions")]
    public List<string> ScanExclusions { get; set; } =
        [".git", ".vs", "bin", "obj", "node_modules", "dist", "packages", ".angular", ".next", ".venv", "venv", "__pycache__", "target", ".gradle"];

    [JsonPropertyName("databasePathOverride")]
    public string? DatabasePathOverride { get; set; }

    [JsonPropertyName("workspaceRootPath")]
    public string? WorkspaceRootPath { get; set; }
}
