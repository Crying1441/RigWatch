namespace RigWatch.Core.Model;

public enum Severity
{
    Info = 0,
    Warning = 1,
    Critical = 2,
}

public static class EventKinds
{
    public const string Threshold = "threshold";
    public const string Throttle = "throttle";
    public const string Trend = "trend";
    public const string AppStart = "app_start";
    public const string AppStop = "app_stop";
    public const string SensorLost = "sensor_lost";
    public const string SensorRecovered = "sensor_recovered";
    public const string Session = "llm_session";
}

public sealed record EventRecord(long Id, long TimestampMs, string Kind, Severity Severity, string? SensorKey, double? Value, string Message);

public sealed class LlmSessionSummary
{
    public string Process { get; set; } = "";

    /// <summary>Model(s) loaded during the session, e.g. "Qwen3 27B · Q4_K_M · 32k ctx"; null if the runtime didn't say.</summary>
    public string? Model { get; set; }

    public long StartMs { get; set; }
    public long EndMs { get; set; }
    public double DurationSeconds { get; set; }
    public double? PeakGpuCore { get; set; }
    public double? AvgGpuCore { get; set; }
    public double? PeakHotspot { get; set; }
    public double? AvgHotspot { get; set; }
    public double? PeakMemoryJunction { get; set; }
    public double? AvgMemoryJunction { get; set; }
    public double? PeakVramGb { get; set; }
    public double? PeakVramPct { get; set; }
    public double? AvgPowerW { get; set; }
    public double? PeakPowerW { get; set; }
    public double? AvgGpuLoad { get; set; }
    public double? PeakCpuPackage { get; set; }
    public double ThermalThrottleSeconds { get; set; }
    public double PowerThrottleSeconds { get; set; }

    /// <summary>GPU energy from start to last activity, from the GPU's own meter when it has one.</summary>
    public double EnergyWh { get; set; }

    /// <summary>Replies whose speed the runtime reported. The token fields below cover only these.</summary>
    public int Replies { get; set; }
    public long PromptTokens { get; set; }
    public long OutputTokens { get; set; }
    public double? AvgTokensPerSecond { get; set; }
    public double? AvgFirstTokenSeconds { get; set; }

    /// <summary>Whole-GPU energy per generated token, or null if no speed was reported.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double? JoulesPerToken => OutputTokens > 0 && EnergyWh > 0 ? EnergyWh * 3600 / OutputTokens : null;
}

public sealed record LlmSessionRecord(long Id, string Process, long StartMs, long? EndMs, LlmSessionSummary Summary);

/// <summary>A stored bucket as returned from queries (timestamps in Unix ms).</summary>
public readonly record struct BucketPoint(long StartMs, int IntervalSeconds, double Min, double Avg, double Max, int Samples = 1);
