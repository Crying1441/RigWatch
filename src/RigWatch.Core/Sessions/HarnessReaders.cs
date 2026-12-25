using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using RigWatch.Core.Platform;

namespace RigWatch.Core.Sessions;

/// <summary>What a reader needs to know about the app it reads.</summary>
/// <param name="ServerPids">Processes that may own the app's local server.</param>
/// <param name="ReadSpeed">The user allows reading reply speeds.</param>
internal sealed record HarnessPoll(IReadOnlyList<LlmProcess> Processes, IReadOnlySet<int> ServerPids, bool ReadSpeed, long NowMs);

/// <summary>Reads the loaded model and finished replies of one app. Polled from one background thread at a time.</summary>
internal interface IHarnessReader
{
    string Harness { get; }

    /// <summary>Models in memory at the last poll.</summary>
    IReadOnlyList<LoadedModel> Loaded { get; }

    void Poll(HarnessPoll poll, Action<GenerationStat> reply);

    /// <summary>The app is no longer running.</summary>
    void Reset();
}

internal static class LocalHttp
{
    private const int MaxBytes = 8 * 1024 * 1024;

    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(2),
        MaxResponseContentBufferSize = MaxBytes,
    };

    /// <summary>Body of a successful GET from this PC, or null.</summary>
    public static string? Get(int port, string path)
    {
        try
        {
            using var response = Http.GetAsync($"http://127.0.0.1:{port}{path}").GetAwaiter().GetResult();
            return response.IsSuccessStatusCode ? response.Content.ReadAsStringAsync().GetAwaiter().GetResult() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>
/// Strata and Basalt share a server design: /health names the engine and its model without a key, and /metrics lists
/// the last requests as numbers only. When the server is protected by a key (Strata's desktop app does this) RigWatch
/// doesn't look for the key; for Strata it reads the speeds from the app's own log instead.
/// </summary>
internal sealed partial class EngineServerReader : IHarnessReader
{
    private const int MaxSeen = 500;
    private const long FindEveryMs = 10_000;

    private readonly string _service;
    private readonly string? _logFolder;
    private readonly long _startedMs;
    private readonly HashSet<string> _seen = new();
    private readonly Queue<string> _seenOrder = new();
    private int? _port;
    private long _searchedMs = long.MinValue / 2;
    private LogTail? _log;
    private int? _logPrompt;

    /// <param name="logFolder">Where the desktop app keeps "*.server.log" files, if it does.</param>
    public EngineServerReader(string harness, string service, string? logFolder = null, long? startedMs = null)
    {
        Harness = harness;
        _service = service;
        _logFolder = logFolder;
        _startedMs = startedMs ?? Model.TimeUtil.NowMs();
    }

    public string Harness { get; }
    public IReadOnlyList<LoadedModel> Loaded { get; private set; } = Array.Empty<LoadedModel>();

    public void Reset()
    {
        _port = null;
        _log = null;
        _searchedMs = long.MinValue / 2;
        Loaded = Array.Empty<LoadedModel>();
    }

    public void Poll(HarnessPoll poll, Action<GenerationStat> reply)
    {
        var health = _port is { } known ? ReadHealth(known) : null;
        if (health == null && poll.NowMs - _searchedMs >= FindEveryMs)
        {
            _searchedMs = poll.NowMs;
            _port = null;
            foreach (var (port, _) in ProcessTable.ListeningPorts(poll.ServerPids))
            {
                if ((health = ReadHealth(port)) == null)
                    continue;
                _port = port;
                break;
            }
        }
        if (health is not { } h)
        {
            Loaded = Array.Empty<LoadedModel>();
            return;
        }

        Loaded = h.Loaded && h.Model != null ? new[] { Describe(Harness, h.Model, h.Context) } : Array.Empty<LoadedModel>();
        if (!poll.ReadSpeed)
            return;
        if (!h.NeedsKey)
        {
            if (LocalHttp.Get(_port!.Value, "/metrics") is { } json)
                foreach (var stat in NewReplies(json, h.Model))
                    reply(stat);
        }
        else if (_logFolder != null)
        {
            foreach (var stat in ReadLog(h.Model, poll.NowMs))
                reply(stat);
        }
    }

    private (string? Model, bool Loaded, long? Context, bool NeedsKey)? ReadHealth(int port) =>
        LocalHttp.Get(port, "/health") is { } json ? ParseHealth(json, _service) : null;

    internal static (string? Model, bool Loaded, long? Context, bool NeedsKey)? ParseHealth(string json, string service)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "service") != service)
                return null;
            return (Text(root, "model"), IsTrue(root, "loaded"), (long?)Number(root, "max_context"), IsTrue(root, "api_key"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static LoadedModel Describe(string harness, string model, long? context)
    {
        var (name, quant) = ModelNames.Split(model);
        return new LoadedModel(harness, model, model, name, quant, context is > 0 ? context : null, null, null);
    }

    /// <summary>Requests in a /metrics answer that finished since RigWatch started and weren't reported yet.</summary>
    internal List<GenerationStat> NewReplies(string json, string? healthModel)
    {
        var result = new List<GenerationStat>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("requests", out var rows) || rows.ValueKind != JsonValueKind.Array)
                return result;
            var model = (root.TryGetProperty("engine", out var engine) && engine.ValueKind == JsonValueKind.Object ? Text(engine, "model") : null)
                        ?? healthModel ?? "unknown";
            foreach (var row in rows.EnumerateArray().Reverse())
            {
                if (row.ValueKind != JsonValueKind.Object || Number(row, "time") is not { } start)
                    continue;
                var seconds = Number(row, "duration_s");
                var endMs = (long)((start + (seconds ?? 0)) * 1000);
                // Request ids restart with the server, so the start time is part of the identity.
                if (!Remember($"{model}|{Text(row, "id")}|{start.ToString("R", CultureInfo.InvariantCulture)}") || endMs < _startedMs)
                    continue;
                if (Number(row, "decode_tok_s") is not > 0 || Number(row, "output_tokens") is not > 0)
                    continue;
                var (prompt, output) = ((int?)Number(row, "prompt_tokens"), (int)Number(row, "output_tokens")!.Value);
                result.Add(new GenerationStat(endMs, Harness, model, prompt ?? 0, output,
                    Number(row, "decode_tok_s")!.Value, Number(row, "ttft_s") ?? Number(row, "first_engine_token_s"), seconds, prompt + output));
            }
        }
        catch (JsonException)
        {
            // Half an answer; the next poll gets a whole one.
        }
        return result;
    }

    private bool Remember(string id)
    {
        if (!_seen.Add(id))
            return false;
        _seenOrder.Enqueue(id);
        if (_seenOrder.Count > MaxSeen)
            _seen.Remove(_seenOrder.Dequeue());
        return true;
    }

    private IEnumerable<GenerationStat> ReadLog(string? model, long nowMs)
    {
        var newest = HarnessLogs.Newest(_logFolder!, "*.server.log");
        if (newest == null)
            return Array.Empty<GenerationStat>();
        if (_log?.Path != newest)
        {
            _log = new LogTail(newest, fromStart: HarnessLogs.CreatedAfter(newest, _startedMs));
            _logPrompt = null;
        }
        return _log.ReadNew().Select(l => ReadLogLine(l, model ?? "unknown", nowMs)).OfType<GenerationStat>().ToList();
    }

    /// <summary>
    /// The size of the prompt is on a line of its own before the reply, and is left out when the prompt was read in no
    /// time: "[strata] reading the prompt: 12,148 of 12,161 tokens, 8 s so far".
    /// </summary>
    internal GenerationStat? ReadLogLine(string line, string model, long nowMs)
    {
        if (PromptLine().Match(line) is { Success: true } prompt)
        {
            _logPrompt = int.Parse((prompt.Groups[1].Success ? prompt.Groups[1] : prompt.Groups[2]).Value.Replace(",", ""), CultureInfo.InvariantCulture);
            return null;
        }
        if (!line.StartsWith("[strata] done:", StringComparison.Ordinal))
            return null;
        var known = _logPrompt;
        _logPrompt = null;
        return ParseLogLine(line, Harness, model, nowMs) is not { } stat ? null
            : known is { } tokens ? stat with { PromptTokens = tokens, ContextTokens = tokens + stat.OutputTokens } : stat;
    }

    [GeneratedRegex(@"^\[strata\] (?:reading the prompt: [\d,]{1,12} of ([\d,]{1,12}) tokens, \d+ s so far|max_tokens \d+ shortened to \d+: the prompt \((\d{1,9}) tokens\))")]
    private static partial Regex PromptLine();

    /// <summary>For example "[strata] done: 1424 tokens in 45 s (34.2 tok/s) (stop, cancel=False)".</summary>
    internal static GenerationStat? ParseLogLine(string line, string harness, string model, long nowMs)
    {
        var m = DoneLine().Match(line);
        if (!m.Success)
            return null;
        var speed = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        var tokens = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return speed > 0 && tokens > 0
            ? new GenerationStat(nowMs, harness, model, 0, tokens, speed, null, double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))
            : null;
    }

    [GeneratedRegex(@"^\[strata\] done: (\d{1,9}) tokens in (\d{1,9}) s \((\d{1,9}(?:\.\d+)?) tok/s\)")]
    private static partial Regex DoneLine();

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool IsTrue(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static double? Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}

