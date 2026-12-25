using RigWatch.Core.Model;
using RigWatch.Core.Sampling;
using RigWatch.Core.Settings;
using RigWatch.Core.Storage;

namespace RigWatch.Core.Notifications;

/// <summary>A scheduled update, ready to post. <c>ModelsRan</c> is false when no session ran in the period.</summary>
public sealed record StatusReport(string Title, DateTimeOffset When, IReadOnlyList<MessageField> Fields, bool ModelsRan);

/// <summary>Lowest, average and highest value over a period, and how long was measured.</summary>
public sealed record RangeStats(double Min, double Avg, double Max, double Seconds)
{
    /// <summary>For a power reading in watts: what was used in that time.</summary>
    public double WattHours => Avg * Seconds / 3600;

    /// <summary>Longest gap between two samples that still counts as measured, rather than as the PC being asleep.</summary>
    private const long MaxGapMs = 30_000;

    /// <summary>Uses the live samples for short periods and stored history for longer ones. Null when nothing was measured.</summary>
    public static RangeStats? For(RigWatchDb db, RingBuffer ring, string key, long fromMs, long toMs)
    {
        // The live buffer holds an hour at one sample a second.
        if (toMs - fromMs <= 50 * 60_000 && ring.OldestTimestamp <= fromMs)
        {
            var (times, values) = ring.Snapshot(key, fromMs, toMs);
            return Combine(times.Zip(values).Zip(times.Skip(1).Append(toMs),
                (a, next) => (a.Second, a.Second, a.Second, Math.Clamp(next - a.First, 0, MaxGapMs) / 1000.0)));
        }
        var tier = toMs - fromMs <= 2 * 86_400_000L ? Tier.Fine : Tier.History;
        return Combine(db.QueryBuckets(key, tier, fromMs, toMs).Select(b => (b.Min, b.Avg, b.Max, (double)b.IntervalSeconds)));
    }

    internal static RangeStats? Combine(IEnumerable<(double Min, double Avg, double Max, double Seconds)> parts)
    {
        var known = parts.Where(p => !double.IsNaN(p.Avg)).ToList();
        if (known.Count == 0)
            return null;
        var seconds = known.Sum(p => p.Seconds);
        return new RangeStats(known.Min(p => p.Min), seconds > 0 ? known.Sum(p => p.Avg * p.Seconds) / seconds : known.Average(p => p.Avg),
            known.Max(p => p.Max), seconds);
    }
}

/// <summary>Everything an update can talk about.</summary>
public sealed record ReportData
{
    public required long FromMs { get; init; }
    public required long ToMs { get; init; }
    public IReadOnlyDictionary<string, double> Now { get; init; } = new Dictionary<string, double>();
    public IReadOnlyList<string> LoadedModels { get; init; } = Array.Empty<string>();
    public RangeStats? Core { get; init; }
    public RangeStats? Memory { get; init; }
    public RangeStats? Power { get; init; }
    public RangeStats? Vram { get; init; }

    /// <summary>Sessions that ended in the period, newest first. Each session is reported once, by the update after it ends.</summary>
    public IReadOnlyList<LlmSessionSummary> Finished { get; init; } = Array.Empty<LlmSessionSummary>();
    public LlmSessionSummary? Running { get; init; }

    /// <summary>Warnings and critical alerts in the period, newest first.</summary>
    public IReadOnlyList<EventRecord> Alerts { get; init; } = Array.Empty<EventRecord>();
    public double PricePerKwh { get; init; }
    public string Currency { get; init; } = "$";

    public StatusReport Write(ScheduledUpdates include)
    {
        var fields = new List<MessageField>();
        if (include.Readings)
            fields.Add(new("Right now", DescribeNow()));
        if (include.Highs && (Core ?? Power) != null)
            fields.Add(new("Since the last update", DescribeHighs()));
        if (include.Sessions)
            fields.Add(new("LLM sessions", DescribeSessions()));
        if (include.Energy && Power != null)
            fields.Add(new("GPU energy", DescribeEnergy(Power.WattHours)));
        if (include.Alerts)
            fields.Add(new("Alerts", DescribeAlerts()));
        return new StatusReport($"RigWatch update · last {Duration((ToMs - FromMs) / 1000.0)}", DateTimeOffset.FromUnixTimeMilliseconds(ToMs), fields,
            Finished.Count > 0 || Running != null);
    }

