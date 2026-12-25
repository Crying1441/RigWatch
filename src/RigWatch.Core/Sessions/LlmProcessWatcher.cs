using RigWatch.Core.Platform;

namespace RigWatch.Core.Sessions;

/// <summary>A running program that belongs to a local LLM app.</summary>
public sealed record LlmProcess(int Pid, int ParentPid, string Name, string Harness);

/// <summary>
/// Detects running LLM runtimes by process name and works out which app each belongs to. Enumeration is cached to
/// keep per-sample cost low. Belongs to the sampler thread; only <see cref="SetNames"/> may be called from others.
/// </summary>
public sealed class LlmProcessWatcher
{
    public static readonly string[] DefaultNames =
    {
        "ollama", "ollama_llama_server", "llama-server", "LM Studio", "koboldcpp", "text-generation-webui",
        "unsloth*", "strata*", "basalt*", "Jan",
    };

    /// <summary>Names added since version 2.0, for settings files that were saved before.</summary>
    internal static readonly string[] AddedIn21 = { "unsloth*", "strata*", "basalt*", "Jan" };

    private const int MaxAncestors = 4;

    private readonly TimeSpan _refresh;
    private readonly Func<IReadOnlyList<ProcessEntry>> _enumerate;
    private readonly Func<int, string?> _pathOf;
    private readonly Dictionary<(int, string), string?> _paths = new();
    private HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private string[] _prefixes = Array.Empty<string>();
    private IReadOnlyList<LlmProcess> _running = Array.Empty<LlmProcess>();
    private Dictionary<int, LlmProcess> _byPid = new();
    private IReadOnlyList<ProcessEntry> _all = Array.Empty<ProcessEntry>();
    private long _lastCheck;
    private volatile bool _stale = true;

    public LlmProcessWatcher(IEnumerable<string> names, TimeSpan? refresh = null) : this(names, refresh, null, null)
    {
    }

    internal LlmProcessWatcher(IEnumerable<string> names, TimeSpan? refresh, Func<IReadOnlyList<ProcessEntry>>? enumerate, Func<int, string?>? pathOf)
    {
        _refresh = refresh ?? TimeSpan.FromSeconds(5);
        _enumerate = enumerate ?? ProcessTable.Snapshot;
        _pathOf = pathOf ?? ProcessTable.PathOf;
        SetNames(names);
    }

    /// <summary>A name ending in * matches every program that starts with it.</summary>
    public void SetNames(IEnumerable<string> names)
    {
        var all = names.Select(Normalize).Where(n => n.Length > 0).ToList();
        _prefixes = all.Where(n => n.EndsWith('*')).Select(n => n[..^1]).Where(n => n.Length > 0).ToArray();
        _names = new HashSet<string>(all.Where(n => !n.EndsWith('*')), StringComparer.OrdinalIgnoreCase);
        _stale = true;
    }

    private bool IsListed(string name) =>
        _names.Contains(name) || _prefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>The LLM app a process belongs to, or null if it isn't one.</summary>
    public string? HarnessOf(int pid)
    {
        Refresh();
        return _byPid.GetValueOrDefault(pid)?.Harness;
    }

    /// <summary>Every running program of a configured runtime.</summary>
    public IReadOnlyList<LlmProcess> Running()
    {
        Refresh();
        return _running;
    }

    /// <summary>
    /// The runtime programs plus the Python processes around them. Strata and Basalt serve from a Python process that
    /// starts the engine, so the server's port belongs to a relative of the engine.
    /// </summary>
    public IReadOnlySet<int> ServerPids(string harness)
    {
        Refresh();
        var pids = _running.Where(p => p.Harness == harness).Select(p => p.Pid).ToHashSet();
        var byPid = ByPid(_all);
        foreach (var p in _running.Where(p => p.Harness == harness))
        {
            // A virtual environment's python.exe is only a launcher for the real one, so there can be two in a row.
            var current = p.ParentPid;
            for (var i = 0; i < MaxAncestors && byPid.TryGetValue(current, out var parent) && Harness.IsPython(parent.Name); i++)
            {
                pids.Add(parent.Pid);
                current = parent.ParentPid;
            }
        }
        return pids;
    }

    private void Refresh()
    {
        var now = Environment.TickCount64;
        if (!_stale && now - _lastCheck < _refresh.TotalMilliseconds)
            return;
        _stale = false;
        _lastCheck = now;

        _all = _enumerate();
        var byPid = ByPid(_all);
        var found = new List<LlmProcess>();
        foreach (var p in _all)
        {
            var listed = IsListed(p.Name);
            if (!listed && !Harness.IsPython(p.Name))
                continue;
            var harness = Identify(p, byPid);
            // Python only counts when it clearly belongs to an LLM app, unless the user listed it.
            if (!listed && (harness == null || !IsAppListed(harness)))
                continue;
            found.Add(new LlmProcess(p.Pid, p.ParentPid, p.Name, harness ?? Harness.Display(p.Name)));
        }
        _running = found;
        _byPid = found.ToDictionary(p => p.Pid);

        var alive = _all.Select(p => (p.Pid, p.Name)).ToHashSet();
        foreach (var gone in _paths.Keys.Where(k => !alive.Contains(k)).ToList())
            _paths.Remove(gone);
    }

    /// <summary>Whether any configured name belongs to this app, so removing an app from Settings really turns it off.</summary>
    private bool IsAppListed(string harness) =>
        _names.Concat(_prefixes).Any(n => Harness.Identify(n, null) == harness);

    private string? Identify(ProcessEntry process, Dictionary<int, ProcessEntry> byPid)
    {
        var current = process;
        for (var i = 0; i <= MaxAncestors; i++)
        {
            if (Harness.Identify(current.Name, Harness.IsShared(current.Name) ? PathOf(current) : null) is { } harness)
                return harness;
            // Only engines with a shared name need their parents checked; "ollama" already says it all.
            if (!Harness.IsShared(process.Name) || !byPid.TryGetValue(current.ParentPid, out var parent) || parent.Pid == current.Pid)
                return null;
            current = parent;
        }
        return null;
    }

    private string? PathOf(ProcessEntry p)
    {
        if (!_paths.TryGetValue((p.Pid, p.Name), out var path))
            _paths[(p.Pid, p.Name)] = path = _pathOf(p.Pid);
        return path;
    }

    private static Dictionary<int, ProcessEntry> ByPid(IEnumerable<ProcessEntry> all)
    {
        var map = new Dictionary<int, ProcessEntry>();
        foreach (var p in all)
            map[p.Pid] = p;
        return map;
    }

    private static string Normalize(string name)
    {
        name = name.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}
