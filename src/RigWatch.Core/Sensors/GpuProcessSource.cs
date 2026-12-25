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
/// <param name="IsLlm">The program is one of the LLM runtimes from Settings.</param>
public sealed record GpuProcess(int Pid, string Name, double DedicatedGb, double SharedGb, double? LoadPct, bool IsLlm);

/// <summary>
/// Splits GPU memory by program using the same Windows counters as Task Manager (NVML can't on Windows), and
/// derives how much belongs to LLM runtimes. Must run after <see cref="NvmlSource"/>, whose totals it uses.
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

    private const double Gb = 1024.0 * 1024 * 1024;

    // The desktop compositor is charged for every window's surfaces, which their own programs already report.
    private static readonly HashSet<string> DoubleCounted = new(StringComparer.OrdinalIgnoreCase) { "dwm" };

    private readonly NvmlSource _nvml;
    private readonly Func<string, bool> _isLlm;
    private readonly Dictionary<int, string> _names = new();
    private readonly List<SensorInfo> _sensors = new();
    private readonly string? _luid;
    private IntPtr _query, _dedicated, _shared, _adapterShared;

    public GpuProcessSource(NvmlSource nvml, Func<string, bool> isLlm)
    {
        _nvml = nvml;
        _isLlm = isLlm;
        if (!nvml.IsAvailable)
            return;

        var hw = nvml.DeviceNames[0];
        _luid = DxgiAdapters.FindLuid(hw);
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

        _sensors.Add(new SensorInfo(SensorKeys.GpuVramLlm, "VRAM held by LLMs", "GB", hw, SensorCategory.Memory));
        _sensors.Add(new SensorInfo(SensorKeys.GpuVramShared, "Shared GPU memory (system RAM)", "GB", hw, SensorCategory.Memory));
        _sensors.Add(new SensorInfo(SensorKeys.GpuVramSpill, "Model overflow into system RAM", "GB", hw, SensorCategory.Memory));
        _sensors.Add(new SensorInfo(SensorKeys.GpuLoadLlm, "GPU used by LLMs", "%", hw, SensorCategory.Load));
    }

    public string Name => "GPU memory by program";
    public IReadOnlyList<SensorInfo> Sensors => _sensors;

    /// <summary>Programs using the GPU at the last read, largest VRAM first.</summary>
    public IReadOnlyList<GpuProcess> Processes { get; private set; } = Array.Empty<GpuProcess>();

    public void Read(IDictionary<string, double> values)
    {
        if (_query == IntPtr.Zero || Pdh.PdhCollectQueryData(_query) != 0)
            return;

        var shared = Pdh.ReadArray(_shared).Where(v => OnThisGpu(v.Instance)).ToLookup(v => PidOf(v.Instance), v => v.Value);
        var list = new List<GpuProcess>();
        foreach (var group in Pdh.ReadArray(_dedicated).Where(v => OnThisGpu(v.Instance)).GroupBy(v => PidOf(v.Instance)))
        {
            if (group.Key is not { } pid)
                continue;
            var name = NameOf(pid);
            if (name == null || DoubleCounted.Contains(name))
                continue;
            double? load = _nvml.ProcessLoad is { } loads ? loads.GetValueOrDefault(pid) : null;
            list.Add(new GpuProcess(pid, name, group.Sum(v => v.Value) / Gb, shared[pid].Sum() / Gb, load, _isLlm(name)));
        }

        var alive = list.Select(p => p.Pid).ToHashSet();
        foreach (var gone in _names.Keys.Where(k => !alive.Contains(k)).ToList())
            _names.Remove(gone);

        Processes = list.OrderByDescending(p => p.DedicatedGb).ToList();
        values.Put(SensorKeys.GpuVramShared, Pdh.ReadArray(_adapterShared).Where(v => OnThisGpu(v.Instance)).Sum(v => v.Value) / Gb);
        AddLlmReadings(Processes, values);
    }

    internal static void AddLlmReadings(IReadOnlyList<GpuProcess> processes, IDictionary<string, double> values)
    {
        var engines = processes.Where(p => p.IsLlm && p.DedicatedGb >= EngineMinGb).ToList();
        values.Put(SensorKeys.GpuVramLlm, engines.Sum(p => p.DedicatedGb));

        var full = values.TryGetValue(SensorKeys.GpuVramPct, out var pct) && pct >= SpillVramPct;
        values.Put(SensorKeys.GpuVramSpill, full ? engines.Sum(p => p.SharedGb) : 0);

        if (processes.All(p => p.LoadPct != null))
            values.Put(SensorKeys.GpuLoadLlm, Math.Min(100, engines.Sum(p => p.LoadPct ?? 0)));
    }

    private bool OnThisGpu(string instance) => _luid == null || instance.Contains(_luid, StringComparison.OrdinalIgnoreCase);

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

/// <summary>Finds the id Windows uses for a graphics adapter, so counters from an integrated GPU aren't mixed in.</summary>
internal static unsafe class DxgiAdapters
{
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);

    /// <summary>The adapter's id as written in counter instance names, or null if it can't be determined.</summary>
    public static string? FindLuid(string adapterName)
    {
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            if (CreateDXGIFactory1(in iid, out var factory) != 0)
                return null;
            try
            {
                for (uint i = 0; ; i++)
                {
                    IntPtr adapter;
                    var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Method(factory, 12);
                    if (enumAdapters1(factory, i, &adapter) != 0)
                        return null;
                    try
                    {
                        AdapterDesc1 desc;
                        var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc1*, int>)Method(adapter, 10);
                        if (getDesc1(adapter, &desc) == 0
                            && new string(desc.Description).Equals(adapterName, StringComparison.OrdinalIgnoreCase))
                            return $"luid_0x{desc.LuidHigh:X8}_0x{desc.LuidLow:X8}";
                    }
                    finally
                    {
                        Marshal.Release(adapter);
                    }
                }
            }
            finally
            {
                Marshal.Release(factory);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static void* Method(IntPtr comObject, int slot) => (*(void***)comObject)[slot];
}
