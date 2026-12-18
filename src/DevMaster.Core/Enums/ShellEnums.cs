namespace DevMaster.Core.Enums;

/// <summary>
/// Canonical navigation destinations in the DevMaster desktop shell.
/// </summary>
public enum NavigationPageKey
{
    Overview,
    Workspaces,
    ProjectWorkspace,
    ProjectEditor,
    ActiveRuns,
    SystemDoctor,
    ProjectDoctor,
    SetupAssistant,
    Profiles,
    History,
    Reports,
    Settings
}

/// <summary>
/// Semantic severity / status tones used by badges, banners, and indicators.
/// </summary>
public enum StatusTone
{
    Neutral,
    Accent,
    Success,
    Warning,
    Danger,
    Info
}