internal static class HarnessLogs
{
    public static string? Newest(string folder, string pattern, Func<string, bool>? where = null)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles(pattern).Where(f => where?.Invoke(f.Name) != false).MaxBy(f => f.LastWriteTimeUtc)?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static bool CreatedAfter(string path, long ms)
    {
        try { return new DateTimeOffset(File.GetCreationTimeUtc(path)).ToUnixTimeMilliseconds() >= ms; }
        catch (IOException) { return false; }
    }
}

/// <summary>
/// Unsloth Studio runs its own llama-server behind a private key, but writes that server's log to its folder, one
/// file per model load with the port in the name. The log has the model, context and the timing of every reply.
/// </summary>
internal sealed class UnslothReader : IHarnessReader
{
    private readonly string _folder;
    private readonly long _startedMs;
    private readonly LlamaLogParser _parser = new(Sessions.Harness.Unsloth);
    private LogTail? _log;

    public UnslothReader(string? folder = null, long? startedMs = null)
    {
        _folder = folder ?? Path.Combine(Root(), "logs", "llama-server");
        _startedMs = startedMs ?? Model.TimeUtil.NowMs();
    }

    public string Harness => Sessions.Harness.Unsloth;
    public IReadOnlyList<LoadedModel> Loaded { get; private set; } = Array.Empty<LoadedModel>();

