using CommunityToolkit.Mvvm.ComponentModel;

namespace DevMaster.Desktop.Services;

/// <summary>
/// Shared navigation/selection state across Workspaces, ProjectWorkspace, ProjectEditor, ActiveRuns,
/// and cross-screen Dev Doctor workflows.
/// </summary>
public sealed partial class WorkspaceSessionState : ObservableObject
{
    [ObservableProperty]
    private string? _selectedProjectId;

    [ObservableProperty]
    private string? _selectedEnvironmentId;

    [ObservableProperty]
    private string? _selectedRepositoryId;

    [ObservableProperty]
    private string? _editingProjectId;

    [ObservableProperty]
    private string? _selectedRunId;

    [ObservableProperty]
    private string? _doctorTargetProjectPath;

    [ObservableProperty]
    private string? _doctorTargetProjectId;

    [ObservableProperty]
    private string? _setupTargetToolId;

    [ObservableProperty]
    private string? _settingsCategory;

    public event EventHandler? ProjectsCatalogChanged;

    public void NotifyProjectsCatalogChanged() => ProjectsCatalogChanged?.Invoke(this, EventArgs.Empty);
}
