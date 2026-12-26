namespace VRAMbo.Core.Model;

public enum SensorCategory
{
    Temperature,
    Power,
    Load,
    Clock,
    Fan,
    Memory,
    Flag,
    Info,
}

/// <summary>Describes a sensor by a stable key that survives driver and library changes.</summary>
public sealed record SensorInfo(string Key, string Name, string Unit, string Hardware, SensorCategory Category)
{
    /// <summary>Right-axis series (power, utilization, memory) vs left-axis temperatures.</summary>
    public bool UsesSecondaryAxis => Category is not SensorCategory.Temperature;
}

public static class SensorKeys
{
    public const string GpuTempCore = "gpu0.temp.core";
    public const string GpuTempHotspot = "gpu0.temp.hotspot";
    public const string GpuTempMemory = "gpu0.temp.memory";
    public const string GpuTempDelta = "gpu0.temp.delta";
    public const string GpuLoadCore = "gpu0.load.core";
    public const string GpuLoadMemCtrl = "gpu0.load.memctrl";
    public const string GpuClockCore = "gpu0.clock.core";
    public const string GpuClockMem = "gpu0.clock.mem";
    public const string GpuFanPct = "gpu0.fan.pct";
    public const string GpuFanRpm = "gpu0.fan.rpm";
    public const string GpuPower = "gpu0.power.board";
    public const string GpuPowerLimit = "gpu0.power.limit";
    public const string GpuPowerPct = "gpu0.power.pct";
    public const string GpuVramUsed = "gpu0.vram.used";
    public const string GpuVramTotal = "gpu0.vram.total";
    public const string GpuVramPct = "gpu0.vram.pct";
    public const string GpuVramFree = "gpu0.vram.free";
    public const string GpuVramLlm = "gpu0.vram.llm";
    public const string GpuVramShared = "gpu0.vram.shared";
    public const string GpuVramSpill = "gpu0.vram.spill";
    public const string GpuLoadLlm = "gpu0.load.llm";

    /// <summary>Watt-hours since the driver loaded, from the GPU's own energy meter. Only differences are meaningful.</summary>
    public const string GpuEnergyTotal = "gpu0.energy.total";

    /// <summary>Minutes since a model that is still loaded last did any work.</summary>
    public const string LlmIdleMinutes = "llm.idle.minutes";

    /// <summary>Tokens per second of the latest reply, for as long as a session lasts after one.</summary>
    public const string LlmSpeed = "llm.speed";
    public const string GpuThrottleMask = "gpu0.throttle.mask";
    public const string GpuThrottleThermal = "gpu0.throttle.thermal";
    public const string GpuThrottlePower = "gpu0.throttle.power";
    public const string GpuThrottleHw = "gpu0.throttle.hw";
    public const string GpuPcieGen = "gpu0.pcie.gen";
    public const string GpuPcieWidth = "gpu0.pcie.width";

    public const string CpuLoadTotal = "cpu.load.total";
    public const string CpuLoadPCores = "cpu.load.pcores";
    public const string CpuLoadECores = "cpu.load.ecores";
    // VRAMbo stopped reading these in 2.11, because they need admin rights and a driver. Older history still has them.
    public const string CpuTempPackage = "cpu.temp.package";
    public const string CpuTempHottest = "cpu.temp.hottest";
    public const string CpuTempPCoreAvg = "cpu.temp.pcore_avg";
    public const string CpuTempECoreAvg = "cpu.temp.ecore_avg";
    public const string CpuPowerPackage = "cpu.power.package";
    public const string CpuThrottle = "cpu.throttle";

    public const string RamUsed = "ram.used";
    public const string RamPct = "ram.pct";
    public const string RamTotal = "ram.total";
    public const string RamInstalled = "ram.installed";
    public const string RamCommit = "ram.commit";
    public const string RamCommitPct = "ram.commit.pct";
    public const string RamCommitLimit = "ram.commit.limit";

    /// <summary>VRAM of one LLM app or one other program; the name follows. Used by the VRAM timeline.</summary>
    public const string GpuVramLlmApp = "gpu0.vram.app.llm.";
    public const string GpuVramProgram = "gpu0.vram.app.other.";

    public static bool IsVramByProgram(string key) => key.StartsWith("gpu0.vram.app.", StringComparison.Ordinal);

    /// <summary>Readings from before 2.11 that nothing reports any more: CPU temperature and power, motherboard and drives.</summary>
    public static bool IsDiscontinued(string key) => key is CpuPowerPackage or CpuThrottle
        || key.StartsWith("cpu.temp.", StringComparison.Ordinal) || key.StartsWith("board.temp.", StringComparison.Ordinal)
        || key.StartsWith("storage", StringComparison.Ordinal);

    /// <summary>Bookkeeping sensors that are stored but never offered in card and chart pickers.</summary>
    public static bool IsInternal(string key) => key is GpuThrottleMask or GpuEnergyTotal || IsVramByProgram(key);
}