    private static string Root() => Environment.GetEnvironmentVariable("UNSLOTH_STUDIO_HOME") is { Length: > 0 } home
        ? home
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".unsloth", "studio");

    public void Reset()
    {
        _log = null;
        Loaded = Array.Empty<LoadedModel>();
    }

    public void Poll(HarnessPoll poll, Action<GenerationStat> reply)
    {
        var servers = poll.Processes.Where(p => !Sessions.Harness.IsPython(p.Name) && Sessions.Harness.IsShared(p.Name)).Select(p => p.Pid).ToHashSet();
        if (servers.Count == 0)
        {
            Reset();
            return;
        }
        var ports = ProcessTable.ListeningPorts(servers).Select(p => p.Port).ToHashSet();
        PollLog(ports, poll, reply);
    }

    internal void PollLog(IReadOnlySet<int> ports, HarnessPoll poll, Action<GenerationStat> reply)
    {
        // Speech-to-text runs in a second llama-server with its own "dictation" log.
        var file = HarnessLogs.Newest(_folder, "llama-*.log",
            name => !name.Contains("dictation", StringComparison.OrdinalIgnoreCase) && ports.Any(p => name.Contains($"-port-{p}-", StringComparison.Ordinal)));
        if (file == null)
        {
            Reset();
            return;
        }
        if (_log?.Path != file)
        {
            // The model is described at the top of the log, so always read it all; replies from before RigWatch
            // started are skipped.
            var report = HarnessLogs.CreatedAfter(file, _startedMs);
            _parser.Clear();
            _log = new LogTail(file, fromStart: true);
            foreach (var stat in _log.ReadNew().Select(l => _parser.Read(l, poll.NowMs)).OfType<GenerationStat>())
                if (report && poll.ReadSpeed)
                    reply(stat);
            if (!report)
                _parser.ForgetUnfinished();
        }
        else
        {
            var late = _parser.TakeUnfinished();
            foreach (var stat in _log.ReadNew().Select(l => _parser.Read(l, poll.NowMs)).OfType<GenerationStat>().Concat(_parser.StillUnfinished(late)))
                if (poll.ReadSpeed)
                    reply(stat);
        }
        Loaded = _parser.Model is { } m ? new[] { m } : Array.Empty<LoadedModel>();
    }
}

