using RigWatch.Core.Model;

namespace RigWatch.Core.Rules;

public enum AlertKind
{
    /// <summary>Value at or above <see cref="AlertRule.Threshold"/> for <see cref="AlertRule.SustainSeconds"/>.</summary>
    Threshold,

    /// <summary>A 0/1 flag sensor such as a throttle reason; fires as soon as the flag is set.</summary>
    Flag,

    /// <summary>Fan at or above the threshold while <see cref="AlertRule.SecondaryKey"/> keeps rising over the window.</summary>
    FanLosingGround,
}

public sealed class AlertRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public AlertKind Kind { get; set; } = AlertKind.Threshold;
    public string SensorKey { get; set; } = "";
    public double Threshold { get; set; }
    public int SustainSeconds { get; set; }
    public int CooldownSeconds { get; set; } = 600;
    public Severity Severity { get; set; } = Severity.Warning;
    public bool Enabled { get; set; } = true;

    /// <summary>For <see cref="AlertKind.FanLosingGround"/>: the temperature that must keep rising.</summary>
    public string? SecondaryKey { get; set; }

    /// <summary>For <see cref="AlertKind.FanLosingGround"/>: how far back to compare the temperature.</summary>
    public int WindowSeconds { get; set; } = 120;

    /// <summary>The sensor whose tile and chart reflect this rule's alert state.</summary>
    public string DisplayKey => Kind == AlertKind.FanLosingGround && SecondaryKey != null ? SecondaryKey : SensorKey;

    /// <summary>Added by the user rather than shipped with the app, so it can be deleted.</summary>
    public bool Custom { get; set; }

    public AlertRule Clone() => (AlertRule)MemberwiseClone();

    public static List<AlertRule> Defaults() => new()
    {
        new() { Id = "gpu-core", Name = "GPU core hot", SensorKey = SensorKeys.GpuTempCore, Threshold = 83, SustainSeconds = 30 },
        new() { Id = "gpu-hotspot", Name = "GPU hotspot hot", SensorKey = SensorKeys.GpuTempHotspot, Threshold = 95, SustainSeconds = 15 },
        new() { Id = "gpu-mem-warn", Name = "GPU memory junction hot", SensorKey = SensorKeys.GpuTempMemory, Threshold = 95, SustainSeconds = 30 },
        new() { Id = "gpu-mem-crit", Name = "GPU memory junction critical", SensorKey = SensorKeys.GpuTempMemory, Threshold = 100, SustainSeconds = 30, Severity = Severity.Critical },
        new() { Id = "gpu-thermal-throttle", Name = "GPU thermal throttling", Kind = AlertKind.Flag, SensorKey = SensorKeys.GpuThrottleThermal, Threshold = 1, SustainSeconds = 0, CooldownSeconds = 300 },
        new() { Id = "vram-full", Name = "VRAM nearly full", SensorKey = SensorKeys.GpuVramPct, Threshold = 95, SustainSeconds = 60 },
        new() { Id = "vram-spill", Name = "Model overflowing into system RAM", SensorKey = SensorKeys.GpuVramSpill, Threshold = 1, SustainSeconds = 20, CooldownSeconds = 1800 },
        new() { Id = "model-idle", Name = "Loaded model sitting idle (minutes)", SensorKey = SensorKeys.LlmIdleMinutes, Threshold = 60, CooldownSeconds = 3600, Severity = Severity.Info },
        new() { Id = "cpu-package", Name = "CPU package hot", SensorKey = SensorKeys.CpuTempPackage, Threshold = 95, SustainSeconds = 15 },
        new() { Id = "fan-losing", Name = "GPU cooler losing ground", Kind = AlertKind.FanLosingGround, SensorKey = SensorKeys.GpuFanPct, SecondaryKey = SensorKeys.GpuTempCore, Threshold = 90, WindowSeconds = 120, Severity = Severity.Info },
    };
}
