using System.Runtime.InteropServices;
using System.Text;
using RigWatch.Core.Model;

namespace RigWatch.Core.Sensors;

/// <summary>
/// Reads NVIDIA GPU state through NVML (nvml.dll ships with the NVIDIA driver). User-mode only, no admin.
/// </summary>
public sealed class NvmlSource : ISensorSource
{
    [Flags]
    public enum ClockEventReasons : ulong
    {
        None = 0,
        GpuIdle = 0x1,
        ApplicationsClocksSetting = 0x2,
        SwPowerCap = 0x4,
        HwSlowdown = 0x8,
        SyncBoost = 0x10,
        SwThermalSlowdown = 0x20,
        HwThermalSlowdown = 0x40,
        HwPowerBrakeSlowdown = 0x80,
        DisplayClockSetting = 0x100,
    }

    private readonly List<(IntPtr Handle, string Prefix)> _devices = new();
    private readonly List<SensorInfo> _sensors = new();
    private bool _initialized;
    private bool _useLegacyThrottleApi;

    public NvmlSource()
    {
        try
        {
            if (Native.nvmlInit_v2() != 0)
                return;
            _initialized = true;
            if (Native.nvmlDeviceGetCount_v2(out var count) != 0)
                return;
            for (uint i = 0; i < count; i++)
            {
                if (Native.nvmlDeviceGetHandleByIndex_v2(i, out var handle) != 0)
                    continue;
                var prefix = $"gpu{i}";
                _devices.Add((handle, prefix));
                DeviceNames.Add(GetName(handle));
                AddSensors(prefix, DeviceNames[^1]);
            }
        }
        catch (DllNotFoundException)
        {
            _initialized = false;
        }
    }

    public string Name => "NVML";
    public bool IsAvailable => _initialized && _devices.Count > 0;
    public List<string> DeviceNames { get; } = new();
    public IReadOnlyList<SensorInfo> Sensors => _sensors;

    /// <summary>
    /// GPU load per process id on the first GPU at the last read. Null when the driver can't attribute load, which
    /// is different from an empty result (nothing is using the GPU).
    /// </summary>
    public IReadOnlyDictionary<int, double>? ProcessLoad { get; private set; }

    private ulong _processLoadSince;
    private bool _processLoadUnsupported;

    private void AddSensors(string p, string hw)
    {
        _sensors.AddRange(new[]
        {
            new SensorInfo($"{p}.temp.core", "GPU core", "°C", hw, SensorCategory.Temperature),
            new SensorInfo($"{p}.load.core", "GPU utilization", "%", hw, SensorCategory.Load),
            new SensorInfo($"{p}.load.memctrl", "GPU memory controller", "%", hw, SensorCategory.Load),
            new SensorInfo($"{p}.clock.core", "GPU core clock", "MHz", hw, SensorCategory.Clock),
            new SensorInfo($"{p}.clock.mem", "GPU memory clock", "MHz", hw, SensorCategory.Clock),
            new SensorInfo($"{p}.fan.pct", "GPU fan", "%", hw, SensorCategory.Fan),
            new SensorInfo($"{p}.power.board", "GPU power", "W", hw, SensorCategory.Power),
            new SensorInfo($"{p}.power.limit", "GPU power limit", "W", hw, SensorCategory.Power),
            new SensorInfo($"{p}.power.pct", "GPU power of limit", "%", hw, SensorCategory.Power),
            new SensorInfo($"{p}.vram.used", "VRAM used", "GB", hw, SensorCategory.Memory),
            new SensorInfo($"{p}.vram.free", "VRAM free", "GB", hw, SensorCategory.Memory),
            new SensorInfo($"{p}.vram.total", "VRAM total", "GB", hw, SensorCategory.Info),
            new SensorInfo($"{p}.energy.total", "GPU energy meter", "Wh", hw, SensorCategory.Info),
            new SensorInfo($"{p}.vram.pct", "VRAM used", "%", hw, SensorCategory.Memory),
            new SensorInfo($"{p}.throttle.mask", "Clock event reasons", "bits", hw, SensorCategory.Flag),
            new SensorInfo($"{p}.throttle.thermal", "Thermal throttle", "flag", hw, SensorCategory.Flag),
            new SensorInfo($"{p}.throttle.power", "Power throttle", "flag", hw, SensorCategory.Flag),
            new SensorInfo($"{p}.throttle.hw", "Hardware slowdown", "flag", hw, SensorCategory.Flag),
            new SensorInfo($"{p}.pcie.gen", "PCIe generation", "", hw, SensorCategory.Info),
            new SensorInfo($"{p}.pcie.width", "PCIe width", "x", hw, SensorCategory.Info),
        });
    }

