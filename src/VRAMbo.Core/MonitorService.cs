using System.Diagnostics;
using VRAMbo.Core.Model;
using VRAMbo.Core.Rules;
using VRAMbo.Core.Sampling;
using VRAMbo.Core.Sensors;
using VRAMbo.Core.Sessions;
using VRAMbo.Core.Settings;
using VRAMbo.Core.Storage;

namespace VRAMbo.Core;

/// <summary>
/// Owns the sensor sources, sampler, aggregation, alerts, session tracking and storage. Everything except
/// the public events' subscribers runs on the sampler thread.
/// </summary>
public sealed class MonitorService : IDisposable
{
    public const int RingCapacity = 3600;
    private static readonly TimeSpan RetentionEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan SessionPersistEvery = TimeSpan.FromSeconds(60);

    private readonly object _sensorLock = new();
    private readonly Dictionary<string, SensorInfo> _sensors = new();
    private readonly BucketAggregator _aggregator;
    private readonly LlmProcessWatcher _processWatcher;
    private readonly Timer _retentionTimer;
    private AppSettings _settings;
    private long? _sessionId;
    private long _sessionPersistedMs;
    private readonly LlmIdleClock _idleClock = new();
    private readonly GpuProcessSource _gpuProcesses;
    private long _footprintSavedMs;
    private long _lastReplyMs;
    private volatile GenerationStat? _lastReply;
    private bool _disposed;

    public MonitorService(AppSettings settings, VRAMboDb db, bool cpuSensorsActive)
    {
        _settings = settings.Clone();
        Db = db;
        CpuSensorsActive = cpuSensorsActive;

        var topology = CpuTopology.Detect();
        Nvml = new NvmlSource();
        var adapters = GpuAdapters.Detect();
        // The driver installs its library even when no NVIDIA card is fitted, so count cards, not libraries.
        var nvidia = Nvml.IsAvailable ? Nvml.DeviceNames : new List<string>();
        var others = GpuAdapters.Choose(adapters, nvidia.Count);
        var mainGpu = nvidia.Count > 0
            ? adapters.FirstOrDefault(a => a.Name.Equals(nvidia[0], StringComparison.OrdinalIgnoreCase))
            : others.FirstOrDefault()?.Adapter;
        GpuName = nvidia.FirstOrDefault() ?? mainGpu?.Name ?? "GPU";

        Lhm = new LhmSource(gpu: true, cpuBoard: false, topology.PerformanceCoreCount, others);
        _processWatcher = new LlmProcessWatcher(_settings.LlmProcesses);
        _gpuProcesses = new GpuProcessSource(nvidia.FirstOrDefault() ?? mainGpu?.Name, mainGpu,
            nvidia.Count > 0 ? () => Nvml.ProcessLoad : null, _processWatcher.HarnessOf);
        var sources = new List<ISensorSource> { Nvml, Lhm, _gpuProcesses, new WindowsCounterSource(topology) };
        if (cpuSensorsActive)
            sources.Add(new HelperSource());
#if DEMO
        if (Simulated != null)
            (GpuName, sources) = (Simulated.GpuName, new List<ISensorSource> { Simulated });
#endif

        Ring = new RingBuffer(RingCapacity);
        _aggregator = new BucketAggregator(_settings.HistoryIntervalMinutes * 60);
        Alerts = new AlertEngine(_settings.AlertRules);
        Sessions = new LlmSessionTracker();
        Sampler = new Sampler(sources, CurrentHarness) { PollInterval = TimeSpan.FromSeconds(_settings.PollSeconds), Enrich = Enrich };
        Runtimes.ReplyFinished += OnReplyFinished;

        RegisterSensors(sources.SelectMany(s => s.Sensors));
        foreach (var known in Db.GetSensors())
            lock (_sensorLock)
                _sensors.TryAdd(known.Key, known);

        Db.CloseOrphanedSessions();
        DiscordUpdates = new Notifications.DiscordUpdater(db, Notifier, CollectReport);
        DiscordUpdates.Configure(_settings.RemoteAlerts.Discord, TimeUtil.NowMs(), starting: true);

        Sampler.SampleTaken += OnSample;
        Sampler.SourceFailed += (src, ex) => Raise(new EventRecord(0, TimeUtil.NowMs(), EventKinds.SensorLost, Severity.Warning, null, null, $"{src.Name} stopped reporting: {ex.Message}"));
        Sampler.SourceRecovered += src => Raise(new EventRecord(0, TimeUtil.NowMs(), EventKinds.SensorRecovered, Severity.Info, null, null, $"{src.Name} is reporting again"));
        Sessions.Started += OnSessionStarted;
        Sessions.Ended += OnSessionEnded;

        _retentionTimer = new Timer(_ => RunRetention(), null, TimeSpan.FromMinutes(1), RetentionEvery);
    }

