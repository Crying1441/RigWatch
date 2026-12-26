using System.Text.RegularExpressions;

namespace RigWatch.Core.Sessions;

public sealed record LlmRuntimeState(IReadOnlyList<LoadedModel> Loaded, IReadOnlyList<LibraryModel> Library)
{
    public static readonly LlmRuntimeState Empty = new(Array.Empty<LoadedModel>(), Array.Empty<LibraryModel>());
}

/// <summary>
/// Keeps track of which models are loaded and how fast they reply. Runtimes are asked in the background, only
/// while they are running, to stay out of their way: LM Studio and Ollama when their VRAM use changes or once a
/// minute, the others every couple of seconds while they work and every ten while they don't.
/// </summary>
public sealed partial class LlmRuntimeMonitor : IDisposable
{
    private const long ProbeEveryMs = 60_000;
    private const long LibraryEveryMs = 10 * 60_000;
    private const double VramStepGb = 0.25;
    private const long BusyPollMs = 2_000;
    private const long IdlePollMs = 10_000;

    private readonly LmStudioSpeedReader _speed = new();
    private IReadOnlyList<string> _running = Array.Empty<string>();
    private string _lmStudioUrl = LlmModelProbe.DefaultLmStudioUrl;
    private string _ollamaUrl = LlmModelProbe.DefaultOllamaUrl;
    private double _vramSeen;
    private long _vramChangedMs, _probedMs = long.MinValue / 2, _libraryMs = long.MinValue / 2;
    private long _busyMs = long.MinValue / 2, _polledMs = long.MinValue / 2;
    private int _probing, _polling;
    private volatile bool _disposed;

    // The two background jobs each own one part of the state; the lock only guards putting them together.
    private readonly object _stateLock = new();
    private LlmRuntimeState _probed = LlmRuntimeState.Empty;
    private IReadOnlyList<LoadedModel> _polled = Array.Empty<LoadedModel>();
    private volatile LlmRuntimeState _state = LlmRuntimeState.Empty;

    private readonly IReadOnlyList<IHarnessReader> _readers;

    public LlmRuntimeMonitor()
    {
        _speed.Received += OnSpeed;
        var strataLogs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Strata", "runtime");
        _readers = new IHarnessReader[]
        {
            new UnslothReader(),
            new EngineServerReader(Harness.Strata, "strata", strataLogs),
            new EngineServerReader(Harness.Basalt, "basalt"),
            new LlamaServerReader(),
        };
    }

    public LlmRuntimeState State => _state;

    /// <summary>Raised on a background thread when the loaded models or the library changed.</summary>
    public event Action? Changed;

    /// <summary>Raised on a background thread for each finished reply; the model id matches <see cref="LoadedModel.Id"/>.</summary>
    public event Action<GenerationStat>? ReplyFinished;

    /// <summary>True when the loaded list was read after VRAM last changed, so the two belong together.</summary>
    public bool IsSettled(long nowMs) => _probedMs > _vramChangedMs && nowMs - _vramChangedMs > 20_000;

#if DEMO
    public void Simulate(LlmRuntimeState state, GenerationStat? reply)
    {
        var changed = !ReferenceEquals(state, _state);
        _state = state;
        if (changed)
            Changed?.Invoke();
        if (reply != null)
            ReplyFinished?.Invoke(reply);
    }
#endif

    /// <summary>Call once per sample; returns immediately.</summary>
    /// <param name="busy">A model is working right now, so replies are about to finish.</param>
    public void Update(long nowMs, LlmProcessWatcher watcher, double? llmVramGb, bool busy, string lmStudioUrl, string ollamaUrl, bool readSpeed)
    {
        (_lmStudioUrl, _ollamaUrl) = (lmStudioUrl, ollamaUrl);
        var processes = watcher.Running();
        var running = processes.Select(p => p.Harness).Distinct().ToList();
        var runtimesChanged = !running.SequenceEqual(_running);
        _running = running;

        if (busy)
            _busyMs = nowMs;
        if (runtimesChanged || nowMs - _polledMs >= (nowMs - _busyMs < 10_000 ? BusyPollMs : IdlePollMs))
            Poll(nowMs, watcher, processes, readSpeed);

        if (Math.Abs((llmVramGb ?? 0) - _vramSeen) >= VramStepGb)
        {
            _vramSeen = llmVramGb ?? 0;
            _vramChangedMs = nowMs;
        }
        // Loading takes a while; look once VRAM has held still for a moment, not on every step up.
        var settledSinceProbe = _probedMs <= _vramChangedMs && nowMs - _vramChangedMs >= 3_000;
        if (runtimesChanged || settledSinceProbe || nowMs - _probedMs >= ProbeEveryMs)
            Probe(nowMs, readSpeed);
    }

    /// <summary>Re-reads the list of downloaded models at the next sample.</summary>
    public void RefreshSoon()
    {
        _libraryMs = long.MinValue / 2;
        _probedMs = long.MinValue / 2;
    }

