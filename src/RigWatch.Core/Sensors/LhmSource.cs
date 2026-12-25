using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using RigWatch.Core.Model;

namespace RigWatch.Core.Sensors;

/// <summary>
/// LibreHardwareMonitor sensors. GPU groups never need a driver. CPU, motherboard and storage groups
/// go through PawnIO and are only opened when <c>cpuBoardEnabled</c> is true.
/// </summary>
public sealed partial class LhmSource : ISensorSource
{
    private readonly Computer _computer;
    private readonly int _pCoreCount;
    private readonly Dictionary<string, SensorInfo> _sensors = new();
    private readonly object _sensorsLock = new();
    private bool _opened;

    public LhmSource(bool cpuBoardEnabled, int pCoreCount = 0)
    {
        CpuBoardEnabled = cpuBoardEnabled;
        _pCoreCount = pCoreCount;
        _computer = new Computer
        {
            IsGpuEnabled = true,
            IsCpuEnabled = cpuBoardEnabled,
            IsMotherboardEnabled = cpuBoardEnabled,
            IsStorageEnabled = cpuBoardEnabled,
        };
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
    public bool CpuBoardEnabled { get; }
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
        var storageIndex = 0;
        foreach (var hw in _computer.Hardware)
        {
            // Refreshing hardware is the slowest part of a sample, so skip what isn't read below (e.g. an integrated GPU).
            if (hw.HardwareType is not (HardwareType.GpuNvidia or HardwareType.Cpu or HardwareType.Motherboard or HardwareType.Storage))
                continue;
            hw.Update();
            foreach (var sub in hw.SubHardware)
                sub.Update();

            switch (hw.HardwareType)
            {
                case HardwareType.GpuNvidia:
                    ReadGpu(hw, $"gpu{gpuIndex++}", values);
                    break;
                case HardwareType.Cpu when CpuBoardEnabled:
                    ReadCpu(hw, values);
                    break;
                case HardwareType.Motherboard when CpuBoardEnabled:
                    foreach (var sub in hw.SubHardware)
                        ReadBoard(sub, values);
                    break;
                case HardwareType.Storage when CpuBoardEnabled:
                    ReadStorage(hw, $"storage{storageIndex++}", values);
                    break;
            }
        }
    }

