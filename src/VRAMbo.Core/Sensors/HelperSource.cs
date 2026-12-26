using System.ComponentModel;
using System.IO.Pipes;
using System.Security.Principal;
using VRAMbo.Core.Model;
using VRAMbo.Core.Platform;

namespace VRAMbo.Core.Sensors;

/// <summary>
/// CPU, motherboard and drive sensors, as read by the sensor helper. The helper is a Windows service with admin rights
/// that is started here and ends by itself a little after VRAMbo stops listening.
/// </summary>
public sealed class HelperSource : ISensorSource
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private readonly string _pipeName;
    private readonly Action _startHelper;
    private readonly long _staleMs;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private readonly Dictionary<string, SensorInfo> _sensors = new();
    private readonly Task _listening;
    private HelperReading[]? _latest;
    private long _latestMs;

    public HelperSource() : this(HelperProtocol.PipeName, () => ServiceControl.Start(HelperProtocol.ServiceName), TimeSpan.FromSeconds(10))
    {
    }

    internal HelperSource(string pipeName, Action startHelper, TimeSpan staleAfter)
    {
        (_pipeName, _startHelper, _staleMs) = (pipeName, startHelper, (long)staleAfter.TotalMilliseconds);
        _listening = Task.Run(ListenAsync);
    }

    public string Name => HelperProtocol.DisplayName;

    public IReadOnlyList<SensorInfo> Sensors
    {
        get { lock (_lock) return _sensors.Values.ToList(); }
    }

    public void Read(IDictionary<string, double> values)
    {
        lock (_lock)
        {
            // Nothing yet: the helper is still starting.
            if (_latest == null)
                return;
            if (Environment.TickCount64 - _latestMs > _staleMs)
                throw new IOException("no readings from the helper");
            foreach (var r in _latest)
                values.Put(r.Key, r.Value);
        }
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                _startHelper();
                // Anonymous: the other side learns nothing about this user and can't act as them.
                await using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.In, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
                await pipe.ConnectAsync(5_000, _stop.Token).ConfigureAwait(false);
                while (true)
                    Keep(await HelperProtocol.ReadAsync(pipe, _stop.Token).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or Win32Exception or InvalidDataException or UnauthorizedAccessException
                                           or OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine($"Sensor helper unavailable: {ex.Message}");
            }
            try
            {
                await Task.Delay(RetryDelay, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void Keep(HelperReading[] readings)
    {
        lock (_lock)
        {
            (_latest, _latestMs) = (readings, Environment.TickCount64);
            foreach (var r in readings)
                _sensors.TryAdd(r.Key, new SensorInfo(r.Key, r.Name, r.Unit, r.Hardware, r.Category));
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listening.Wait(TimeSpan.FromSeconds(2));
    }
}