    private void Poll(long nowMs, LlmProcessWatcher watcher, IReadOnlyList<LlmProcess> processes, bool readSpeed)
    {
        if (_disposed || Interlocked.Exchange(ref _polling, 1) == 1)
            return;
        _polledMs = nowMs;
        // The watcher belongs to the sampler thread, so collect what the readers need before leaving it.
        var polls = _readers.ToDictionary(r => r, r => processes.Any(p => p.Harness == r.Harness)
            ? new HarnessPoll(processes.Where(p => p.Harness == r.Harness).ToList(), watcher.ServerPids(r.Harness), readSpeed, nowMs)
            : null);
        Task.Run(() =>
        {
            try
            {
                foreach (var (reader, poll) in polls)
                {
                    try
                    {
                        if (poll == null)
                            reader.Reset();
                        else
                            reader.Poll(poll, stat => ReplyFinished?.Invoke(stat));
                    }
                    catch (Exception ex)
                    {
                        // One app changing its format must not stop the others from being read.
                        System.Diagnostics.Debug.WriteLine($"Reading {reader.Harness} failed: {ex}");
                    }
                }
                lock (_stateLock)
                    _polled = _readers.SelectMany(r => r.Loaded).ToList();
                Publish();
            }
            finally
            {
                Interlocked.Exchange(ref _polling, 0);
            }
        });
    }

    private void Publish()
    {
        bool changed;
        lock (_stateLock)
        {
            var next = new LlmRuntimeState(_probed.Loaded.Concat(_polled).ToList(), _probed.Library);
            changed = !next.Loaded.SequenceEqual(_state.Loaded) || !next.Library.SequenceEqual(_state.Library);
            if (changed)
                _state = next;
        }
        if (changed)
            Changed?.Invoke();
    }

    private void Probe(long nowMs, bool readSpeed)
    {
        if (_disposed || Interlocked.Exchange(ref _probing, 1) == 1)
            return;
        _probedMs = nowMs;
        var running = _running;
        var wantLibrary = nowMs - _libraryMs >= LibraryEveryMs;
        Task.Run(() =>
        {
            try
            {
                var lmStudio = running.Contains(Harness.LmStudio);
                _speed.SetActive(lmStudio && readSpeed && !_disposed);
                var next = Read(running, lmStudio, wantLibrary);
                if (wantLibrary)
                    _libraryMs = nowMs;
                lock (_stateLock)
                    _probed = next;
                Publish();
            }
            finally
            {
                Interlocked.Exchange(ref _probing, 0);
            }
        });
    }

    private LlmRuntimeState Read(IReadOnlyList<string> running, bool lmStudio, bool wantLibrary)
    {
        var old = _probed;
        var loaded = new List<LoadedModel>();
        var library = new List<LibraryModel>();

        // Keep what was known about a runtime that is running but didn't answer this time.
        void Keep(string runtime, bool loadedToo)
        {
            if (loadedToo)
                loaded.AddRange(old.Loaded.Where(m => m.Runtime == runtime));
            library.AddRange(old.Library.Where(m => m.Runtime == runtime));
        }

        if (lmStudio)
        {
            if (LlmModelProbe.FromLmStudioApi(_lmStudioUrl) is { } api)
            {
                loaded.AddRange(api.Loaded);
                library.AddRange(ModelFiles.Locate(api.Library));
            }
            else
            {
                var fromCli = LlmModelProbe.LoadedFromLmsCli();
                if (fromCli != null)
                    loaded.AddRange(fromCli);
                if (wantLibrary && LlmModelProbe.LibraryFromLmsCli() is { } files)
                    library.AddRange(ModelFiles.Locate(files));
                else
                    Keep(LlmModelProbe.LmStudio, loadedToo: false);
                if (fromCli == null)
                    loaded.AddRange(old.Loaded.Where(m => m.Runtime == LlmModelProbe.LmStudio));
            }
        }

        if (running.Contains(Harness.Ollama))
        {
            if (LlmModelProbe.LoadedFromOllama(_ollamaUrl) is { } models)
            {
                loaded.AddRange(models);
                if (wantLibrary && LlmModelProbe.LibraryFromOllama(_ollamaUrl) is { } files)
                    library.AddRange(ModelFiles.Locate(files));
                else
                    Keep(LlmModelProbe.Ollama, loadedToo: false);
            }
            else
            {
                Keep(LlmModelProbe.Ollama, loadedToo: true);
            }
        }
        return new LlmRuntimeState(loaded, library);
    }

    private void OnSpeed(GenerationStat stat)
    {
        var model = _state.Loaded.FirstOrDefault(m => m.InstanceId == stat.ModelId);
        // Second copies of a model are named "model:2".
        var id = model?.Id ?? CopySuffix().Replace(stat.ModelId, "");
        ReplyFinished?.Invoke(stat with { ModelId = id });
    }

    [GeneratedRegex(@":\d+$")]
    private static partial Regex CopySuffix();

    public void Dispose()
    {
        _disposed = true;
        _speed.Dispose();
    }
}
