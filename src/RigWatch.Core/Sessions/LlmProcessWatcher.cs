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
    private string? _cached;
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

    public string? Current()
    {
        var now = Environment.TickCount64;
        if (_lastCheck is { } last && now - last < _refresh.TotalMilliseconds)
            return _cached;
        _lastCheck = now;
        _cached = _enumerate().FirstOrDefault(n => _names.Contains(n));
        return _cached;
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
