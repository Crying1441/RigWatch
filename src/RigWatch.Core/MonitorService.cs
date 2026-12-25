using System.Diagnostics;
using RigWatch.Core.Model;
using RigWatch.Core.Rules;
using RigWatch.Core.Sampling;
using RigWatch.Core.Sensors;
using RigWatch.Core.Sessions;
using RigWatch.Core.Settings;
using RigWatch.Core.Storage;

namespace RigWatch.Core;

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
    private long _modelProbedMs;
    private int _modelProbeRunning;
    private volatile IReadOnlyList<string>? _probedModels;
    private bool _disposed;

    public MonitorService(AppSettings settings, RigWatchDb db, bool cpuSensorsActive)
    {
        _settings = settings.Clone();
        Db = db;
        CpuSensorsActive = cpuSensorsActive;

        var topology = CpuTopology.Detect();
        Nvml = new NvmlSource();
        Lhm = new LhmSource(cpuSensorsActive, topology.PerformanceCoreCount);
        var sources = new List<ISensorSource> { Nvml, Lhm, new WindowsCounterSource(topology) };

        _processWatcher = new LlmProcessWatcher(_settings.LlmProcesses);
        Ring = new RingBuffer(RingCapacity);
        _aggregator = new BucketAggregator(_settings.HistoryIntervalMinutes * 60);
        Alerts = new AlertEngine(_settings.AlertRules);
        Sessions = new LlmSessionTracker();
        Sampler = new Sampler(sources, _processWatcher.Current) { PollInterval = TimeSpan.FromSeconds(_settings.PollSeconds) };

        GpuName = Nvml.DeviceNames.FirstOrDefault() ?? "GPU";
        RegisterSensors(sources.SelectMany(s => s.Sensors));
        foreach (var known in Db.GetSensors())
            lock (_sensorLock)
                _sensors.TryAdd(known.Key, known);

        Db.CloseOrphanedSessions();

        Sampler.SampleTaken += OnSample;
        Sampler.SourceFailed += (src, ex) => Raise(new EventRecord(0, TimeUtil.NowMs(), EventKinds.SensorLost, Severity.Warning, null, null, $"{src.Name} stopped reporting: {ex.Message}"));
        Sampler.SourceRecovered += src => Raise(new EventRecord(0, TimeUtil.NowMs(), EventKinds.SensorRecovered, Severity.Info, null, null, $"{src.Name} is reporting again"));
        Sessions.Started += OnSessionStarted;
        Sessions.Ended += OnSessionEnded;

        _retentionTimer = new Timer(_ => RunRetention(), null, TimeSpan.FromMinutes(1), RetentionEvery);
    }

    public RigWatchDb Db { get; }
    public RingBuffer Ring { get; }
    public Sampler Sampler { get; }
    public AlertEngine Alerts { get; }
    public LlmSessionTracker Sessions { get; }
    public NvmlSource Nvml { get; }
    public LhmSource Lhm { get; }
    public string GpuName { get; }
    public bool CpuSensorsActive { get; }
    public Sample? Latest { get; private set; }
    public Notifications.RemoteNotifier Notifier { get; } = new();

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
            CpuSensorsActive ? "RigWatch started with CPU and board sensors" : "RigWatch started"));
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
        lock (_aggregator)
            SafeWrite(_aggregator.SetHistoryInterval(_settings.HistoryIntervalMinutes * 60));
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
        if (_probedModels is { } models)
        {
            _probedModels = null;
            Sessions.NoteModels(models);
        }
        if (_sessionId != null)
            MaybeProbeModels(sample);
        if (_sessionId is { } id && Sessions.Current is { } current && sample.TimestampMs - _sessionPersistedMs >= SessionPersistEvery.TotalMilliseconds)
        {
            _sessionPersistedMs = sample.TimestampMs;
            Try(() => Db.UpdateSession(id, null, current));
        }
        if (_sessionId != null)
            SessionChanged?.Invoke(Sessions.Current);

        SampleProcessed?.Invoke(sample);
    }

    /// <summary>Asks the runtimes which model is loaded at session start and then once a minute, off the sampler thread.</summary>
    private void MaybeProbeModels(Sample sample)
    {
        if (sample.TimestampMs - _modelProbedMs < 60_000 || Interlocked.Exchange(ref _modelProbeRunning, 1) == 1)
            return;
        _modelProbedMs = sample.TimestampMs;
        var process = sample.LlmProcess;
        var (ollama, lmStudio) = (_settings.OllamaUrl, _settings.LmStudioUrl);
        Task.Run(() =>
        {
            try
            {
                var models = LlmModelProbe.LoadedModels(process, ollama, lmStudio);
                if (models.Count > 0)
                    _probedModels = models;
            }
            finally
            {
                Interlocked.Exchange(ref _modelProbeRunning, 0);
            }
        });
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
        _modelProbedMs = 0;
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
            Debug.WriteLine($"RigWatch storage error: {ex}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _retentionTimer.Dispose();
        Sampler.Stop();
        Sessions.End();
        lock (_aggregator)
            SafeWrite(_aggregator.FlushAll());
        Raise(new EventRecord(0, TimeUtil.NowMs(), EventKinds.AppStop, Severity.Info, null, null, "RigWatch stopped"));
        foreach (var source in Sampler.Sources)
            source.Dispose();
        Sampler.Dispose();
    }
}
