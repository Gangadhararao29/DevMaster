using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;
using DevMaster.Infrastructure.Launch;
using Microsoft.Extensions.Logging;

namespace DevMaster.Infrastructure.Runs;

/// <summary>
/// Manages local command execution with bounded ring-buffered output, Channel streaming,
/// and Windows Job Object child-tree lifecycle management.
/// </summary>
public sealed class RunManager : IRunManager
{
    private const int MaxBufferedLines = 5000;

    private readonly IDevMasterStore _store;
    private readonly ILogger<RunManager> _logger;
    private readonly ConcurrentDictionary<string, TrackedRun> _runs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, Channel<RunStreamEvent>> _subscribers = new();
    private bool _disposed;

    public event EventHandler? ActiveRunsChanged;
    public event EventHandler<RunStreamEvent>? RunEventReceived;

    public RunManager(IDevMasterStore store, ILogger<RunManager> logger)
    {
        _store = store;
        _logger = logger;
    }

    public int ActiveRunCount => _runs.Values.Count(r => r.IsActive);

    public IReadOnlyList<RunSnapshot> ListRuns() =>
        _runs.Values
            .Select(r => r.ToSnapshot())
            .OrderByDescending(r => r.StartedAtUtc)
            .ToList();

    public RunSnapshot? GetRun(string runId) =>
        _runs.TryGetValue(runId, out var run) ? run.ToSnapshot() : null;

    public ChannelReader<RunStreamEvent> Subscribe()
    {
        var channel = Channel.CreateUnbounded<RunStreamEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        var id = Guid.NewGuid();
        _subscribers[id] = channel;
        return channel.Reader;
    }

    public async Task<RunSnapshot> StartRunAsync(StartRunRequest request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!CommandSecurity.TryValidateConfiguredCommand(request.Executable, request.Arguments, out var cmdErr))
        {
            throw new DomainValidationException([cmdErr ?? "Command validation failed."]);
        }

        if (!Directory.Exists(request.WorkingDirectory))
        {
            throw new DomainValidationException([$"Working directory '{request.WorkingDirectory}' does not exist."]);
        }

        var expectedHash = CommandSecurity.ComputeCommandHash(request.Executable, request.Arguments, request.WorkingDirectory);
        var approval = await _store.GetCommandApprovalAsync(request.ApprovalKey, cancellationToken).ConfigureAwait(false);
        if (approval is null || !string.Equals(approval.FingerprintSha256, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainValidationException(["Command has not been approved yet. Please review and approve before running."]);
        }

        var resolvedExe = ResolveExecutableForProcess(request.Executable);
        var runId = $"run-{Guid.NewGuid():N}"[..16];
        var tracked = new TrackedRun(runId, request);
        _runs[runId] = tracked;

        var psi = new ProcessStartInfo
        {
            FileName = resolvedExe,
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true
        };

        foreach (var arg in request.Arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        var process = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true
        };

        WindowsJobObject? job = null;
        try
        {
            job = new WindowsJobObject();
            if (!process.Start())
            {
                throw new InvalidOperationException($"Failed to start '{request.Executable}'.");
            }

            try
            {
                job.AssignProcess(process);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not assign run {RunId} process {Pid} to Job Object", runId, process.Id);
            }

            tracked.AttachProcess(process, job, process.Id);
            PublishEvent(new RunStreamEvent("status", runId, Status: RunStatus.Running));
            ActiveRunsChanged?.Invoke(this, EventArgs.Empty);

            _ = Task.Run(() => PumpProcessAsync(tracked, process, job), CancellationToken.None);
        }
        catch (Exception ex)
        {
            job?.Dispose();
            process.Dispose();
            tracked.MarkFailed(ex.Message);
            PublishEvent(new RunStreamEvent("status", runId, Status: RunStatus.Failed, FailureReason: ex.Message));
            ActiveRunsChanged?.Invoke(this, EventArgs.Empty);
            throw;
        }

        return tracked.ToSnapshot();
    }

