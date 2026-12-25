using System.Diagnostics;

namespace RigWatch.Core.Sessions;

/// <summary>Detects running LLM runtimes by process name. Enumeration is cached to keep per-sample cost low.</summary>
public sealed class LlmProcessWatcher
{
    public static readonly string[] DefaultNames =
    {
        "ollama", "ollama_llama_server", "llama-server", "LM Studio", "koboldcpp", "text-generation-webui",
    };

    private readonly TimeSpan _refresh;
    private readonly Func<IEnumerable<string>> _enumerate;
    private HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<string> _running = Array.Empty<string>();
    private long? _lastCheck;

    public LlmProcessWatcher(IEnumerable<string> names, TimeSpan? refresh = null, Func<IEnumerable<string>>? enumerate = null)
    {
        _refresh = refresh ?? TimeSpan.FromSeconds(5);
        _enumerate = enumerate ?? EnumerateProcessNames;
        SetNames(names);
    }

    public void SetNames(IEnumerable<string> names)
    {
        _names = new HashSet<string>(names.Select(Normalize).Where(n => n.Length > 0), StringComparer.OrdinalIgnoreCase);
        _lastCheck = null;
    }

    /// <summary>Whether a process name is one of the configured runtimes. Safe to call from any thread.</summary>
    public bool IsLlm(string processName) => _names.Contains(processName);

    /// <summary>The first running runtime, or null.</summary>
    public string? Current() => Running().FirstOrDefault();

    /// <summary>Every configured runtime that is running, without duplicates.</summary>
    public IReadOnlyList<string> Running()
    {
        var now = Environment.TickCount64;
        if (_lastCheck is { } last && now - last < _refresh.TotalMilliseconds)
            return _running;
        _lastCheck = now;
        var names = _names;
        return _running = _enumerate().Where(names.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string Normalize(string name)
    {
        name = name.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    private static IEnumerable<string> EnumerateProcessNames()
    {
        var processes = Process.GetProcesses();
        try
        {
            return processes.Select(p => p.ProcessName).ToList();
        }
        finally
        {
            foreach (var p in processes)
                p.Dispose();
        }
    }
}
