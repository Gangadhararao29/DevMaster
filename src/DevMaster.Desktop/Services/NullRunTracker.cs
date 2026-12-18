using DevMaster.Core.Interfaces;

namespace DevMaster.Desktop.Services;

/// <summary>
/// Fallback run tracker used before process execution is wired in Phase 4.
/// </summary>
public sealed class NullRunTracker : IRunTracker
{
    public int ActiveRunCount => 0;

    public event EventHandler? ActiveRunsChanged
    {
        add { }
        remove { }
    }

    public Task StopAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
