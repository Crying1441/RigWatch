using System.Diagnostics;
using System.Runtime.InteropServices;
using RigWatch.Core.Model;

namespace RigWatch.Core.Sensors;

/// <summary>CPU load and memory from Windows performance counters. No driver or admin rights needed.</summary>
public sealed class WindowsCounterSource : ISensorSource
{
    private readonly PerformanceCounter? _total;
    private readonly List<PerformanceCounter> _pCounters = new();
    private readonly List<PerformanceCounter> _eCounters = new();
    private readonly List<SensorInfo> _sensors = new();
    private readonly double? _installedGb = InstalledMemoryGb();

    public WindowsCounterSource(CpuTopology topology)
    {
        const string hw = "System";
        try
        {
            _total = new PerformanceCounter("Processor", "% Processor Time", "_Total", readOnly: true);
            _total.NextValue();
            _sensors.Add(new SensorInfo(SensorKeys.CpuLoadTotal, "CPU load", "%", hw, SensorCategory.Load));

            if (topology.IsHybrid)
            {
                foreach (var i in topology.PerformanceLogical)
                    _pCounters.Add(CreatePerCpu(i));
                foreach (var i in topology.EfficiencyLogical)
                    _eCounters.Add(CreatePerCpu(i));
                _sensors.Add(new SensorInfo(SensorKeys.CpuLoadPCores, "CPU P-core load", "%", hw, SensorCategory.Load));
                _sensors.Add(new SensorInfo(SensorKeys.CpuLoadECores, "CPU E-core load", "%", hw, SensorCategory.Load));
            }
        }
        catch (Exception)
        {
            // Performance counters can be disabled or corrupted; memory readings still work.
            _total = null;
        }

        _sensors.Add(new SensorInfo(SensorKeys.RamUsed, "RAM used", "GB", hw, SensorCategory.Memory));
        _sensors.Add(new SensorInfo(SensorKeys.RamPct, "RAM used", "%", hw, SensorCategory.Memory));
        _sensors.Add(new SensorInfo(SensorKeys.RamTotal, "RAM usable", "GB", hw, SensorCategory.Info));
        _sensors.Add(new SensorInfo(SensorKeys.RamInstalled, "RAM installed", "GB", hw, SensorCategory.Info));
        _sensors.Add(new SensorInfo(SensorKeys.RamCommitLimit, "Commit limit", "GB", hw, SensorCategory.Info));
        _sensors.Add(new SensorInfo(SensorKeys.RamCommit, "Committed memory", "GB", hw, SensorCategory.Memory));
        _sensors.Add(new SensorInfo(SensorKeys.RamCommitPct, "Committed memory", "%", hw, SensorCategory.Memory));
    }

    private static PerformanceCounter CreatePerCpu(int logicalIndex)
    {
        var c = new PerformanceCounter("Processor", "% Processor Time", logicalIndex.ToString(), readOnly: true);
        c.NextValue();
        return c;
    }

    public string Name => "Windows counters";
    public IReadOnlyList<SensorInfo> Sensors => _sensors;

    public void Read(IDictionary<string, double> values)
    {
        if (_total != null)
        {
            values.Put(SensorKeys.CpuLoadTotal, Math.Clamp(_total.NextValue(), 0, 100));
            if (_pCounters.Count > 0)
                values.Put(SensorKeys.CpuLoadPCores, _pCounters.Average(c => Math.Clamp(c.NextValue(), 0, 100)));
            if (_eCounters.Count > 0)
                values.Put(SensorKeys.CpuLoadECores, _eCounters.Average(c => Math.Clamp(c.NextValue(), 0, 100)));
        }

        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref status) && status.TotalPhys > 0)
        {
            const double gb = 1024.0 * 1024 * 1024;
            var used = status.TotalPhys - status.AvailPhys;
            var commit = status.TotalPageFile - status.AvailPageFile;
            values.Put(SensorKeys.RamUsed, used / gb);
            values.Put(SensorKeys.RamPct, (double)used / status.TotalPhys * 100);
            values.Put(SensorKeys.RamTotal, status.TotalPhys / gb);
            values.Put(SensorKeys.RamInstalled, _installedGb);
            values.Put(SensorKeys.RamCommit, commit / gb);
            values.Put(SensorKeys.RamCommitLimit, status.TotalPageFile / gb);
            if (status.TotalPageFile > 0)
                values.Put(SensorKeys.RamCommitPct, (double)commit / status.TotalPageFile * 100);
        }
    }

    /// <summary>Memory fitted to the board. Windows can use slightly less because firmware reserves some.</summary>
    private static double? InstalledMemoryGb()
    {
        try
        {
            return GetPhysicallyInstalledSystemMemory(out var kb) && kb > 0 ? kb / (1024.0 * 1024) : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _total?.Dispose();
        foreach (var c in _pCounters.Concat(_eCounters))
            c.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalKilobytes);
}
