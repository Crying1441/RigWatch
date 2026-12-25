using System.Text.RegularExpressions;

namespace RigWatch.Core.Sessions;

public sealed record LlmRuntimeState(IReadOnlyList<LoadedModel> Loaded, IReadOnlyList<LibraryModel> Library)
{
    public static readonly LlmRuntimeState Empty = new(Array.Empty<LoadedModel>(), Array.Empty<LibraryModel>());
}

/// <summary>
/// Keeps track of which models are loaded and how fast they reply. Runtimes are asked in the background, only
/// while they are running, and only when their VRAM use changes or once a minute, to stay out of their way.
/// </summary>
public sealed partial class LlmRuntimeMonitor : IDisposable
{
    private const long ProbeEveryMs = 60_000;
    private const long LibraryEveryMs = 10 * 60_000;
    private const double VramStepGb = 0.25;

    private readonly LmStudioSpeedReader _speed = new();
    private IReadOnlyList<string> _running = Array.Empty<string>();
    private string _lmStudioUrl = LlmModelProbe.DefaultLmStudioUrl;
    private string _ollamaUrl = LlmModelProbe.DefaultOllamaUrl;
    private double _vramSeen;
    private long _vramChangedMs, _probedMs = long.MinValue / 2, _libraryMs = long.MinValue / 2;
    private int _probing;
    private volatile bool _disposed;
    private volatile LlmRuntimeState _state = LlmRuntimeState.Empty;

    public LlmRuntimeMonitor() => _speed.Received += OnSpeed;

    public LlmRuntimeState State => _state;

    /// <summary>Raised on a background thread when the loaded models or the library changed.</summary>
    public event Action? Changed;

    /// <summary>Raised on a background thread for each finished reply; the model id matches <see cref="LoadedModel.Id"/>.</summary>
    public event Action<GenerationStat>? ReplyFinished;

    /// <summary>True when the loaded list was read after VRAM last changed, so the two belong together.</summary>
    public bool IsSettled(long nowMs) => _probedMs > _vramChangedMs && nowMs - _vramChangedMs > 20_000;

    /// <summary>Call once per sample; returns immediately.</summary>
    public void Update(long nowMs, IReadOnlyList<string> running, double? llmVramGb, string lmStudioUrl, string ollamaUrl, bool readSpeed)
    {
        (_lmStudioUrl, _ollamaUrl) = (lmStudioUrl, ollamaUrl);
        var runtimesChanged = !running.SequenceEqual(_running);
        _running = running;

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
                var lmStudio = running.Any(LlmModelProbe.IsLmStudio);
                _speed.SetActive(lmStudio && readSpeed && !_disposed);
                var next = Read(running, lmStudio, wantLibrary);
                if (wantLibrary)
                    _libraryMs = nowMs;
                var changed = !next.Loaded.SequenceEqual(_state.Loaded) || !next.Library.SequenceEqual(_state.Library);
                _state = next;
                if (changed)
                    Changed?.Invoke();
            }
            finally
            {
                Interlocked.Exchange(ref _probing, 0);
            }
        });
    }

    private LlmRuntimeState Read(IReadOnlyList<string> running, bool lmStudio, bool wantLibrary)
    {
        var old = _state;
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
                library.AddRange(api.Library);
            }
            else
            {
                var fromCli = LlmModelProbe.LoadedFromLmsCli();
                if (fromCli != null)
                    loaded.AddRange(fromCli);
                if (wantLibrary && LlmModelProbe.LibraryFromLmsCli() is { } files)
                    library.AddRange(files);
                else
                    Keep(LlmModelProbe.LmStudio, loadedToo: false);
                if (fromCli == null)
                    loaded.AddRange(old.Loaded.Where(m => m.Runtime == LlmModelProbe.LmStudio));
            }
        }

        if (running.Any(LlmModelProbe.IsOllama))
        {
            if (LlmModelProbe.LoadedFromOllama(_ollamaUrl) is { } models)
            {
                loaded.AddRange(models);
                if (wantLibrary && LlmModelProbe.LibraryFromOllama(_ollamaUrl) is { } files)
                    library.AddRange(files);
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
