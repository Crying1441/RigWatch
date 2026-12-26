using LibreHardwareMonitor.Hardware;
using VRAMbo.Core.Model;

namespace VRAMbo.Core.Sensors;

/// <summary>
/// LibreHardwareMonitor's graphics card sensors, which need no driver and no admin rights. Its CPU, motherboard and
/// drive sensors need both, so they are never opened.
/// </summary>
public sealed class LhmSource : ISensorSource
{
    private readonly Computer _computer;
    private readonly Dictionary<string, SensorInfo> _sensors = new();
    private readonly object _sensorsLock = new();
    private readonly IReadOnlyList<GpuSlot> _gpus;
    private readonly Dictionary<IHardware, GpuSlot?> _slots = new();
    private bool _opened;

    /// <param name="gpus">Graphics cards to read here because NVIDIA's own library doesn't cover them.</param>
    public LhmSource(IReadOnlyList<GpuSlot> gpus)
    {
        _gpus = gpus;
        _computer = new Computer { IsGpuEnabled = true };
        try
        {
            _computer.Open();
            _opened = true;
        }
        catch (Exception ex)
        {
            OpenError = ex.Message;
        }
    }

    public string Name => "LibreHardwareMonitor";
    public string? OpenError { get; }

    public IReadOnlyList<SensorInfo> Sensors
    {
        get { lock (_sensorsLock) return _sensors.Values.ToList(); }
    }

    public void Read(IDictionary<string, double> values)
    {
        if (!_opened)
            return;

        var gpuIndex = 0;
        foreach (var hw in _computer.Hardware)
        {
            // Refreshing hardware is the slowest part of a sample, so skip what isn't read below (e.g. an integrated GPU).
            var slot = SlotFor(hw);
            if (slot == null && hw.HardwareType is not HardwareType.GpuNvidia)
                continue;
            hw.Update();
            foreach (var sub in hw.SubHardware)
                sub.Update();

            switch (hw.HardwareType)
            {
                case HardwareType.GpuNvidia:
                    ReadGpu(hw, slot?.Prefix ?? $"gpu{gpuIndex++}", slot, values);
                    break;
                case HardwareType.GpuAmd or HardwareType.GpuIntel:
                    ReadGpu(hw, slot!.Prefix, slot, values);
                    break;
            }
        }
    }

    /// <summary>The slot this hardware fills, or null when it is covered elsewhere or not reported.</summary>
    private GpuSlot? SlotFor(IHardware hw)
    {
        GpuVendor? vendor = hw.HardwareType switch
        {
            HardwareType.GpuNvidia => GpuVendor.Nvidia,
            HardwareType.GpuAmd => GpuVendor.Amd,
            HardwareType.GpuIntel => GpuVendor.Intel,
            _ => null,
        };
        if (vendor == null)
            return null;
        if (!_slots.TryGetValue(hw, out var slot))
            _slots[hw] = slot = MatchSlot(hw.Name, vendor.Value, _gpus, _slots.Values);
        return slot;
    }