    private void ReadGpu(IHardware hw, string p, IDictionary<string, double> values)
    {
        double? fanRpm = null;
        foreach (var s in hw.Sensors)
        {
            var name = s.Name;
            switch (s.SensorType)
            {
                case SensorType.Temperature when name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase):
                    Emit(values, $"{p}.temp.hotspot", "GPU hotspot", "°C", hw.Name, SensorCategory.Temperature, s.Value);
                    break;
                case SensorType.Temperature when name.Contains("Memory", StringComparison.OrdinalIgnoreCase):
                    Emit(values, $"{p}.temp.memory", "GPU memory junction", "°C", hw.Name, SensorCategory.Temperature, s.Value);
                    break;
                case SensorType.Temperature when name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase):
                    Emit(values, $"{p}.temp.core", "GPU core", "°C", hw.Name, SensorCategory.Temperature, s.Value);
                    break;
                case SensorType.Fan when s.Value is { } rpm:
                    fanRpm = Math.Max(fanRpm ?? 0, rpm);
                    break;
                case SensorType.Load when name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase):
                    Emit(values, $"{p}.load.core", "GPU utilization", "%", hw.Name, SensorCategory.Load, s.Value);
                    break;
                case SensorType.Power when name.Contains("Package", StringComparison.OrdinalIgnoreCase)
                                           || name.Equals("GPU Power", StringComparison.OrdinalIgnoreCase):
                    Emit(values, $"{p}.power.board", "GPU power", "W", hw.Name, SensorCategory.Power, s.Value);
                    break;
            }
        }
        // 0 RPM is a real reading: most cards stop their fans when idle.
        Emit(values, $"{p}.fan.rpm", "GPU fan speed", "RPM", hw.Name, SensorCategory.Fan, fanRpm);
    }

    private void ReadCpu(IHardware hw, IDictionary<string, double> values)
    {
        var coreTemps = new List<(int Index, string Name, double Value)>();
        double? coreMax = null;
        foreach (var s in hw.Sensors)
        {
            if (s.Value is not { } raw)
                continue;
            double v = raw;
            var name = s.Name;
            if (s.SensorType == SensorType.Temperature)
            {
                if (name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase))
                    Emit(values, SensorKeys.CpuTempPackage, "CPU package", "°C", hw.Name, SensorCategory.Temperature, v);
                else if (name.Equals("Core Max", StringComparison.OrdinalIgnoreCase))
                    coreMax = v;
                else if (CoreNumber().Match(name) is { Success: true } m && !name.Contains("Distance", StringComparison.OrdinalIgnoreCase))
                    coreTemps.Add((int.Parse(m.Groups[1].Value), name, v));
            }
            else if (s.SensorType == SensorType.Power && name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase))
            {
                Emit(values, SensorKeys.CpuPowerPackage, "CPU package power", "W", hw.Name, SensorCategory.Power, v);
            }
            else if (name.Contains("Throttl", StringComparison.OrdinalIgnoreCase))
            {
                Emit(values, SensorKeys.CpuThrottle, "CPU throttling", "flag", hw.Name, SensorCategory.Flag, v > 0 ? 1 : 0);
            }
        }

        if (coreTemps.Count == 0)
            return;

        Emit(values, SensorKeys.CpuTempHottest, "CPU hottest core", "°C", hw.Name, SensorCategory.Temperature,
            coreMax ?? coreTemps.Max(c => c.Value));

        var pCores = coreTemps.Where(c => c.Name.StartsWith("P-Core", StringComparison.OrdinalIgnoreCase)).ToList();
        var eCores = coreTemps.Where(c => c.Name.StartsWith("E-Core", StringComparison.OrdinalIgnoreCase)).ToList();
        if (pCores.Count == 0 && eCores.Count == 0 && _pCoreCount > 0 && coreTemps.Count > _pCoreCount)
        {
            // Hybrid Intel parts enumerate P-cores first when LHM does not label core types.
            pCores = coreTemps.Where(c => c.Index <= _pCoreCount).ToList();
            eCores = coreTemps.Where(c => c.Index > _pCoreCount).ToList();
        }
        if (pCores.Count > 0)
            Emit(values, SensorKeys.CpuTempPCoreAvg, "CPU P-core average", "°C", hw.Name, SensorCategory.Temperature, pCores.Average(c => c.Value));
        if (eCores.Count > 0)
            Emit(values, SensorKeys.CpuTempECoreAvg, "CPU E-core average", "°C", hw.Name, SensorCategory.Temperature, eCores.Average(c => c.Value));
    }

    private void ReadBoard(IHardware sub, IDictionary<string, double> values)
    {
        foreach (var s in sub.Sensors)
        {
            if (s.SensorType != SensorType.Temperature || s.Value is not { } v || v is <= 0 or > 150)
                continue;
            Emit(values, $"board.temp.{Slug(s.Name)}", $"Board {s.Name}", "°C", sub.Name, SensorCategory.Temperature, v);
        }
    }

    private void ReadStorage(IHardware hw, string p, IDictionary<string, double> values)
    {
        var temp = hw.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Value is > 0);
        if (temp != null)
            Emit(values, $"{p}.temp", $"{hw.Name} temperature", "°C", hw.Name, SensorCategory.Temperature, temp.Value);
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

    private static string Slug(string s) => NonWord().Replace(s.ToLowerInvariant(), "_").Trim('_');

    [GeneratedRegex(@"Core #(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex CoreNumber();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonWord();

    public void Dispose()
    {
        if (_opened)
        {
            try { _computer.Close(); } catch { /* best effort */ }
            _opened = false;
        }
    }
}