    public async Task<RunSnapshot> StopRunAsync(string runId, CancellationToken cancellationToken = default)
    {
        if (!_runs.TryGetValue(runId, out var tracked))
        {
            throw new DomainNotFoundException($"Run '{runId}' was not found.");
        }

        if (!tracked.IsActive)
        {
            return tracked.ToSnapshot();
        }

        tracked.MarkStopping();
        PublishEvent(new RunStreamEvent("status", runId, Status: RunStatus.Stopping));

        await Task.Run(() => tracked.TerminateTree(), cancellationToken).ConfigureAwait(false);
        await tracked.WaitForExitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        ActiveRunsChanged?.Invoke(this, EventArgs.Empty);
        return tracked.ToSnapshot();
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        var activeIds = _runs.Values.Where(r => r.IsActive).Select(r => r.RunId).ToList();
        foreach (var id in activeIds)
        {
            try
            {
                await StopRunAsync(id, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error stopping run {RunId} during shutdown", id);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAllAsync().ConfigureAwait(false);

        foreach (var sub in _subscribers.Values)
        {
            sub.Writer.TryComplete();
        }
        _subscribers.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private async Task PumpProcessAsync(TrackedRun tracked, Process process, WindowsJobObject job)
    {
        try
        {
            var stdoutTask = ReadLinesAsync(process.StandardOutput, isError: false, tracked);
            var stderrTask = ReadLinesAsync(process.StandardError, isError: true, tracked);

            await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);

            var exitCode = process.ExitCode;
            var finalStatus = tracked.MarkExited(exitCode);
            PublishEvent(new RunStreamEvent("status", tracked.RunId, Status: finalStatus, ExitCode: exitCode));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Process pump failed for run {RunId}", tracked.RunId);
            tracked.MarkFailed(ex.Message);
            PublishEvent(new RunStreamEvent("status", tracked.RunId, Status: RunStatus.Failed, FailureReason: ex.Message));
        }
        finally
        {
            job.Dispose();
            process.Dispose();
            tracked.SignalCompleted();
            ActiveRunsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task ReadLinesAsync(StreamReader reader, bool isError, TrackedRun tracked)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            var entry = tracked.AppendOutput(isError, line);
            PublishEvent(new RunStreamEvent("output", tracked.RunId, Line: entry));
        }
    }

    private void PublishEvent(RunStreamEvent ev)
    {
        RunEventReceived?.Invoke(this, ev);
        foreach (var kv in _subscribers)
        {
            if (!kv.Value.Writer.TryWrite(ev))
            {
                _subscribers.TryRemove(kv.Key, out _);
            }
        }
    }

    private static string ResolveExecutableForProcess(string executable)
    {
        var trimmed = executable.Trim();
        if (Path.IsPathFullyQualified(trimmed))
        {
            return trimmed;
        }

        // On Windows npm/pnpm/yarn live as *.cmd scripts on PATH; Process.Start(UseShellExecute=false)
        // accepts full paths to .cmd directly.
        if (trimmed.Equals("npm", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("pnpm", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("yarn", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("npx", StringComparison.OrdinalIgnoreCase))
        {
            var cmdPath = LaunchToolDetector.FindOnPath($"{trimmed}.cmd");
            if (!string.IsNullOrWhiteSpace(cmdPath))
            {
                return cmdPath;
            }
        }

        var exePath = LaunchToolDetector.FindOnPath(trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed : $"{trimmed}.exe");
        return exePath ?? trimmed;
    }

    private sealed class TrackedRun
    {
        private readonly object _sync = new();
        private readonly Queue<RunOutputLine> _lines = new();
        private readonly TaskCompletionSource _exitTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Process? _process;
        private WindowsJobObject? _job;
        private long _seq;

        public string RunId { get; }
        public StartRunRequest Request { get; }
        public RunStatus Status { get; private set; } = RunStatus.Starting;
        public int? ProcessId { get; private set; }
        public int? ExitCode { get; private set; }
        public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? EndedAtUtc { get; private set; }
        public string? FailureReason { get; private set; }

        public bool IsActive
        {
            get
            {
                lock (_sync)
                {
                    return Status is RunStatus.Starting or RunStatus.Running or RunStatus.Stopping;
                }
            }
        }

        public TrackedRun(string runId, StartRunRequest request)
        {
            RunId = runId;
            Request = request;
        }

        public void AttachProcess(Process process, WindowsJobObject job, int pid)
        {
            lock (_sync)
            {
                _process = process;
                _job = job;
                ProcessId = pid;
                Status = RunStatus.Running;
            }
        }

        public void MarkStopping()
        {
            lock (_sync)
            {
                if (Status is RunStatus.Starting or RunStatus.Running)
                {
                    Status = RunStatus.Stopping;
                }
            }
        }

        public void TerminateTree()
        {
            WindowsJobObject? job;
            Process? proc;
            lock (_sync)
            {
                job = _job;
                proc = _process;
            }

            try { job?.Terminate(1); } catch { }
            try { proc?.Kill(entireProcessTree: true); } catch { }
        }

        public Task WaitForExitAsync(TimeSpan timeout) =>
            Task.WhenAny(_exitTcs.Task, Task.Delay(timeout));

        public RunStatus MarkExited(int exitCode)
        {
            lock (_sync)
            {
                ExitCode = exitCode;
                EndedAtUtc = DateTimeOffset.UtcNow;
                Status = Status == RunStatus.Stopping || exitCode == 0
                    ? RunStatus.Exited
                    : RunStatus.Failed;
                if (Status == RunStatus.Failed && string.IsNullOrWhiteSpace(FailureReason))
                {
                    FailureReason = $"Process exited with code {exitCode}.";
                }
                return Status;
            }
        }

        public void MarkFailed(string reason)
        {
            lock (_sync)
            {
                Status = RunStatus.Failed;
                FailureReason = reason;
                EndedAtUtc = DateTimeOffset.UtcNow;
            }
            _exitTcs.TrySetResult();
        }

        public void SignalCompleted() => _exitTcs.TrySetResult();

        public RunOutputLine AppendOutput(bool isError, string text)
        {
            lock (_sync)
            {
                var line = new RunOutputLine(++_seq, DateTimeOffset.UtcNow, isError, text);
                if (_lines.Count >= MaxBufferedLines)
                {
                    _lines.Dequeue();
                }
                _lines.Enqueue(line);
                return line;
            }
        }

        public RunSnapshot ToSnapshot()
        {
            lock (_sync)
            {
                return new RunSnapshot(
                    RunId: RunId,
                    ProjectId: Request.ProjectId,
                    RepositoryId: Request.RepositoryId,
                    Label: Request.Label,
                    Executable: Request.Executable,
                    Arguments: Request.Arguments,
                    WorkingDirectory: Request.WorkingDirectory,
                    DisplayCommand: Request.DisplayCommand,
                    Status: Status,
                    ProcessId: ProcessId,
                    ExitCode: ExitCode,
                    StartedAtUtc: StartedAtUtc,
                    EndedAtUtc: EndedAtUtc,
                    FailureReason: FailureReason,
                    OutputLines: _lines.ToList());
            }
        }
    }
}