/// <summary>Picks the model description and reply timings out of a llama-server log. Everything else is ignored.</summary>
internal sealed partial class LlamaLogParser
{
    private readonly string _harness;
    private readonly Dictionary<string, (double Ms, int Tokens)> _prompts = new();
    private readonly Dictionary<string, GenerationStat> _unfinished = new();
    private string? _file;
    private double? _sizeGb;
    private long? _context;

    public LlamaLogParser(string harness) => _harness = harness;

    public LoadedModel? Model
    {
        get
        {
            // Without a context the server hasn't finished loading.
            if (_file == null || _context == null)
                return null;
            var (name, quant) = ModelNames.Split(_file);
            return new LoadedModel(_harness, Id, Id, name, quant, _context, _sizeGb, null);
        }
    }

    private string Id => _file is { } f ? f[(f.LastIndexOfAny(new[] { '/', '\\' }) + 1)..] : "unknown";

    public void Clear()
    {
        _prompts.Clear();
        _unfinished.Clear();
        _file = null;
        _sizeGb = null;
        _context = null;
    }

    public GenerationStat? Read(string line, long nowMs)
    {
        if (line.Contains("print_timing", StringComparison.Ordinal))
        {
            ReadTiming(line, nowMs);
            return null;
        }
        if (Released().Match(line) is { Success: true } end)
            return _unfinished.Remove(end.Groups[1].Value, out var stat)
                ? stat with { ContextTokens = int.Parse(end.Groups[2].Value, CultureInfo.InvariantCulture) } : null;
        if (_file == null && ModelFile().Match(line) is { Success: true } file)
            _file = file.Groups[1].Value;
        else if (_sizeGb == null && FileSize().Match(line) is { Success: true } size)
            _sizeGb = double.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture) / (size.Groups[2].Value == "MiB" ? 1024 : 1);
        else if (_context == null && SlotContext().Match(line) is { Success: true } context)
            _context = long.Parse(context.Groups[1].Value, CultureInfo.InvariantCulture);
        return null;
    }

    /// <summary>Replies whose closing line, which has the size of the conversation, hasn't been seen.</summary>
    public IReadOnlyList<string> TakeUnfinished() => _unfinished.Keys.ToList();

    public void ForgetUnfinished() => _unfinished.Clear();

    /// <summary>Those of <paramref name="tasks"/> that still wait after another read, so a changed log format only costs the size.</summary>
    public IEnumerable<GenerationStat> StillUnfinished(IReadOnlyList<string> tasks)
    {
        foreach (var task in tasks)
            if (_unfinished.Remove(task, out var stat))
                yield return stat;
    }

    private void ReadTiming(string line, long nowMs)
    {
        var m = Timing().Match(line);
        if (!m.Success)
            return;
        var task = m.Groups[1].Value;
        var ms = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        var tokens = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
        if (m.Groups[2].Success)
        {
            _prompts[task] = (ms, tokens);
            return;
        }
        var hadPrompt = _prompts.Remove(task, out var prompt);
        if (ms <= 0 || tokens < 2)
            return;
        _unfinished[task] = new GenerationStat(nowMs, _harness, Id, prompt.Tokens, tokens, tokens / (ms / 1000),
            hadPrompt ? prompt.Ms / 1000 : null, (prompt.Ms + ms) / 1000);
    }

    [GeneratedRegex(@"load_model: loading model '([^']+)'")]
    private static partial Regex ModelFile();

    [GeneratedRegex(@"print_info: file size\s*= (\d{1,6}(?:\.\d+)?) (GiB|MiB)")]
    private static partial Regex FileSize();

    // "initializing, n_slots = 2, n_ctx_slot = 65536", printed once the weights are in memory.
    [GeneratedRegex(@"(?:n_ctx_slot|new slot, n_ctx) = (\d{1,9})")]
    private static partial Regex SlotContext();

    // "slot release: id 0 | task 7 | stop processing: n_tokens = 216, truncated = 0"
    [GeneratedRegex(@"\| task (-?\d{1,9}) \| stop processing: n_tokens = (\d{1,9})")]
    private static partial Regex Released();

    // "slot print_timing: id 0 | task 7 | prompt eval time = 1222.43 ms / 168 tokens (...", then the same with "eval time".
    [GeneratedRegex(@"\| task (-?\d{1,9}) \|\s+(prompt )?eval time =\s*(\d{1,12}(?:\.\d+)?) ms /\s*(\d{1,9}) tokens")]
    private static partial Regex Timing();
}

