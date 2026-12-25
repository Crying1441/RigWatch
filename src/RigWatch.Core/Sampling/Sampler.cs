using RigWatch.Core.Model;
using RigWatch.Core.Sensors;

namespace RigWatch.Core.Sampling;

/// <summary>
/// Polls every sensor source on a dedicated background thread. All downstream consumers
/// (aggregation, alerts, sessions, storage) run on this thread via <see cref="SampleTaken"/>.
/// </summary>
public sealed class Sampler : IDisposable
{
    private readonly IReadOnlyList<ISensorSource> _sources;
    private readonly Func<string?> _llmProcess;
    private readonly HashSet<ISensorSource> _failing = new();
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;
    private volatile bool _stopping;
    private TimeSpan _pollInterval = TimeSpan.FromSeconds(1);

    public Sampler(IReadOnlyList<ISensorSource> sources, Func<string?> llmProcess)
    {
        _sources = sources;
        _llmProcess = llmProcess;
    }

    /// <summary>Adds readings that depend on state outside the sources, e.g. how long a model has been idle.</summary>
    public Action<long, IDictionary<string, double>>? Enrich { get; set; }

    public event Action<Sample>? SampleTaken;
    public event Action<ISensorSource, Exception>? SourceFailed;
    public event Action<ISensorSource>? SourceRecovered;

    public IReadOnlyList<ISensorSource> Sources => _sources;

    public TimeSpan PollInterval
    {
        get => _pollInterval;
        set => _pollInterval = value < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : value;
    }

    public bool IsPaused { get; set; }

    public void Start()
    {
        if (_thread != null)
            return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "RigWatch sampler", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    private void Loop()
    {
        while (!_stopping)
        {
            var started = Environment.TickCount64;
            if (!IsPaused)
            {
                try
                {
                    Tick(TimeUtil.NowMs());
                }
                catch (Exception ex)
                {
                    // One bad sample must not end monitoring (an unhandled exception here would close the app).
                    System.Diagnostics.Debug.WriteLine($"RigWatch sample failed: {ex}");
                }
            }
            var elapsed = Environment.TickCount64 - started;
            var wait = (int)Math.Max(50, PollInterval.TotalMilliseconds - elapsed);
            _wake.WaitOne(wait);
        }
    }

    /// <summary>Reads all sources once. Public so tests and tools can drive sampling deterministically.</summary>
    public Sample Tick(long timestampMs)
    {
        var values = new Dictionary<string, double>(64);
        foreach (var source in _sources)
        {
            try
            {
                source.Read(values);
                if (_failing.Remove(source))
                    SourceRecovered?.Invoke(source);
            }
            catch (Exception ex)
            {
                if (_failing.Add(source))
                    SourceFailed?.Invoke(source, ex);
            }
        }

        AddDerived(values);
        Enrich?.Invoke(timestampMs, values);

        string? llm = null;
        try { llm = _llmProcess(); } catch { /* process enumeration can race with exits */ }

        var sample = new Sample(timestampMs, values, llm);
        SampleTaken?.Invoke(sample);
        return sample;
    }

    internal static void AddDerived(IDictionary<string, double> values)
    {
        if (values.TryGetValue(SensorKeys.GpuTempHotspot, out var hot) && values.TryGetValue(SensorKeys.GpuTempCore, out var core))
            values.TryAdd(SensorKeys.GpuTempDelta, hot - core);
    }

    public static IReadOnlyList<SensorInfo> DerivedSensors(string gpuName) => new[]
    {
        new SensorInfo(SensorKeys.GpuTempDelta, "GPU hotspot minus core", "°C", gpuName, SensorCategory.Temperature),
        new SensorInfo(SensorKeys.LlmIdleMinutes, "Loaded model idle", "min", "LLM", SensorCategory.Info),
        new SensorInfo(SensorKeys.LlmSpeed, "Token speed", "tok/s", "LLM", SensorCategory.Info),
    };

    public void Stop()
    {
        _stopping = true;
        _wake.Set();
        _thread?.Join(TimeSpan.FromSeconds(5));
        _thread = null;
    }

    public void Dispose()
    {
        Stop();
        _wake.Dispose();
    }
}
