namespace DevCompass.App.Host;

public interface IRunTracker
{
    int ActiveRunCount { get; }
    Task StopAllAsync(CancellationToken cancellationToken);
}

public sealed class NullRunTracker : IRunTracker
{
    public int ActiveRunCount => 0;

    public Task StopAllAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
