using RigWatch.Core.Model;

namespace RigWatch.Core.Sessions;

/// <summary>
/// Turns samples into LLM sessions. A session starts when a known runtime is running and doing GPU work, and ends
/// once it has been idle (or gone) for <see cref="IdleEndSeconds"/>. Work is judged by the runtime's own GPU load
/// where the driver reports it, so a game running next to an idle LM Studio doesn't count.
/// </summary>
public sealed class LlmSessionTracker
{
    /// <summary>Attributed load is already specific to the runtime, so much less of it is proof of work.</summary>
    public const double AttributedLoadThreshold = 5;

    /// <summary>How long another app has to be the one working before its work becomes a session of its own.</summary>
    internal const int SwitchSeconds = 15;

    private readonly object _lock = new();
    private readonly List<GenerationStat> _replies = new();
    private Stats? _stats;
    private long? _otherSinceMs;

    public LlmSessionTracker(double gpuLoadThreshold = 20, int idleEndSeconds = 120)
    {
        GpuLoadThreshold = gpuLoadThreshold;
        IdleEndSeconds = idleEndSeconds;
    }

    /// <summary>Whole-GPU load that counts as work when the driver can't say which program caused it.</summary>
    public double GpuLoadThreshold { get; }
    public int IdleEndSeconds { get; }

    public event Action<LlmSessionSummary>? Started;
    public event Action<LlmSessionSummary>? Ended;

    /// <summary>Snapshot of the active session, or null when idle.</summary>
    public LlmSessionSummary? Current => _stats?.ToSummary();

    public bool IsWorking(IReadOnlyDictionary<string, double> values) =>
        values.TryGetValue(SensorKeys.GpuLoadLlm, out var own) ? own >= AttributedLoadThreshold
            : values.TryGetValue(SensorKeys.GpuLoadCore, out var load) && load > GpuLoadThreshold;

    public void Update(Sample sample)
    {
        List<GenerationStat> replies;
        lock (_lock)
        {
            replies = _replies.ToList();
            _replies.Clear();
        }

        // A reply can finish between two polls, so a report of one is proof of work too.
        var busy = replies.Count > 0 || (sample.LlmProcess != null && IsWorking(sample.Values));

        // A finished reply names its app for certain; otherwise it is the one putting the most load on the GPU.
        var worker = replies.Count > 0 ? replies[^1].Runtime : sample.LlmProcess;

        if (_stats != null && busy && worker != null && worker != _stats.Process)
        {
            _otherSinceMs ??= sample.TimestampMs;
            if (sample.TimestampMs - _otherSinceMs >= SwitchSeconds * 1000L)
                End();
        }
        else if (busy)
        {
            _otherSinceMs = null;
        }

        if (_stats == null)
        {
            if (!busy)
                return;
            _stats = new Stats(worker!, sample.TimestampMs);
            _stats.Add(sample, replies);
            Started?.Invoke(_stats.ToSummary());
            return;
        }

        if (busy)
        {
            _stats.Add(sample, replies);
            return;
        }

        _stats.AddIdle(sample);
        if (sample.TimestampMs - _stats.LastBusyMs >= IdleEndSeconds * 1000L)
            End();
    }

    /// <summary>Records a finished reply. It is counted with the next sample. Safe to call from any thread.</summary>
    public void NoteReply(GenerationStat reply)
    {
        lock (_lock)
            _replies.Add(reply);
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
        _otherSinceMs = null;
        Ended?.Invoke(summary);
    }

    private sealed class Stats
    {
        // Longer gaps mean sampling was paused or the PC slept; that time isn't counted as load.
        private const double MaxGapSeconds = 15;
        private readonly Agg _core = new(), _hot = new(), _mem = new(), _power = new(), _load = new();
        private double? _peakVramGb, _peakVramPct, _peakCpu, _prevMeterWh;
        private double _thermalSeconds, _powerSeconds, _energyWh, _idleWh, _outputSeconds, _firstTokenSum;
        private long _prevMs, _promptTokens, _outputTokens;
        private int _replies, _firstTokenCount;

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

        public void Add(Sample s, IReadOnlyList<GenerationStat> replies)
        {
            var dt = Step(s, out var wh);
            // Pauses inside a session belong to it; the idle tail after the last activity doesn't.
            _energyWh += _idleWh + wh;
            _idleWh = 0;
            LastBusyMs = s.TimestampMs;

            _core.Add(s.Get(SensorKeys.GpuTempCore));
            _hot.Add(s.Get(SensorKeys.GpuTempHotspot));
            _mem.Add(s.Get(SensorKeys.GpuTempMemory));
            _load.Add(s.Get(SensorKeys.GpuLoadCore));
            _power.Add(s.Get(SensorKeys.GpuPower));

            _peakVramGb = Max(_peakVramGb, s.Get(SensorKeys.GpuVramUsed));
            _peakVramPct = Max(_peakVramPct, s.Get(SensorKeys.GpuVramPct));
            _peakCpu = Max(_peakCpu, s.Get(SensorKeys.CpuTempPackage));

            if (s.Get(SensorKeys.GpuThrottleThermal) is > 0)
                _thermalSeconds += dt;
            if (s.Get(SensorKeys.GpuThrottlePower) is > 0)
                _powerSeconds += dt;

            // Another app can answer something small in the meantime; that isn't this session's work.
            foreach (var r in replies.Where(r => r.Runtime == Process))
            {
                _replies++;
                _promptTokens += r.PromptTokens;
                _outputTokens += r.OutputTokens;
                _outputSeconds += r.OutputTokens / r.TokensPerSecond;
                if (r.FirstTokenSeconds is { } first)
                {
                    _firstTokenSum += first;
                    _firstTokenCount++;
                }
            }
        }

        public void AddIdle(Sample s)
        {
            Step(s, out var wh);
            _idleWh += wh;
        }

        private double Step(Sample s, out double wh)
        {
            var dt = Math.Clamp((s.TimestampMs - _prevMs) / 1000.0, 0, MaxGapSeconds);
            _prevMs = s.TimestampMs;

            var meter = s.Get(SensorKeys.GpuEnergyTotal);
            // The meter restarts from zero with the driver, so only a forward step is usable.
            wh = meter is { } now && _prevMeterWh is { } before && now >= before
                ? now - before
                : (s.Get(SensorKeys.GpuPower) ?? 0) * dt / 3600.0;
            _prevMeterWh = meter;
            return dt;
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
            Replies = _replies,
            PromptTokens = _promptTokens,
            OutputTokens = _outputTokens,
            AvgTokensPerSecond = _outputSeconds > 0 ? _outputTokens / _outputSeconds : null,
            AvgFirstTokenSeconds = _firstTokenCount > 0 ? _firstTokenSum / _firstTokenCount : null,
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

/// <summary>Measures how long a loaded model has gone unused.</summary>
public sealed class LlmIdleClock
{
    private long? _lastWorkMs;

    /// <summary>Returns idle minutes, or null when no model is loaded.</summary>
    public double? Update(long nowMs, bool modelLoaded, bool working)
    {
        if (!modelLoaded)
        {
            _lastWorkMs = null;
            return null;
        }
        if (working || _lastWorkMs is not { } last)
        {
            _lastWorkMs = nowMs;
            return 0;
        }
        return Math.Max(0, (nowMs - last) / 60_000.0);
    }
}
