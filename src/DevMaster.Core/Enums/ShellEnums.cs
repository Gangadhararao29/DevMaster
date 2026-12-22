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

/// <summary>
/// Standardised operation lifecycle states across all screens and workflows.
/// </summary>
public enum OperationState
{
    Idle,
    Loading,
    Running,
    Completed,
    CompletedWithWarnings,
    Failed,
    Cancelled,
    Offline,
    Cached
}

public static class OperationStateExtensions
{
    public static (string Label, StatusTone Tone) ToBadge(this OperationState state) => state switch
    {
        OperationState.Idle => ("Idle", StatusTone.Neutral),
        OperationState.Loading => ("Loading", StatusTone.Info),
        OperationState.Running => ("Running", StatusTone.Info),
        OperationState.Completed => ("Completed", StatusTone.Success),
        OperationState.CompletedWithWarnings => ("Warnings", StatusTone.Warning),
        OperationState.Failed => ("Failed", StatusTone.Danger),
        OperationState.Cancelled => ("Cancelled", StatusTone.Warning),
        OperationState.Offline => ("Offline", StatusTone.Warning),
        OperationState.Cached => ("Cached", StatusTone.Info),
        _ => ("Unknown", StatusTone.Neutral)
    };
}
