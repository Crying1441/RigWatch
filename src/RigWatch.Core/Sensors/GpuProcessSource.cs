using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using RigWatch.Core.Model;

namespace RigWatch.Core.Sensors;

/// <summary>One program's use of the GPU.</summary>
/// <param name="DedicatedGb">VRAM on the card.</param>
/// <param name="SharedGb">System RAM the program uses through the GPU driver.</param>
/// <param name="LoadPct">GPU load, or null when the driver can't attribute it.</param>
/// <param name="Harness">The LLM app the program belongs to, or null.</param>
public sealed record GpuProcess(int Pid, string Name, double DedicatedGb, double SharedGb, double? LoadPct, string? Harness)
{
    public bool IsLlm => Harness != null;
}

/// <summary>
/// Splits GPU memory by program using the same Windows counters as Task Manager (NVML can't on Windows), and
/// derives how much belongs to LLM runtimes. On AMD and Intel GPUs the counters also supply load by program and any
/// totals the driver didn't. Must run after the sources that read the card itself.
/// </summary>
public sealed partial class GpuProcessSource : ISensorSource
{
    /// <summary>A runtime process below this is only drawing its own window, not hosting a model.</summary>
    public const double EngineMinGb = 0.5;

    /// <summary>
    /// Engines always keep some pinned system RAM for transfers, so shared memory only means overflow once the
    /// card itself is nearly full.
    /// </summary>
    public const double SpillVramPct = 90;

    /// <summary>What is worth recording by name: enough memory to matter, and never more than a handful at once.</summary>
    internal const double RecordMinGb = 0.1;
    internal const int RecordMax = 10;

    private const double Gb = 1024.0 * 1024 * 1024;

    // The desktop compositor is charged for every window's surfaces, which their own programs already report.
    private static readonly HashSet<string> DoubleCounted = new(StringComparer.OrdinalIgnoreCase) { "dwm" };

    private readonly Func<IReadOnlyDictionary<int, double>?>? _driverLoad;
    private readonly Func<int, string?> _harnessOf;
    private readonly GpuAdapter? _adapter;
    private readonly bool _unified;
    private readonly Dictionary<int, string> _names = new();
    private readonly List<SensorInfo> _sensors = new();
    private readonly HashSet<string> _recorded = new();
    private readonly string _hardware;
    private IntPtr _query, _dedicated, _shared, _adapterDedicated, _adapterShared, _engines;