    public void Read(IDictionary<string, double> values)
    {
        if (!IsAvailable)
            return;

        foreach (var (h, p) in _devices)
        {
            if (Native.nvmlDeviceGetTemperature(h, 0, out var temp) == 0)
                values.Put($"{p}.temp.core", temp);

            if (Native.nvmlDeviceGetUtilizationRates(h, out var util) == 0)
            {
                values.Put($"{p}.load.core", util.Gpu);
                values.Put($"{p}.load.memctrl", util.Memory);
            }

            if (Native.nvmlDeviceGetClockInfo(h, 0, out var gfx) == 0)
                values.Put($"{p}.clock.core", gfx);
            if (Native.nvmlDeviceGetClockInfo(h, 2, out var mem) == 0)
                values.Put($"{p}.clock.mem", mem);

            if (Native.nvmlDeviceGetFanSpeed(h, out var fan) == 0)
                values.Put($"{p}.fan.pct", fan);

            double? power = null, limit = null;
            if (Native.nvmlDeviceGetPowerUsage(h, out var mw) == 0)
                power = mw / 1000.0;
            if (Native.nvmlDeviceGetEnforcedPowerLimit(h, out var limitMw) == 0)
                limit = limitMw / 1000.0;
            values.Put($"{p}.power.board", power);
            values.Put($"{p}.power.limit", limit);
            if (power is { } pw && limit is > 0)
                values.Put($"{p}.power.pct", pw / limit.Value * 100.0);

            if (TryGetEnergyWh(h) is { } energy)
                values.Put($"{p}.energy.total", energy);

            if (TryGetMemory(h, out var total, out var used, out var free))
            {
                const double gb = 1024.0 * 1024 * 1024;
                values.Put($"{p}.vram.used", used / gb);
                values.Put($"{p}.vram.free", free / gb);
                values.Put($"{p}.vram.total", total / gb);
                values.Put($"{p}.vram.pct", (double)used / total * 100.0);
            }

            if (TryGetClockEventReasons(h, out var reasons))
            {
                values.Put($"{p}.throttle.mask", (double)(ulong)reasons);
                values.Put($"{p}.throttle.thermal",
                    (reasons & (ClockEventReasons.SwThermalSlowdown | ClockEventReasons.HwThermalSlowdown)) != 0 ? 1 : 0);
                values.Put($"{p}.throttle.power",
                    (reasons & (ClockEventReasons.SwPowerCap | ClockEventReasons.HwPowerBrakeSlowdown)) != 0 ? 1 : 0);
                values.Put($"{p}.throttle.hw", (reasons & ClockEventReasons.HwSlowdown) != 0 ? 1 : 0);
            }

            if (Native.nvmlDeviceGetCurrPcieLinkGeneration(h, out var gen) == 0)
                values.Put($"{p}.pcie.gen", gen);
            if (Native.nvmlDeviceGetCurrPcieLinkWidth(h, out var width) == 0)
                values.Put($"{p}.pcie.width", width);
        }
        ProcessLoad = ReadProcessLoad(_devices[0].Handle);
    }

    private bool _energyUnsupported;

    /// <summary>The GPU's own energy meter (Volta and newer), which misses nothing between polls.</summary>
    private double? TryGetEnergyWh(IntPtr h)
    {
        if (_energyUnsupported)
            return null;
        try
        {
            if (Native.nvmlDeviceGetTotalEnergyConsumption(h, out var millijoules) == 0)
                return millijoules / 3_600_000.0;
        }
        catch (EntryPointNotFoundException)
        {
            _energyUnsupported = true;
        }
        return null;
    }

    private IReadOnlyDictionary<int, double>? ReadProcessLoad(IntPtr h)
    {
        const int success = 0, notFound = 6, insufficientSize = 7;
        if (_processLoadUnsupported)
            return null;
        try
        {
            uint count = 0;
            var rc = Native.nvmlDeviceGetProcessUtilization(h, null, ref count, _processLoadSince);
            if (rc == notFound || (rc == success && count == 0))
                return new Dictionary<int, double>();
            if (rc is not (success or insufficientSize))
            {
                _processLoadUnsupported = true;
                return null;
            }

            var samples = new NvmlProcessUtilization[count + 8];
            count = (uint)samples.Length;
            rc = Native.nvmlDeviceGetProcessUtilization(h, samples, ref count, _processLoadSince);
            if (rc != success)
                return new Dictionary<int, double>();

            var totals = new Dictionary<int, (double Sum, int Count)>();
            foreach (var s in samples.AsSpan(0, (int)Math.Min(count, (uint)samples.Length)))
            {
                // Idle entries come back as filler with a stale time stamp or an out-of-range load.
                if (s.Pid == 0 || s.TimeStamp <= _processLoadSince && _processLoadSince != 0 || s.SmUtil > 100)
                    continue;
                var t = totals.GetValueOrDefault((int)s.Pid);
                totals[(int)s.Pid] = (t.Sum + s.SmUtil, t.Count + 1);
            }
            foreach (var s in samples.AsSpan(0, (int)Math.Min(count, (uint)samples.Length)))
                _processLoadSince = Math.Max(_processLoadSince, s.TimeStamp);
            return totals.ToDictionary(t => t.Key, t => t.Value.Sum / t.Value.Count);
        }
        catch (EntryPointNotFoundException)
        {
            _processLoadUnsupported = true;
            return null;
        }
    }

