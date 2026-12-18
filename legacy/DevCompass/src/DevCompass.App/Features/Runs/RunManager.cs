using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using DevCompass.App.Host;

namespace DevCompass.App.Features.Runs;

public sealed record RunOutputLine(long Sequence, DateTimeOffset TimestampUtc, string Stream, string Text);

public sealed record RunSummary(
    string Id,
    string Label,
    string ApplicationId,
    string ApplicationName,
    string RepositoryId,
    string RepositoryName,
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    string Status,
    int? ExitCode,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? EndedAtUtc,
    int LineCount);

public sealed class RunManager : IRunTracker, IDisposable
{
    public const int MaxBufferedLines = 5000;
    public const int DefaultMaxRetainedCompletedRuns = 25;
    public const int DefaultSubscriberChannelCapacity = 512;

    private readonly ConcurrentDictionary<string, ManagedRun> _runs = new(StringComparer.Ordinal);
    private readonly object _pruneLock = new();
    private readonly int _maxRetainedCompletedRuns;
    private readonly int _subscriberChannelCapacity;
    private long _runCreationCounter;

    public RunManager()
        : this(DefaultMaxRetainedCompletedRuns, DefaultSubscriberChannelCapacity)
    {
    }

    internal RunManager(int maxRetainedCompletedRuns, int subscriberChannelCapacity = DefaultSubscriberChannelCapacity)
    {
        if (maxRetainedCompletedRuns < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRetainedCompletedRuns));
        }

        if (subscriberChannelCapacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(subscriberChannelCapacity));
        }

        _maxRetainedCompletedRuns = maxRetainedCompletedRuns;
        _subscriberChannelCapacity = subscriberChannelCapacity;
    }

    public int ActiveRunCount => _runs.Values.Count(r => r.IsRunning);

    internal int RetainedRunCount => _runs.Count;

    internal int SubscriberChannelCapacity => _subscriberChannelCapacity;

    internal bool AreHandlesDisposed(string runId) =>
        _runs.TryGetValue(runId, out var run) && run.AreHandlesDisposed;

    public IReadOnlyList<RunSummary> ListRuns()
    {
        return _runs.Values
            .OrderByDescending(r => r.StartedAtUtc)
            .Select(r => r.ToSummary())
            .ToList();
    }

    public RunSummary? GetRun(string runId)
    {
        return _runs.TryGetValue(runId, out var run) ? run.ToSummary() : null;
    }

    public RunSummary StartRun(ResolvedRunCommand command)
    {
        var runId = Guid.NewGuid().ToString("N")[..12];
        var job = new WindowsJobObject();

        ProcessStartInfo psi;
        if (command.UsesCmdShell)
        {
            var cmdExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            psi = new ProcessStartInfo(cmdExe)
            {
                WorkingDirectory = command.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(command.Executable);
            foreach (var arg in command.Arguments)
            {
                psi.ArgumentList.Add(arg);
            }
        }
        else
        {
            psi = new ProcessStartInfo(command.Executable)
            {
                WorkingDirectory = command.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in command.Arguments)
            {
                psi.ArgumentList.Add(arg);
            }
        }

        var process = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true
        };

        var creationOrder = Interlocked.Increment(ref _runCreationCounter);
        var managed = new ManagedRun(
            runId,
            creationOrder,
            command,
            process,
            job,
            _subscriberChannelCapacity,
            PruneCompletedRuns);
        _runs[runId] = managed;

        try
        {
            managed.Start();
            return managed.ToSummary();
        }
        catch
        {
            _runs.TryRemove(runId, out _);
            managed.Dispose();
            throw;
        }
    }

    public async Task<RunSummary?> StopRunAsync(string runId, CancellationToken cancellationToken = default)
    {
        if (!_runs.TryGetValue(runId, out var run))
        {
            return null;
        }

        await run.StopAsync(cancellationToken).ConfigureAwait(false);
        return run.ToSummary();
    }

    public async Task StopAllAsync(CancellationToken cancellationToken)
    {
        var running = _runs.Values.Where(r => r.IsRunning).ToList();
        if (running.Count == 0) return;

        await Task.WhenAll(running.Select(r => r.StopAsync(cancellationToken))).ConfigureAwait(false);
    }

    public async Task<bool> StreamOutputAsync(
        string runId,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (!_runs.TryGetValue(runId, out var run))
        {
            return false;
        }

        response.Headers.ContentType = "text/event-stream; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Accel-Buffering"] = "no";

        var (snapshot, subscriber, wasRunning) = run.Subscribe();
        try
        {
            long lastSeq = 0;
            foreach (var line in snapshot)
            {
                await WriteSseEventAsync(response, "line", line, cancellationToken).ConfigureAwait(false);
                lastSeq = line.Sequence;
            }

            await WriteSseEventAsync(response, "status", run.ToSummary(), cancellationToken).ConfigureAwait(false);
            await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);

            if (!wasRunning)
            {
                return true;
            }

            await foreach (var evt in subscriber.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (evt.Line is not null)
                {
                    if (evt.Line.Sequence <= lastSeq) continue;
                    lastSeq = evt.Line.Sequence;
                    await WriteSseEventAsync(response, "line", evt.Line, cancellationToken).ConfigureAwait(false);
                }

                if (evt.Summary is not null)
                {
                    await WriteSseEventAsync(response, "status", evt.Summary, cancellationToken).ConfigureAwait(false);
                }

                await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Client disconnected.
        }
        finally
        {
            run.Unsubscribe(subscriber);
        }

        return true;
    }

    private static async Task WriteSseEventAsync(
        HttpResponse response,
        string eventName,
        object payload,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        await response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", cancellationToken).ConfigureAwait(false);
    }

    internal (IReadOnlyList<RunOutputLine> Snapshot, ChannelReader<StreamEvent> Reader, Action Unsubscribe)? SubscribeForTesting(string runId)
    {
        if (!_runs.TryGetValue(runId, out var run))
        {
            return null;
        }

        var (snapshot, subscriber, _) = run.Subscribe();
        return (snapshot, subscriber.Reader, () => run.Unsubscribe(subscriber));
    }

    internal void PruneCompletedRuns()
    {
        lock (_pruneLock)
        {
            var completedToEvict = _runs
                .Where(kvp => !kvp.Value.IsRunning)
                .OrderByDescending(kvp => kvp.Value.EndedAtUtc ?? kvp.Value.StartedAtUtc)
                .ThenByDescending(kvp => kvp.Value.CreationOrder)
                .Skip(_maxRetainedCompletedRuns)
                .ToList();

            foreach (var kvp in completedToEvict)
            {
                if (_runs.TryRemove(kvp.Key, out var evicted))
                {
                    evicted.Dispose();
                }
            }
        }
    }

    public void Dispose()
    {
        foreach (var run in _runs.Values)
        {
            run.Dispose();
        }
        _runs.Clear();
    }

    internal sealed record StreamEvent(RunOutputLine? Line, RunSummary? Summary);

    private sealed class ManagedRun : IDisposable
    {
        private readonly string _id;
        private readonly ResolvedRunCommand _command;
        private readonly Process _process;
        private readonly WindowsJobObject _job;
        private readonly int _subscriberChannelCapacity;
        private readonly Action _onCompleted;
        private readonly object _sync = new();
        private readonly Queue<RunOutputLine> _buffer = new();
        private readonly List<Channel<StreamEvent>> _subscribers = [];
        private readonly TaskCompletionSource _stdoutEof = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _stderrEof = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private long _nextSequence;
        private bool _stopRequested;
        private bool _stopInProgress;
        private bool _finalized;
        private bool _handlesDisposed;
        private int _disposed;
        private string _status = "running";
        private int? _exitCode;
        private DateTimeOffset? _endedAtUtc;

        public long CreationOrder { get; }

        public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;

        public DateTimeOffset? EndedAtUtc
        {
            get
            {
                lock (_sync)
                {
                    return _endedAtUtc;
                }
            }
        }

        public bool IsRunning
        {
            get
            {
                lock (_sync)
                {
                    return _status == "running";
                }
            }
        }

        public bool AreHandlesDisposed
        {
            get
            {
                lock (_sync)
                {
                    return _handlesDisposed;
                }
            }
        }

        public ManagedRun(
            string id,
            long creationOrder,
            ResolvedRunCommand command,
            Process process,
            WindowsJobObject job,
            int subscriberChannelCapacity,
            Action onCompleted)
        {
            _id = id;
            CreationOrder = creationOrder;
            _command = command;
            _process = process;
            _job = job;
            _subscriberChannelCapacity = subscriberChannelCapacity;
            _onCompleted = onCompleted;
        }

        public void Start()
        {
            _process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null) AppendLine("stdout", e.Data);
                else _stdoutEof.TrySetResult();
            };
            _process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null) AppendLine("stderr", e.Data);
                else _stderrEof.TrySetResult();
            };
            _process.Exited += (_, _) => HandleProcessExited();

            if (!_process.Start())
            {
                throw new InvalidOperationException($"Failed to start '{_command.Executable}'.");
            }

            try
            {
                _job.AssignProcess(_process);
            }
            catch
            {
                try { _process.Kill(entireProcessTree: true); } catch { }
                throw;
            }

            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();

            AppendLine("system", $"Started: {_command.Executable} {string.Join(' ', _command.Arguments)} (in {_command.WorkingDirectory})");
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                if (_status != "running")
                {
                    return;
                }
                _stopRequested = true;
                _stopInProgress = true;
            }

            try
            {
                AppendLine("system", "Stopping process tree...");
                _job.Terminate(1);

                try
                {
                    using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    waitCts.CancelAfter(TimeSpan.FromSeconds(5));
                    await _process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Best effort wait.
                }
            }
            finally
            {
                lock (_sync)
                {
                    _stopInProgress = false;
                }

                FinalizeState(forcedStop: true);
                TryDisposeHandlesIfFinalized();
            }
        }

        private void HandleProcessExited()
        {
            _ = FinalizeAfterOutputFlushAsync();
        }

        private async Task FinalizeAfterOutputFlushAsync()
        {
            try
            {
                await Task.WhenAny(
                    Task.WhenAll(_stdoutEof.Task, _stderrEof.Task),
                    Task.Delay(150)).ConfigureAwait(false);
            }
            catch
            {
                // Best effort flush of trailing stdout/stderr lines.
            }

            FinalizeState(forcedStop: false);
        }

        private void FinalizeState(bool forcedStop)
        {
            RunSummary summary;
            List<Channel<StreamEvent>> subs;

            lock (_sync)
            {
                if (_status != "running")
                {
                    return;
                }

                int? code = null;
                try
                {
                    if (_process.HasExited)
                    {
                        code = _process.ExitCode;
                    }
                }
                catch
                {
                    // Ignore exit code read failure.
                }

                _exitCode = code;
                _endedAtUtc = DateTimeOffset.UtcNow;

                if (_stopRequested || forcedStop)
                {
                    _status = "stopped";
                }
                else
                {
                    _status = code == 0 ? "stopped" : "failed";
                }

                _finalized = true;
                summary = ToSummaryLocked();
                subs = [.. _subscribers];
            }

            foreach (var ch in subs)
            {
                ch.Writer.TryWrite(new StreamEvent(null, summary));
                ch.Writer.TryComplete();
            }

            TryDisposeHandlesIfFinalized();
            _onCompleted();
        }

        private void AppendLine(string stream, string text)
        {
            RunOutputLine line;
            List<Channel<StreamEvent>> subs;

            lock (_sync)
            {
                line = new RunOutputLine(++_nextSequence, DateTimeOffset.UtcNow, stream, text);
                _buffer.Enqueue(line);
                while (_buffer.Count > MaxBufferedLines)
                {
                    _buffer.Dequeue();
                }

                subs = [.. _subscribers];
            }

            foreach (var ch in subs)
            {
                ch.Writer.TryWrite(new StreamEvent(line, null));
            }
        }

        public (IReadOnlyList<RunOutputLine> Snapshot, Channel<StreamEvent> Subscriber, bool WasRunning) Subscribe()
        {
            var channel = Channel.CreateBounded<StreamEvent>(new BoundedChannelOptions(_subscriberChannelCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            });

            lock (_sync)
            {
                var isRunning = _status == "running";
                if (isRunning)
                {
                    _subscribers.Add(channel);
                }
                else
                {
                    channel.Writer.TryComplete();
                }

                return (_buffer.ToList(), channel, isRunning);
            }
        }

        public void Unsubscribe(Channel<StreamEvent> subscriber)
        {
            lock (_sync)
            {
                _subscribers.Remove(subscriber);
            }
        }

        public RunSummary ToSummary()
        {
            lock (_sync)
            {
                return ToSummaryLocked();
            }
        }

        private RunSummary ToSummaryLocked()
        {
            return new RunSummary(
                Id: _id,
                Label: _command.Label,
                ApplicationId: _command.ApplicationId,
                ApplicationName: _command.ApplicationName,
                RepositoryId: _command.RepositoryId,
                RepositoryName: _command.RepositoryName,
                Executable: _command.Executable,
                Arguments: _command.Arguments,
                WorkingDirectory: _command.WorkingDirectory,
                Status: _status,
                ExitCode: _exitCode,
                StartedAtUtc: StartedAtUtc,
                EndedAtUtc: _endedAtUtc,
                LineCount: _buffer.Count);
        }

        private void TryDisposeHandlesIfFinalized()
        {
            bool shouldDispose;
            lock (_sync)
            {
                shouldDispose = _finalized && !_stopInProgress && !_handlesDisposed;
                if (shouldDispose)
                {
                    _handlesDisposed = true;
                }
            }

            if (shouldDispose)
            {
                DisposeProcessAndJobCore();
            }
        }

        private void DisposeProcessAndJobCore()
        {
            if (!_stdoutEof.Task.IsCompleted)
            {
                try { _process.CancelOutputRead(); } catch { }
            }
            if (!_stderrEof.Task.IsCompleted)
            {
                try { _process.CancelErrorRead(); } catch { }
            }
            try { _job.Dispose(); } catch { }
            try { _process.Dispose(); } catch { }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            List<Channel<StreamEvent>> subs;
            bool needHandleDispose;
            lock (_sync)
            {
                subs = [.. _subscribers];
                _subscribers.Clear();
                needHandleDispose = !_handlesDisposed;
                _handlesDisposed = true;
            }

            foreach (var ch in subs)
            {
                ch.Writer.TryComplete();
            }

            if (needHandleDispose)
            {
                try { _job.Terminate(1); } catch { }
                DisposeProcessAndJobCore();
            }
        }
    }
}