    /// <param name="hardware">Name of the main GPU, or null when there is none.</param>
    /// <param name="adapter">Its Windows adapter, when known.</param>
    /// <param name="driverLoad">Load by process id from the driver. Null means Windows' engine counters are used.</param>
    /// <param name="harnessOf">The LLM app a process id belongs to, or null.</param>
    public GpuProcessSource(string? hardware, GpuAdapter? adapter, Func<IReadOnlyDictionary<int, double>?>? driverLoad, Func<int, string?> harnessOf)
    {
        _driverLoad = driverLoad;
        _harnessOf = harnessOf;
        _adapter = adapter;
        _unified = adapter?.IsIntegrated == true;
        _hardware = hardware ?? "";
        if (hardware == null)
            return;

        if (Pdh.PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0)
        {
            _query = IntPtr.Zero;
            return;
        }
        if (Pdh.PdhAddEnglishCounterW(_query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out _dedicated) != 0
            || Pdh.PdhAddEnglishCounterW(_query, @"\GPU Process Memory(*)\Shared Usage", IntPtr.Zero, out _shared) != 0
            || Pdh.PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out _adapterShared) != 0)
        {
            Close();
            return;
        }
        // There are hundreds of engine counters, so they are only read when the driver has nothing better.
        if (driverLoad == null)
        {
            if (Pdh.PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _engines) != 0)
                _engines = IntPtr.Zero;
            if (Pdh.PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _adapterDedicated) != 0)
                _adapterDedicated = IntPtr.Zero;
            var memory = _unified ? "GPU memory" : "VRAM";
            _sensors.Add(new SensorInfo(SensorKeys.GpuLoadCore, "GPU utilization", "%", hardware, SensorCategory.Load));
            _sensors.Add(new SensorInfo(SensorKeys.GpuVramUsed, $"{memory} used", "GB", hardware, SensorCategory.Memory));
            _sensors.Add(new SensorInfo(SensorKeys.GpuVramFree, $"{memory} free", "GB", hardware, SensorCategory.Memory));
            _sensors.Add(new SensorInfo(SensorKeys.GpuVramTotal, $"{memory} total", "GB", hardware, SensorCategory.Info));
            _sensors.Add(new SensorInfo(SensorKeys.GpuVramPct, $"{memory} used", "%", hardware, SensorCategory.Memory));
        }

        _sensors.Add(new SensorInfo(SensorKeys.GpuVramLlm, "VRAM held by LLMs", "GB", hardware, SensorCategory.Memory));
        _sensors.Add(new SensorInfo(SensorKeys.GpuVramShared, "Shared GPU memory", "GB", hardware, SensorCategory.Memory));
        _sensors.Add(new SensorInfo(SensorKeys.GpuVramSpill, "Model overflow to RAM", "GB", hardware, SensorCategory.Memory));
        _sensors.Add(new SensorInfo(SensorKeys.GpuLoadLlm, "GPU used by LLMs", "%", hardware, SensorCategory.Load));
    }

    public string Name => "GPU memory by program";
    public IReadOnlyList<SensorInfo> Sensors => _sensors;

    /// <summary>Programs using the GPU at the last read, largest VRAM first.</summary>
    public IReadOnlyList<GpuProcess> Processes { get; private set; } = Array.Empty<GpuProcess>();

    public void Read(IDictionary<string, double> values)
    {
        if (_query == IntPtr.Zero || Pdh.PdhCollectQueryData(_query) != 0)
            return;

        IReadOnlyDictionary<int, double>? loads;
        if (_driverLoad != null)
        {
            loads = _driverLoad();
        }
        else
        {
            var engines = _engines == IntPtr.Zero ? new() : Pdh.ReadArray(_engines).Where(v => OnThisGpu(v.Instance)).ToList();
            // The first read has nothing to compare with yet and comes back empty.
            loads = null;
            if (engines.Count > 0)
            {
                loads = LoadByProcess(engines, out var total);
                values.Put(SensorKeys.GpuLoadCore, total);
            }
        }

        var shared = Pdh.ReadArray(_shared).Where(v => OnThisGpu(v.Instance)).ToLookup(v => PidOf(v.Instance), v => v.Value);
        var list = new List<GpuProcess>();
        foreach (var group in Pdh.ReadArray(_dedicated).Where(v => OnThisGpu(v.Instance)).GroupBy(v => PidOf(v.Instance)))
        {
            if (group.Key is not { } pid)
                continue;
            var name = NameOf(pid);
            if (name == null || DoubleCounted.Contains(name))
                continue;
            var (own, borrowed) = (group.Sum(v => v.Value) / Gb, shared[pid].Sum() / Gb);
            // An integrated GPU keeps everything in RAM, so what it borrows is its normal memory.
            if (_unified)
                (own, borrowed) = (own + borrowed, 0);
            list.Add(new GpuProcess(pid, name, own, borrowed, loads?.GetValueOrDefault(pid), _harnessOf(pid)));
        }

        var alive = list.Select(p => p.Pid).ToHashSet();
        foreach (var gone in _names.Keys.Where(k => !alive.Contains(k)).ToList())
            _names.Remove(gone);

        Processes = list.OrderByDescending(p => p.DedicatedGb).ToList();
        var adapterShared = Pdh.ReadArray(_adapterShared).Where(v => OnThisGpu(v.Instance)).Sum(v => v.Value) / Gb;
        values.Put(SensorKeys.GpuVramShared, adapterShared);
        if (_driverLoad == null && _adapter is { } adapter && _adapterDedicated != IntPtr.Zero)
        {
            var dedicated = Pdh.ReadArray(_adapterDedicated).Where(v => OnThisGpu(v.Instance)).Sum(v => v.Value) / Gb;
            AddMemoryTotals(_unified ? dedicated + adapterShared : dedicated, adapter.UsableGb, values);
        }
        AddLlmReadings(Processes, values);
        foreach (var (key, name, gb) in ByProgram(Processes))
        {
            if (_recorded.Add(key))
                _sensors.Add(new SensorInfo(key, name, "GB", _hardware, SensorCategory.Memory));
            values.Put(key, gb);
        }
    }

    /// <summary>VRAM by name: an LLM app with its engine as one entry, and every window of another program as one.</summary>
    internal static IEnumerable<(string Key, string Name, double Gb)> ByProgram(IReadOnlyList<GpuProcess> processes) => processes
        .GroupBy(p => (p.IsLlm, Name: p.Harness ?? p.Name))
        .Select(g => (Key: (g.Key.IsLlm ? SensorKeys.GpuVramLlmApp : SensorKeys.GpuVramProgram) + g.Key.Name, g.Key.Name, Gb: g.Sum(p => p.DedicatedGb)))
        .Where(p => p.Gb >= RecordMinGb).OrderByDescending(p => p.Gb).Take(RecordMax);

    /// <summary>
    /// A GPU has separate engines (3D, compute, copy, video) that each reach 100%. Like Task Manager, a program's
    /// load is its busiest engine, and the GPU's load is its busiest engine across all programs.
    /// </summary>
    internal static Dictionary<int, double> LoadByProcess(IEnumerable<(string Instance, double Value)> engines, out double total)
    {
        var byProcess = new Dictionary<int, double>();
        var byEngine = new Dictionary<string, double>();
        foreach (var (instance, value) in engines)
        {
            if (PidOf(instance) is not { } pid)
                continue;
            byProcess[pid] = Math.Max(byProcess.GetValueOrDefault(pid), Math.Min(100, value));
            var engine = instance[(instance.IndexOf("_luid", StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? at : 0)..];
            byEngine[engine] = byEngine.GetValueOrDefault(engine) + value;
        }
        total = byEngine.Count == 0 ? 0 : Math.Min(100, byEngine.Values.Max());
        return byProcess;
    }

    /// <summary>Fills in the memory readings the card's own driver didn't give.</summary>
    internal static void AddMemoryTotals(double usedGb, double totalGb, IDictionary<string, double> values)
    {
        // Mixing one source's "used" with another's "total" could show more than 100%.
        if (totalGb <= 0 || values.ContainsKey(SensorKeys.GpuVramUsed))
            return;
        values.Put(SensorKeys.GpuVramUsed, usedGb);
        values.Put(SensorKeys.GpuVramTotal, totalGb);
        values.Put(SensorKeys.GpuVramFree, Math.Max(0, totalGb - usedGb));
        values.Put(SensorKeys.GpuVramPct, Math.Min(100, usedGb / totalGb * 100));
    }

    internal static void AddLlmReadings(IReadOnlyList<GpuProcess> processes, IDictionary<string, double> values)
    {
        var engines = Engines(processes).ToList();
        values.Put(SensorKeys.GpuVramLlm, engines.Sum(p => p.DedicatedGb));

        var full = values.TryGetValue(SensorKeys.GpuVramPct, out var pct) && pct >= SpillVramPct;
        values.Put(SensorKeys.GpuVramSpill, full ? engines.Where(p => !Sessions.Harness.KeepsModelInRam(p.Harness)).Sum(p => p.SharedGb) : 0);

        if (processes.All(p => p.LoadPct != null))
            values.Put(SensorKeys.GpuLoadLlm, Math.Min(100, engines.Sum(p => p.LoadPct ?? 0)));
    }

    private static IEnumerable<GpuProcess> Engines(IEnumerable<GpuProcess> processes) =>
        processes.Where(p => p.IsLlm && p.DedicatedGb >= EngineMinGb);

    /// <summary>The LLM app doing the most work on the GPU, or holding the most memory when none is working.</summary>
    internal static string? ActiveHarness(IReadOnlyList<GpuProcess> processes) =>
        Engines(processes).GroupBy(p => p.Harness)
            .OrderByDescending(g => Math.Round(g.Sum(p => p.LoadPct ?? 0))).ThenByDescending(g => g.Sum(p => p.DedicatedGb))
            .FirstOrDefault()?.Key;

    private bool OnThisGpu(string instance) => _adapter == null || instance.Contains(_adapter.Luid, StringComparison.OrdinalIgnoreCase);

    internal static int? PidOf(string instance) =>
        PidPattern().Match(instance) is { Success: true } m && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
            ? pid : null;

    private string? NameOf(int pid)
    {
        if (_names.TryGetValue(pid, out var name))
            return name;
        try
        {
            using var p = Process.GetProcessById(pid);
            return _names[pid] = p.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null; // Exited between the two reads.
        }
    }

    private void Close()
    {
        if (_query != IntPtr.Zero)
            Pdh.PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }

    public void Dispose() => Close();

    [GeneratedRegex(@"pid_(\d+)_", RegexOptions.IgnoreCase)]
    private static partial Regex PidPattern();

    private static class Pdh
    {
        private const string Dll = "pdh.dll";
        private const uint FormatDouble = 0x200;
        private const uint MoreData = 0x800007D2;

        [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
        [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport(Dll)] public static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport(Dll)] public static extern uint PdhCloseQuery(IntPtr query);
        [DllImport(Dll, CharSet = CharSet.Unicode)]
        private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

        [StructLayout(LayoutKind.Sequential)]
        private struct Item
        {
            public IntPtr Name;
            public uint Status;
            public double Value;
        }

        public static List<(string Instance, double Value)> ReadArray(IntPtr counter)
        {
            var result = new List<(string, double)>();
            uint size = 0;
            if (PdhGetFormattedCounterArrayW(counter, FormatDouble, ref size, out _, IntPtr.Zero) != MoreData || size == 0)
                return result;
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, FormatDouble, ref size, out var count, buffer) != 0)
                    return result;
                var stride = Marshal.SizeOf<Item>();
                for (var i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<Item>(buffer + i * stride);
                    if (item.Status <= 1 && Marshal.PtrToStringUni(item.Name) is { } name)
                        result.Add((name, item.Value));
                }
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }
}
