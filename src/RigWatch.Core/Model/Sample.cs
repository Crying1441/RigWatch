namespace RigWatch.Core.Model;

/// <summary>One poll of every sensor. Timestamps are Unix milliseconds (UTC).</summary>
public sealed class Sample
{
    public Sample(long timestampMs, IReadOnlyDictionary<string, double> values, string? llmProcess)
    {
        TimestampMs = timestampMs;
        Values = values;
        LlmProcess = llmProcess;
    }

    public long TimestampMs { get; }
    public IReadOnlyDictionary<string, double> Values { get; }

    /// <summary>Name of a running LLM runtime process, if one was detected.</summary>
    public string? LlmProcess { get; }

    public double? Get(string key) => Values.TryGetValue(key, out var v) && !double.IsNaN(v) ? v : null;
}

public static class TimeUtil
{
    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static DateTime ToLocal(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;

    public static long FromLocal(DateTime local) => new DateTimeOffset(local).ToUnixTimeMilliseconds();
}