    public VRAMboDb Db { get; }
    public RingBuffer Ring { get; }
    public Sampler Sampler { get; }
    public AlertEngine Alerts { get; }
    public LlmSessionTracker Sessions { get; }
    public NvmlSource Nvml { get; }
    public LhmSource Lhm { get; }
    public string GpuName { get; }
    public bool CpuSensorsActive { get; }
    public Sample? Latest { get; private set; }

    /// <summary>Loaded models, downloaded models and reply speeds.</summary>
    public LlmRuntimeMonitor Runtimes { get; } = new();

    /// <summary>The most recent reply whose speed was reported since VRAMbo started.</summary>
    public GenerationStat? LastReply => _lastReply;

    /// <summary>Programs using the GPU, largest VRAM first.</summary>
#if DEMO
    public IReadOnlyList<GpuProcess> GpuProcesses => Simulated?.Programs ?? _gpuProcesses.Processes;

    /// <summary>Stands in for this PC and its LLM apps, so a recording never shows what really runs here.</summary>
    public static ISimulatedPc? Simulated { get; set; }
#else
    public IReadOnlyList<GpuProcess> GpuProcesses => _gpuProcesses.Processes;
#endif

    /// <summary>The hardware maximum for a sensor, e.g. total VRAM for VRAM used.</summary>
    public SensorCapacity? Capacity(string key) => Latest is { } s ? SensorCapacity.For(key, s.Values) : null;

    public Notifications.RemoteNotifier Notifier { get; } = new();

    /// <summary>The reports posted to Discord on a schedule.</summary>
    public Notifications.DiscordUpdater DiscordUpdates { get; }

    /// <summary>Raised on the sampler thread after each sample is processed.</summary>
    public event Action<Sample>? SampleProcessed;

    public event Action<EventRecord>? EventRaised;
    public event Action<LlmSessionSummary?>? SessionChanged;

    public IReadOnlyDictionary<string, SensorInfo> Sensors
    {
        get { lock (_sensorLock) return new Dictionary<string, SensorInfo>(_sensors); }
    }

    public SensorInfo? Sensor(string key)
    {
        lock (_sensorLock)
            return _sensors.GetValueOrDefault(key);
    }

    public void Start()
    {
        Raise(new EventRecord(0, TimeUtil.NowMs(), EventKinds.AppStart, Severity.Info, null, null,
            CpuSensorsActive ? "VRAMbo started with CPU and board sensors" : "VRAMbo started"));
        BackfillRing();
        Sampler.Start();
    }