    private bool TryGetClockEventReasons(IntPtr h, out ClockEventReasons reasons)
    {
        reasons = ClockEventReasons.None;
        if (!_useLegacyThrottleApi)
        {
            try
            {
                if (Native.nvmlDeviceGetCurrentClocksEventReasons(h, out var r) == 0)
                {
                    reasons = (ClockEventReasons)r;
                    return true;
                }
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                _useLegacyThrottleApi = true;
            }
        }

        if (Native.nvmlDeviceGetCurrentClocksThrottleReasons(h, out var legacy) == 0)
        {
            reasons = (ClockEventReasons)legacy;
            return true;
        }
        return false;
    }

    private static string GetName(IntPtr handle)
    {
        var sb = new StringBuilder(96);
        return Native.nvmlDeviceGetName(handle, sb, (uint)sb.Capacity) == 0 ? sb.ToString() : "NVIDIA GPU";
    }

    public void Dispose()
    {
        if (_initialized)
        {
            try { Native.nvmlShutdown(); } catch { /* driver unloaded */ }
            _initialized = false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    private bool _memoryV2Missing;

    /// <summary>
    /// Prefers the v2 API, whose "used" excludes driver-reserved memory (matching nvidia-smi and Task Manager);
    /// v1 counts the reservation (~0.3 GB) as used.
    /// </summary>
    private bool TryGetMemory(IntPtr h, out ulong total, out ulong used, out ulong free)
    {
        if (!_memoryV2Missing)
        {
            try
            {
                var v2 = new NvmlMemoryV2 { Version = (uint)Marshal.SizeOf<NvmlMemoryV2>() | (2u << 24) };
                if (Native.nvmlDeviceGetMemoryInfo_v2(h, ref v2) == 0 && v2.Total > 0)
                {
                    total = v2.Total;
                    used = v2.Used;
                    free = v2.Free;
                    return true;
                }
            }
            catch (EntryPointNotFoundException)
            {
                _memoryV2Missing = true;
            }
        }
        if (Native.nvmlDeviceGetMemoryInfo(h, out var v1) == 0 && v1.Total > 0)
        {
            total = v1.Total;
            used = v1.Used;
            free = v1.Free;
            return true;
        }
        total = used = free = 0;
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlProcessUtilization
    {
        public uint Pid;
        public ulong TimeStamp;
        public uint SmUtil;
        public uint MemUtil;
        public uint EncUtil;
        public uint DecUtil;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemoryV2
    {
        public uint Version;
        public ulong Total;
        public ulong Reserved;
        public ulong Free;
        public ulong Used;
    }

    private static class Native
    {
        private const string Dll = "nvml.dll";

        [DllImport(Dll)] public static extern int nvmlInit_v2();
        [DllImport(Dll)] public static extern int nvmlShutdown();
        [DllImport(Dll)] public static extern int nvmlDeviceGetCount_v2(out uint count);
        [DllImport(Dll)] public static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport(Dll, CharSet = CharSet.Ansi)] public static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);
        [DllImport(Dll)] public static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);
        [DllImport(Dll)] public static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);
        [DllImport(Dll)] public static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);
        [DllImport(Dll)] public static extern int nvmlDeviceGetMemoryInfo_v2(IntPtr device, ref NvmlMemoryV2 memory);
        [DllImport(Dll)] public static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [DllImport(Dll)] public static extern int nvmlDeviceGetTotalEnergyConsumption(IntPtr device, out ulong millijoules);
        [DllImport(Dll)] public static extern int nvmlDeviceGetProcessUtilization(IntPtr device, [Out] NvmlProcessUtilization[]? samples, ref uint count, ulong lastSeenTimeStamp);
        [DllImport(Dll)] public static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);
        [DllImport(Dll)] public static extern int nvmlDeviceGetClockInfo(IntPtr device, int clockType, out uint mhz);
        [DllImport(Dll)] public static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
        [DllImport(Dll)] public static extern int nvmlDeviceGetCurrentClocksEventReasons(IntPtr device, out ulong reasons);
        [DllImport(Dll)] public static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);
        [DllImport(Dll)] public static extern int nvmlDeviceGetCurrPcieLinkGeneration(IntPtr device, out uint gen);
        [DllImport(Dll)] public static extern int nvmlDeviceGetCurrPcieLinkWidth(IntPtr device, out uint width);
    }
}