    private string DescribeNow()
    {
        var parts = new List<string>();
        if (Get(SensorKeys.GpuTempCore) is { } core) parts.Add($"GPU {core:0} °C");
        if (Get(SensorKeys.GpuPower) is { } power) parts.Add($"{power:0} W");
        if (Get(SensorKeys.GpuLoadCore) is { } load) parts.Add($"{load:0}% load");
        foreach (var (name, key) in new[] { ("VRAM", SensorKeys.GpuVramUsed), ("RAM", SensorKeys.RamUsed) })
            if (Get(key) is { } used)
                parts.Add(SensorCapacity.For(key, Now) is { } capacity ? $"{name} {used:0.0} of {capacity.Nominal:0.#} GB" : $"{name} {used:0.0} GB");
        var text = parts.Count > 0 ? string.Join(" · ", parts) : "No readings yet";
        return text + (LoadedModels.Count > 0 ? $"\nLoaded: {DiscordWebhook.Escape(string.Join(", ", LoadedModels))}" : "\nNo model loaded");

        double? Get(string key) => Now.TryGetValue(key, out var v) ? v : null;
    }

    private string DescribeHighs()
    {
        var lines = new List<string>();
        if (Core != null) lines.Add($"GPU peaked at {Core.Max:0} °C, average {Core.Avg:0} °C");
        if (Memory != null) lines.Add($"GPU memory peaked at {Memory.Max:0} °C, average {Memory.Avg:0} °C");
        if (Power != null) lines.Add($"Power peaked at {Power.Max:0} W, average {Power.Avg:0} W");
        if (Vram != null) lines.Add($"VRAM peaked at {Vram.Max:0.0} GB");
        return string.Join('\n', lines);
    }

    private string DescribeSessions()
    {
        const int shown = 5;
        var lines = new List<string>();
        if (Finished.Count > 0)
        {
            var tokens = Finished.Sum(s => s.OutputTokens);
            lines.Add($"{Finished.Count} finished · {Duration(Finished.Sum(s => s.DurationSeconds))}{(tokens > 0 ? $" · {tokens:N0} tokens" : "")}");
        }
        if (Running != null)
            lines.Add("Running now: " + Line(Running));
        lines.AddRange(Finished.Take(shown).Select(s => "• " + Line(s)));
        if (Finished.Count > shown)
            lines.Add($"and {Finished.Count - shown} more");
        return lines.Count > 0 ? string.Join('\n', lines) : "No models ran";

        static string Line(LlmSessionSummary s) =>
            DiscordWebhook.Escape(s.Model != null ? $"{s.Process} · {s.Model}" : s.Process) + $": {Duration(s.DurationSeconds)}"
            + (s.OutputTokens > 0 ? $", {s.OutputTokens:N0} tokens at {s.AvgTokensPerSecond:0.#} tok/s" : "")
            + (s.PeakGpuCore is { } peak ? $", peak {peak:0} °C" : "");
    }

    private string DescribeEnergy(double totalWh)
    {
        var models = Finished.Sum(s => s.EnergyWh) + (Running?.EnergyWh ?? 0);
        return Energy(totalWh) + " in total" + (models > 0 ? $"\n{Energy(models)} by the sessions above" : "");

        string Energy(double wh)
        {
            var cost = wh / 1000 * PricePerKwh;
            var amount = wh >= 1000 ? $"{wh / 1000:0.00} kWh" : wh >= 100 ? $"{wh:0} Wh" : $"{wh:0.0} Wh";
            return amount + (PricePerKwh <= 0 ? "" : cost < 0.01 ? $" (less than {Currency}0.01)" : $" ({Currency}{cost:0.00})");
        }
    }

    private string DescribeAlerts()
    {
        const int shown = 4;
        if (Alerts.Count == 0)
            return "None";
        var critical = Alerts.Count(a => a.Severity == Severity.Critical);
        var warnings = Alerts.Count - critical;
        var counts = new[] { critical > 0 ? $"{critical} critical" : null, warnings > 0 ? $"{warnings} {(warnings == 1 ? "warning" : "warnings")}" : null };
        var lines = new List<string> { string.Join(", ", counts.Where(c => c != null)) };
        // Discord shows <t:…> in the reader's own time zone.
        lines.AddRange(Alerts.Take(shown).Select(a => $"• <t:{a.TimestampMs / 1000}:t> {DiscordWebhook.Escape(a.Message)}"));
        if (Alerts.Count > shown)
            lines.Add($"and {Alerts.Count - shown} more");
        return string.Join('\n', lines);
    }

    /// <summary>"45 s", "12 min", "4 h", "1 d 6 h".</summary>
    internal static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(Math.Max(0, seconds)));
        var parts = t.TotalMinutes < 1 ? new[] { (t.Seconds, "s") }
            : t.TotalHours < 1 ? new[] { (t.Minutes, "min"), (t.TotalMinutes < 10 ? t.Seconds : 0, "s") }
            : t.TotalDays < 1 ? new[] { (t.Hours, "h"), (t.Minutes, "min") }
            : new[] { (t.Days, "d"), (t.Hours, "h") };
        var text = string.Join(' ', parts.Where(p => p.Item1 > 0).Select(p => $"{p.Item1} {p.Item2}"));
        return text.Length > 0 ? text : "0 s";
    }
}
