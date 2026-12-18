using System.Diagnostics;
using System.Text;

namespace DevMaster.Infrastructure.Runs;

internal sealed record ProcessRunResult(
    int ExitCode,
    string Stdout,
    string Stderr,
    bool TimedOut,
    bool Cancelled);

/// <summary>
/// Executes child processes with concurrent stdout/stderr reading (preventing pipe deadlocks)
/// and reliable process-tree termination on cancellation or timeout.
/// </summary>
internal static class ProcessRunner
{
    public static async Task<ProcessRunResult> RunAsync(
        string executable,
        IReadOnlyList<string> args,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            psi.WorkingDirectory = workingDirectory;
        }

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = new Process { StartInfo = psi };
        WindowsJobObject? job = null;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    job = new WindowsJobObject();
                }
                catch
                {
                    job = null;
                }
            }

            if (!proc.Start())
            {
                return new ProcessRunResult(-1, string.Empty, $"Failed to start '{executable}'.", false, false);
            }

            if (job is not null)
            {
                try
                {
                    job.AssignProcess(proc);
                }
                catch
                {
                    job.Dispose();
                    job = null;
                }
            }

            using var timeoutCts = timeout.HasValue
                ? new CancellationTokenSource(timeout.Value)
                : new CancellationTokenSource();
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            // Start both stream reads concurrently before waiting for exit to avoid stdout/stderr buffer deadlocks.
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(linkedCts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(linkedCts.Token);

            try
            {
                await proc.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                return new ProcessRunResult(proc.ExitCode, stdoutTask.Result, stderrTask.Result, false, false);
            }
            catch (OperationCanceledException)
            {
                TerminateProcessTree(proc, job);

                var timedOut = !cancellationToken.IsCancellationRequested && timeoutCts.IsCancellationRequested;
                var cancelled = cancellationToken.IsCancellationRequested;

                // Best-effort brief wait for process exit after kill
                try
                {
                    using var drainCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await proc.WaitForExitAsync(drainCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore wait errors after kill
                }

                var partialOut = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
                var partialErr = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty;
                return new ProcessRunResult(-1, partialOut, partialErr, timedOut, cancelled);
            }
        }
        finally
        {
            job?.Dispose();
        }
    }

    private static void TerminateProcessTree(Process proc, WindowsJobObject? job)
    {
        try
        {
            job?.Terminate();
        }
        catch
        {
            // Fall through to Process.Kill
        }

        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort termination
        }
    }
}
