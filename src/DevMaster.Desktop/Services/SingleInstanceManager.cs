using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace DevMaster.Desktop.Services;

/// <summary>
/// Enforces single-instance desktop execution and forwards activation signals over a user-scoped named pipe.
/// </summary>
public sealed class SingleInstanceManager : IDisposable
{
    public const string DefaultMutexName = @"Local\DevMaster";
    public const string DefaultPipeName = "DevMaster.SingleInstance";
    private const string OpenCommand = "OPEN";

    private readonly string _mutexName;
    private readonly string _pipeName;
    private Mutex? _mutex;
    private CancellationTokenSource? _pipeCts;
    private Task? _pipeTask;

    public SingleInstanceManager(
        string mutexName = DefaultMutexName,
        string pipeName = DefaultPipeName)
    {
        _mutexName = mutexName;
        _pipeName = pipeName;
    }

    public bool TryAcquireOrNotifyExisting(int connectTimeoutMs = 2000)
    {
        var mutex = new Mutex(initiallyOwned: true, name: _mutexName, createdNew: out var createdNew);
        if (createdNew)
        {
            _mutex = mutex;
            return true;
        }

        mutex.Dispose();
        TryNotifyExistingInstance(_pipeName, connectTimeoutMs);
        return false;
    }

    public static bool TryNotifyExistingInstance(
        string pipeName = DefaultPipeName,
        int connectTimeoutMs = 2000)
    {
        try
        {
            using var client = new NamedPipeClientStream(
                serverName: ".",
                pipeName: pipeName,
                direction: PipeDirection.Out,
                options: PipeOptions.None,
                impersonationLevel: TokenImpersonationLevel.Identification);

            client.Connect(connectTimeoutMs);
            using var writer = new StreamWriter(client, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };
            writer.WriteLine(OpenCommand);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void StartPipeServer(Action onOpenRequested)
    {
        ArgumentNullException.ThrowIfNull(onOpenRequested);
        _pipeCts = new CancellationTokenSource();
        _pipeTask = Task.Run(() => ListenLoopAsync(onOpenRequested, _pipeCts.Token));
    }

    private async Task ListenLoopAsync(Action onOpenRequested, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var server = CreateCurrentUserPipeServer(_pipeName);
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (string.Equals(line?.Trim(), OpenCommand, StringComparison.OrdinalIgnoreCase))
                {
                    onOpenRequested();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal static NamedPipeServerStream CreateCurrentUserPipeServer(string pipeName)
    {
        var pipeSecurity = new PipeSecurity();
        var currentUser = WindowsIdentity.GetCurrent().User;
        if (currentUser is not null)
        {
            pipeSecurity.AddAccessRule(new PipeAccessRule(
                currentUser,
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
        }

        return NamedPipeServerStreamAcl.Create(
            pipeName: pipeName,
            direction: PipeDirection.In,
            maxNumberOfServerInstances: 1,
            transmissionMode: PipeTransmissionMode.Byte,
            options: PipeOptions.Asynchronous,
            inBufferSize: 256,
            outBufferSize: 256,
            pipeSecurity: pipeSecurity);
    }

    public void Dispose()
    {
        if (_pipeCts is not null)
        {
            _pipeCts.Cancel();
            try
            {
                _pipeTask?.Wait(TimeSpan.FromSeconds(1));
            }
            catch
            {
                // Best effort shutdown.
            }
            _pipeCts.Dispose();
            _pipeCts = null;
        }

        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // Mutex may already be released.
            }
            _mutex.Dispose();
            _mutex = null;
        }
    }
}
