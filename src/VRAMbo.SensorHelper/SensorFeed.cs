using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using VRAMbo.Core.Sensors;

namespace VRAMbo.Helper;

/// <summary>
/// Sends the readings to whoever is connected, once a second, and never reads anything back. The sensors are only
/// read while someone listens.
/// </summary>
internal sealed class SensorFeed(string pipeName, Func<HelperReading[]> read)
{
    /// <summary>More than one, for several people signed in to the same PC.</summary>
    private const int Listeners = 4;
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(1), WriteLimit = TimeSpan.FromSeconds(5);

    private readonly object _lock = new();
    private byte[] _message = [];
    private long _readMs = long.MinValue / 2;
    private int _connected;
    private long _lastUsedMs;

    /// <summary>Runs until stopped, or until nobody has been connected for <paramref name="idleLimit"/>.</summary>
    public async Task RunAsync(TimeSpan idleLimit, CancellationToken stop)
    {
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(stop);
        _lastUsedMs = Environment.TickCount64;
        // Fails if another program already has a pipe with this name.
        var first = Open(PipeOptions.FirstPipeInstance);
        var listeners = Enumerable.Range(0, Listeners).Select(i => ListenAsync(i == 0 ? first : Open(), ending.Token)).ToArray();
        try
        {
            while (Volatile.Read(ref _connected) > 0 || Environment.TickCount64 - Volatile.Read(ref _lastUsedMs) < idleLimit.TotalMilliseconds)
                await Task.Delay(500, stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Asked to stop.
        }
        ending.Cancel();
        await Task.WhenAll(listeners).ConfigureAwait(false);
    }

    private async Task ListenAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        while (true)
        {
            try
            {
                using (pipe)
                {
                    await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                    Interlocked.Increment(ref _connected);
                    try
                    {
                        await SendAsync(pipe, stop).ConfigureAwait(false);
                    }
                    finally
                    {
                        Volatile.Write(ref _lastUsedMs, Environment.TickCount64);
                        Interlocked.Decrement(ref _connected);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                // The listener left or stopped reading, or the helper is stopping.
            }
            if (stop.IsCancellationRequested)
                return;
            pipe = Open();
        }
    }

    private async Task SendAsync(Stream pipe, CancellationToken stop)
    {
        while (true)
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                limit.CancelAfter(WriteLimit);
                await pipe.WriteAsync(Latest(), limit.Token).ConfigureAwait(false);
            }
            await Task.Delay(Every, stop).ConfigureAwait(false);
        }
    }

    /// <summary>Several listeners share a reading instead of each asking the hardware.</summary>
    private byte[] Latest()
    {
        lock (_lock)
        {
            if (Environment.TickCount64 - _readMs >= Every.TotalMilliseconds * 0.9)
            {
                _message = HelperProtocol.Encode(read());
                _readMs = Environment.TickCount64;
            }
            return _message;
        }
    }

    private NamedPipeServerStream Open(PipeOptions extra = PipeOptions.None) =>
        NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.Out, Listeners, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | extra, 0, 0, Access());

    private static PipeSecurity Access()
    {
        var security = new PipeSecurity();
        using var self = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new PipeAccessRule(self.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        // Whoever sits at this PC may read, and nobody over the network.
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.Read | PipeAccessRights.Synchronize, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return security;
    }
}
