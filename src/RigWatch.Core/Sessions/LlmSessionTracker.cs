using RigWatch.Core.Model;

namespace RigWatch.Core.Sessions;

/// <summary>
/// Turns samples into LLM sessions. A session starts when a known runtime is running and the GPU is busy,
/// and ends once it has been idle (or gone) for <see cref="IdleEndSeconds"/>.
/// </summary>
public sealed class LlmSessionTracker
{
    private Stats? _stats;

    public LlmSessionTracker(double gpuLoadThreshold = 20, int idleEndSeconds = 120)
    {
        GpuLoadThreshold = gpuLoadThreshold;
        IdleEndSeconds = idleEndSeconds;
    }

    public double GpuLoadThreshold { get; }
    public int IdleEndSeconds { get; }

    public event Action<LlmSessionSummary>? Started;
    public event Action<LlmSessionSummary>? Ended;

    /// <summary>Snapshot of the active session, or null when idle.</summary>
    public LlmSessionSummary? Current => _stats?.ToSummary();

    public void Update(Sample sample)
    {
        var busy = sample.LlmProcess != null && sample.Get(SensorKeys.GpuLoadCore) is { } load && load > GpuLoadThreshold;

        if (_stats == null)
        {
            if (!busy)
                return;
            _stats = new Stats(sample.LlmProcess!, sample.TimestampMs);
            _stats.Add(sample);
            Started?.Invoke(_stats.ToSummary());
            return;
        }

        if (busy)
        {
            _stats.Add(sample);
            return;
        }

        if (sample.TimestampMs - _stats.LastBusyMs >= IdleEndSeconds * 1000L)
            End();
    }

    /// <summary>Records models reported by the runtime for the active session (call on the sampler thread).</summary>
    public void NoteModels(IEnumerable<string> models)
    {
        if (_stats == null)
            return;
        foreach (var m in models)
            if (!_stats.Models.Contains(m))
                _stats.Models.Add(m);
    }

    /// <summary>Ends the active session immediately, e.g. when the app exits.</summary>
    public void End()
    {
        if (_stats == null)
            return;
        var summary = _stats.ToSummary();
        _stats = null;
        Ended?.Invoke(summary);
    }

    private sealed class Stats
    {
        private const double MaxGapSeconds = 5;
        private readonly Agg _core = new(), _hot = new(), _mem = new(), _power = new(), _load = new();
        private double? _peakVramGb, _peakVramPct, _peakCpu;
        private double _thermalSeconds, _powerSeconds, _energyWh;
        private long _prevMs;

        public Stats(string process, long startMs)
        {
            Process = process;
            StartMs = startMs;
            LastBusyMs = startMs;
            _prevMs = startMs;
        }

        public string Process { get; }
        public List<string> Models { get; } = new();
        public long StartMs { get; }
        public long LastBusyMs { get; private set; }

        public void Add(Sample s)
        {
            var dt = Math.Clamp((s.TimestampMs - _prevMs) / 1000.0, 0, MaxGapSeconds);
            _prevMs = s.TimestampMs;
            LastBusyMs = s.TimestampMs;

            _core.Add(s.Get(SensorKeys.GpuTempCore));
            _hot.Add(s.Get(SensorKeys.GpuTempHotspot));
            _mem.Add(s.Get(SensorKeys.GpuTempMemory));
            _load.Add(s.Get(SensorKeys.GpuLoadCore));
            var power = s.Get(SensorKeys.GpuPower);
            _power.Add(power);
            if (power is { } w)
                _energyWh += w * dt / 3600.0;

            _peakVramGb = Max(_peakVramGb, s.Get(SensorKeys.GpuVramUsed));
            _peakVramPct = Max(_peakVramPct, s.Get(SensorKeys.GpuVramPct));
            _peakCpu = Max(_peakCpu, s.Get(SensorKeys.CpuTempPackage));

            if (s.Get(SensorKeys.GpuThrottleThermal) is > 0)
                _thermalSeconds += dt;
            if (s.Get(SensorKeys.GpuThrottlePower) is > 0)
                _powerSeconds += dt;
        }

        private static double? Max(double? a, double? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);

        public LlmSessionSummary ToSummary() => new()
        {
            Process = Process,
            Model = Models.Count > 0 ? string.Join(", ", Models) : null,
            StartMs = StartMs,
            EndMs = LastBusyMs,
            DurationSeconds = (LastBusyMs - StartMs) / 1000.0,
            PeakGpuCore = _core.Max,
            AvgGpuCore = _core.Avg,
            PeakHotspot = _hot.Max,
            AvgHotspot = _hot.Avg,
            PeakMemoryJunction = _mem.Max,
            AvgMemoryJunction = _mem.Avg,
            PeakVramGb = _peakVramGb,
            PeakVramPct = _peakVramPct,
            AvgPowerW = _power.Avg,
            PeakPowerW = _power.Max,
            AvgGpuLoad = _load.Avg,
            PeakCpuPackage = _peakCpu,
            ThermalThrottleSeconds = _thermalSeconds,
            PowerThrottleSeconds = _powerSeconds,
            EnergyWh = _energyWh,
        };
    }

    private sealed class Agg
    {
        private double _sum;
        private int _count;
        public double? Max { get; private set; }
        public double? Avg => _count > 0 ? _sum / _count : null;

        public void Add(double? v)
        {
            if (v is not { } x)
                return;
            _sum += x;
            _count++;
            Max = Max is { } m ? Math.Max(m, x) : x;
        }
    }
}