/// <summary>
/// A llama-server the user started themselves. The model name is public; speeds need the server to be started with
/// --metrics and without an API key.
/// </summary>
internal sealed partial class LlamaServerReader : IHarnessReader
{
    private const long FindEveryMs = 10_000;
    private int? _port;
    private long _searchedMs = long.MinValue / 2;
    private Counters? _last;

    internal readonly record struct Counters(double OutputTokens, double OutputSeconds, double PromptTokens, double PromptSeconds);

    public string Harness => Sessions.Harness.LlamaCpp;
    public IReadOnlyList<LoadedModel> Loaded { get; private set; } = Array.Empty<LoadedModel>();

    public void Reset()
    {
        _port = null;
        _last = null;
        _searchedMs = long.MinValue / 2;
        Loaded = Array.Empty<LoadedModel>();
    }

    public void Poll(HarnessPoll poll, Action<GenerationStat> reply)
    {
        var model = _port is { } known ? ReadModel(known) : null;
        if (model == null && poll.NowMs - _searchedMs >= FindEveryMs)
        {
            _searchedMs = poll.NowMs;
            _port = null;
            _last = null;
            foreach (var (port, _) in ProcessTable.ListeningPorts(poll.Processes.Select(p => p.Pid).ToHashSet()))
            {
                if ((model = ReadModel(port)) == null)
                    continue;
                _port = port;
                break;
            }
        }
        Loaded = model != null ? new[] { model } : Array.Empty<LoadedModel>();
        if (model == null || !poll.ReadSpeed || LocalHttp.Get(_port!.Value, "/metrics") is not { } text || ParseCounters(text) is not { } now)
            return;
        if (Difference(_last, now, model.Id, poll.NowMs) is { } stat)
            reply(stat);
        _last = now;
    }

    private static LoadedModel? ReadModel(int port) => LocalHttp.Get(port, "/v1/models") is { } json ? ParseModel(json) : null;

    internal static LoadedModel? ParseModel(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0
                || !data[0].TryGetProperty("id", out var idValue) || idValue.GetString() is not { } id)
                return null;
            var (name, quant) = ModelNames.Split(id);
            double? size = null;
            long? context = null;
            if (data[0].TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
            {
                if (meta.TryGetProperty("size", out var s) && s.TryGetDouble(out var bytes) && bytes > 0)
                    size = bytes / (1024.0 * 1024 * 1024);
                if (meta.TryGetProperty("n_ctx", out var c) && c.TryGetInt64(out var tokens) && tokens > 0)
                    context = tokens;
            }
            return new LoadedModel(Sessions.Harness.LlamaCpp, id, id, name, quant, context, size, null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static Counters? ParseCounters(string text)
    {
        var values = new Dictionary<string, double>();
        foreach (Match m in Metric().Matches(text))
            if (double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                values[m.Groups[1].Value] = v;
        return values.TryGetValue("tokens_predicted_total", out var output) && values.TryGetValue("tokens_predicted_seconds_total", out var seconds)
            ? new Counters(output, seconds, values.GetValueOrDefault("prompt_tokens_total"), values.GetValueOrDefault("prompt_seconds_total"))
            : null;
    }

    /// <summary>The counters only move when a reply finishes, so a step between two polls is one reply (or a few quick ones).</summary>
    internal static GenerationStat? Difference(Counters? before, Counters now, string model, long nowMs)
    {
        if (before is not { } b || now.OutputTokens <= b.OutputTokens || now.OutputSeconds <= b.OutputSeconds)
            return null;
        var tokens = now.OutputTokens - b.OutputTokens;
        var seconds = now.OutputSeconds - b.OutputSeconds;
        // The prompt may have been counted by the previous poll already; then its time isn't known any more.
        double? prompt = now.PromptSeconds > b.PromptSeconds ? now.PromptSeconds - b.PromptSeconds : null;
        return new GenerationStat(nowMs, Sessions.Harness.LlamaCpp, model, (int)Math.Max(0, now.PromptTokens - b.PromptTokens), (int)tokens,
            tokens / seconds, prompt, (prompt ?? 0) + seconds);
    }

    [GeneratedRegex(@"^llamacpp:(\w+)(?:\{[^}]*\})?\s+([0-9.eE+-]+)", RegexOptions.Multiline)]
    private static partial Regex Metric();
}