    /// <summary>Seeds the live buffer with the last hour of 10 s buckets so sparklines and short charts survive a restart.</summary>
    private void BackfillRing()
    {
        try
        {
            var now = TimeUtil.NowMs();
            var from = now - 3_600_000;
            var rows = new SortedDictionary<long, Dictionary<string, double>>();
            foreach (var key in Sensors.Keys)
            {
                foreach (var b in Db.QueryBuckets(key, Tier.Fine, from, now))
                {
                    var ts = b.StartMs + b.IntervalSeconds * 500L;
                    if (!rows.TryGetValue(ts, out var values))
                        rows[ts] = values = new Dictionary<string, double>();
                    values[key] = b.Avg;
                }
            }
            foreach (var (ts, values) in rows)
                Ring.Add(ts, values);
        }
        catch
        {
            // A missing backfill only costs a few minutes of sparkline.
        }
    }

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings.Clone();
        Sampler.PollInterval = TimeSpan.FromSeconds(_settings.PollSeconds);
        Alerts.SetRules(_settings.AlertRules);
        _processWatcher.SetNames(_settings.LlmProcesses);
        DiscordUpdates.Configure(_settings.RemoteAlerts.Discord, TimeUtil.NowMs());
        lock (_aggregator)
            SafeWrite(_aggregator.SetHistoryInterval(_settings.HistoryIntervalMinutes * 60));
    }

    /// <summary>The LLM app a session would belong to right now, or null when none is running.</summary>
    private string? CurrentHarness() =>
        GpuProcessSource.ActiveHarness(GpuProcesses) ?? _processWatcher.Running().FirstOrDefault()?.Harness;

    /// <summary>Runs before a sample is finished, on the sampler thread.</summary>
    private void Enrich(long nowMs, IDictionary<string, double> values)
    {
        var llmVram = values.TryGetValue(SensorKeys.GpuVramLlm, out var v) ? v : (double?)null;
        var s = _settings;
        var working = Sessions.IsWorking(new System.Collections.ObjectModel.ReadOnlyDictionary<string, double>(values))
                      || nowMs - Interlocked.Read(ref _lastReplyMs) < 5_000;
#if DEMO
        if (Simulated != null)
            Runtimes.Simulate(Simulated.Models, Simulated.TakeReply());
        else
#endif
        Runtimes.Update(nowMs, _processWatcher, llmVram, working, s.LmStudioUrl, s.OllamaUrl, s.ReadTokenSpeed);
        if (_idleClock.Update(nowMs, llmVram >= GpuProcessSource.EngineMinGb, working) is { } idle)
            values[SensorKeys.LlmIdleMinutes] = idle;
        // Held between replies so that a chat makes one line in a graph, and dropped when the session is over.
        if (_lastReply is { } reply && nowMs - Interlocked.Read(ref _lastReplyMs) < Sessions.IdleEndSeconds * 1000L)
            values[SensorKeys.LlmSpeed] = reply.TokensPerSecond;
    }

    private void OnReplyFinished(GenerationStat reply)
    {
        _lastReply = reply;
        Interlocked.Exchange(ref _lastReplyMs, TimeUtil.NowMs());
        Sessions.NoteReply(reply);
        Try(() => Db.AddReply(reply));
    }

    /// <summary>Remembers what a model really takes, so the Models page can judge fit from fact instead of a formula.</summary>
    private void MaybeSaveFootprint(Sample sample)
    {
        var loaded = Runtimes.State.Loaded;
        if (loaded.Count != 1 || Harness.KeepsModelInRam(loaded[0].Runtime) || sample.TimestampMs - _footprintSavedMs < 60_000 || !Runtimes.IsSettled(sample.TimestampMs)
            || sample.Get(SensorKeys.GpuVramLlm) is not { } vram || vram < GpuProcessSource.EngineMinGb)
            return;
        _footprintSavedMs = sample.TimestampMs;
        var total = vram + (sample.Get(SensorKeys.GpuVramSpill) ?? 0);
        Try(() => Db.SaveFootprint(new ModelFootprint(loaded[0].Id, loaded[0].Context ?? 0, total, sample.TimestampMs)));
    }

    private void OnSample(Sample sample)
    {
        Latest = sample;
        Ring.Add(sample.TimestampMs, sample.Values);
        RegisterNewKeys(sample);

        lock (_aggregator)
            SafeWrite(_aggregator.Add(sample.TimestampMs, sample.Values));

        foreach (var e in Alerts.Evaluate(sample))
            Raise(e);

        Sessions.Update(sample);
        if (_sessionId != null)
            Sessions.NoteModels(Runtimes.State.Loaded.Where(m => m.Runtime == Sessions.Current?.Process).Select(m => m.Description));
        MaybeSaveFootprint(sample);
        if (_sessionId is { } id && Sessions.Current is { } current && sample.TimestampMs - _sessionPersistedMs >= SessionPersistEvery.TotalMilliseconds)
        {
            _sessionPersistedMs = sample.TimestampMs;
            Try(() => Db.UpdateSession(id, null, current));
        }
        if (_sessionId != null)
            SessionChanged?.Invoke(Sessions.Current);

        _ = DiscordUpdates.Tick(sample.TimestampMs);
        SampleProcessed?.Invoke(sample);
    }

    /// <summary>What a scheduled update says about a period. Runs on a background thread.</summary>
    private Notifications.ReportData CollectReport(long fromMs, long toMs)
    {
        Notifications.RangeStats? Range(string key) => Notifications.RangeStats.For(Db, Ring, key, fromMs, toMs);
        return new Notifications.ReportData
        {
            FromMs = fromMs,
            ToMs = toMs,
            Now = Latest?.Values ?? new Dictionary<string, double>(),
            LoadedModels = Runtimes.State.Loaded.Select(m => m.Name).Distinct().ToList(),
            Core = Range(SensorKeys.GpuTempCore),
            Memory = Range(SensorKeys.GpuTempMemory),
            Power = Range(SensorKeys.GpuPower),
            Vram = Range(SensorKeys.GpuVramUsed),
            Finished = Db.QuerySessions(fromMs, toMs).Where(s => s.EndMs is { } end && end > fromMs && end <= toMs).Select(s => s.Summary).ToList(),
            Running = Sessions.Current,
            Alerts = Db.QueryEvents(fromMs, toMs, Severity.Warning).Where(e => e.TimestampMs > fromMs).ToList(),
            PricePerKwh = _settings.ElectricityPrice,
            Currency = _settings.CurrencySymbol,
        };
    }

    private void RegisterNewKeys(Sample sample)
    {
        List<string>? missing = null;
        lock (_sensorLock)
        {
            foreach (var key in sample.Values.Keys)
                if (!_sensors.ContainsKey(key))
                    (missing ??= new()).Add(key);
        }
        if (missing == null)
            return;
        // Derived sensors (e.g. hotspot minus core) register only once their inputs actually exist.
        var infos = Sampler.Sources.SelectMany(s => s.Sensors).Concat(Sampler.DerivedSensors(GpuName))
            .Where(s => missing.Contains(s.Key)).ToList();
        RegisterSensors(infos);
    }

    private void RegisterSensors(IEnumerable<SensorInfo> infos)
    {
        var list = infos.ToList();
        if (list.Count == 0)
            return;
        lock (_sensorLock)
            foreach (var s in list)
                _sensors[s.Key] = s;
        Try(() => Db.EnsureSensors(list));
    }

    private void OnSessionStarted(LlmSessionSummary s)
    {
        _sessionPersistedMs = s.StartMs;
        Try(() => _sessionId = Db.InsertSession(s.Process, s.StartMs, s));
        Raise(new EventRecord(0, s.StartMs, EventKinds.Session, Severity.Info, null, null, $"LLM session started ({s.Process})"));
        SessionChanged?.Invoke(s);
    }

    private void OnSessionEnded(LlmSessionSummary s)
    {
        if (_sessionId is { } id)
            Try(() => Db.UpdateSession(id, s.EndMs, s));
        _sessionId = null;
        var minutes = s.DurationSeconds / 60.0;
        Raise(new EventRecord(0, s.EndMs, EventKinds.Session, Severity.Info, null, null,
            $"LLM session ended ({s.Process}{(s.Model != null ? $" · {s.Model}" : "")}, {minutes:0.#} min, peak GPU {s.PeakGpuCore:0} °C, {s.EnergyWh:0.#} Wh)"));
        Try(() => Notifier.OnSessionEnded(_settings.RemoteAlerts, s, _settings.ElectricityPrice, _settings.CurrencySymbol));
        SessionChanged?.Invoke(null);
    }

    private void Raise(EventRecord e)
    {
        var stored = e;
        Try(() => stored = e with { Id = Db.AddEvent(e) });
        Try(() => Notifier.OnEvent(_settings.RemoteAlerts, stored, Latest, Sessions.Current));
        EventRaised?.Invoke(stored);
    }

    private void RunRetention()
    {
        Try(() => Retention.Apply(Db, _settings.Retention, TimeUtil.NowMs()));
    }

    private void SafeWrite(IReadOnlyList<BucketRow> rows)
    {
        if (rows.Count > 0)
            Try(() => Db.WriteBuckets(rows));
    }

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"VRAMbo storage error: {ex}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _retentionTimer.Dispose();
        Sampler.Stop();
        Runtimes.Dispose();
        Sessions.End();
        lock (_aggregator)
            SafeWrite(_aggregator.FlushAll());
        Raise(new EventRecord(0, TimeUtil.NowMs(), EventKinds.AppStop, Severity.Info, null, null, "VRAMbo stopped"));
        foreach (var source in Sampler.Sources)
            source.Dispose();
        Sampler.Dispose();
    }
}