    /// <summary>
    /// Drivers and Windows sometimes spell a card's name differently. A single leftover card of the same vendor is a
    /// safe match; with several, guessing could swap their readings.
    /// </summary>
    internal static GpuSlot? MatchSlot(string name, GpuVendor vendor, IReadOnlyList<GpuSlot> gpus, IEnumerable<GpuSlot?> taken)
    {
        var free = gpus.Where(g => g.Adapter.Vendor == vendor).Except(taken.OfType<GpuSlot>()).ToList();
        return free.FirstOrDefault(g => g.Adapter.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
               ?? (free.Count == 1 && !LooksIntegratedNextToCard(name, free[0]) ? free[0] : null);
    }

    private static bool LooksIntegratedNextToCard(string name, GpuSlot slot) =>
        !slot.Adapter.IsIntegrated && new GpuAdapter(name, slot.Adapter.Vendor, 2, 0, "").IsIntegrated;

    private void ReadGpu(IHardware hw, string p, GpuSlot? slot, IDictionary<string, double> values)
    {
        foreach (var r in MapGpu(hw.Sensors.Select(s => (s.SensorType, s.Name, s.Value)), slot))
            Emit(values, $"{p}.{r.Key}", r.Name, r.Unit, hw.Name, r.Category, r.Value);
    }

    internal readonly record struct GpuReading(string Key, string Name, string Unit, SensorCategory Category, double Value);

    // Whole-card power first; AMD and Intel cards differ in which of these they report.
    private static readonly string[] PowerNames = { "GPU Total", "GPU Package", "GPU Power", "GPU PPT", "GPU Core" };

    /// <summary>Translates one card's sensors into VRAMbo's readings.</summary>
    /// <param name="slot">Null for an NVIDIA card, where this only adds what NVIDIA's library lacks.</param>
    internal static List<GpuReading> MapGpu(IEnumerable<(SensorType Type, string Name, float? Value)> sensors, GpuSlot? slot)
    {
        var result = new List<GpuReading>();
        var all = sensors.Where(s => s.Value is { } v && float.IsFinite(v)).Select(s => (s.Type, s.Name, Value: (double)s.Value!.Value)).ToList();

        double? Find(SensorType type, string name)
        {
            foreach (var s in all)
                if (s.Type == type && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return s.Value;
            return null;
        }

        void Add(string key, string name, string unit, SensorCategory category, double? value)
        {
            if (value is { } v)
                result.Add(new GpuReading(key, name, unit, category, v));
        }

        // Drivers report 0 degrees for a sensor the card doesn't have.
        double? Temperature(string part) => all.Where(s => s.Type == SensorType.Temperature && s.Value > 0
            && s.Name.Contains(part, StringComparison.OrdinalIgnoreCase)).Select(s => (double?)s.Value).FirstOrDefault();

        Add("temp.core", "GPU core", "°C", SensorCategory.Temperature, Find(SensorType.Temperature, "GPU Core") is > 0 and var core ? core : null);
        Add("temp.hotspot", "GPU hotspot", "°C", SensorCategory.Temperature, Temperature("Hot Spot"));
        Add("temp.memory", slot == null ? "GPU memory junction" : "GPU memory", "°C", SensorCategory.Temperature, Temperature("Memory"));
        Add("load.core", "GPU utilization", "%", SensorCategory.Load, Find(SensorType.Load, "GPU Core"));
        Add("power.board", "GPU power", "W", SensorCategory.Power,
            PowerNames.Take(slot == null ? 3 : PowerNames.Length).Select(n => Find(SensorType.Power, n)).FirstOrDefault(v => v is > 0));
        // 0 RPM is a real reading: most cards stop their fans when idle.
        Add("fan.rpm", "GPU fan speed", "RPM", SensorCategory.Fan,
            all.Where(s => s.Type == SensorType.Fan).Select(s => (double?)s.Value).Max());
        if (slot == null)
            return result;

        Add("clock.core", "GPU core clock", "MHz", SensorCategory.Clock, Find(SensorType.Clock, "GPU Core"));
        Add("clock.mem", "GPU memory clock", "MHz", SensorCategory.Clock, Find(SensorType.Clock, "GPU Memory"));
        Add("fan.pct", "GPU fan", "%", SensorCategory.Fan, Find(SensorType.Control, "GPU Fan"));

        // An integrated GPU's memory is mostly borrowed RAM, which GpuProcessSource adds up.
        if (slot.Adapter.IsIntegrated)
            return result;
        var used = Find(SensorType.SmallData, "GPU Memory Used") ?? Find(SensorType.SmallData, "D3D Dedicated Memory Used");
        var total = Find(SensorType.SmallData, "GPU Memory Total") is > 0 and var t ? t : slot.Adapter.DedicatedGb * 1024;
        if (used is not { } u || total <= 0)
            return result;
        Add("vram.used", "VRAM used", "GB", SensorCategory.Memory, u / 1024);
        Add("vram.total", "VRAM total", "GB", SensorCategory.Info, total / 1024);
        Add("vram.free", "VRAM free", "GB", SensorCategory.Memory, Math.Max(0, total - u) / 1024);
        Add("vram.pct", "VRAM used", "%", SensorCategory.Memory, Math.Min(100, u / total * 100));
        return result;
    }

    private void Emit(IDictionary<string, double> values, string key, string name, string unit, string hw,
        SensorCategory category, double? value)
    {
        if (value is null)
            return;
        lock (_sensorsLock)
        {
            if (!_sensors.ContainsKey(key))
                _sensors[key] = new SensorInfo(key, name, unit, hw, category);
        }
        values.Put(key, value);
    }

    public void Dispose()
    {
        if (_opened)
        {
            try { _computer.Close(); } catch { /* best effort */ }
            _opened = false;
        }
    }
}
