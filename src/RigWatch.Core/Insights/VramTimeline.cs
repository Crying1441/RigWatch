using RigWatch.Core.Model;
using RigWatch.Core.Sampling;
using RigWatch.Core.Storage;

namespace RigWatch.Core.Insights;

public enum VramLayerKind { LlmApp, Program, Rest, NotRecorded }

/// <param name="Gb">One value per time step, 0 while it held nothing.</param>
public sealed record VramLayer(string Name, VramLayerKind Kind, double[] Gb)
{
    public double Peak => Gb.Length == 0 ? 0 : Gb.Max();
}

/// <summary>What was in VRAM over time, split by program.</summary>
/// <param name="Times">Middle of each step.</param>
/// <param name="Used">Total used, NaN while RigWatch wasn't running.</param>
/// <param name="Layers">Bottom to top: LLM apps, large programs, everything else.</param>
/// <param name="Programs">Every program on its own, including those folded into "everything else".</param>
public sealed record VramTimeline(long[] Times, double[] Used, IReadOnlyList<VramLayer> Layers, IReadOnlyList<VramLayer> Programs)
{
    /// <summary>Only programs that at some point held this much get a layer of their own.</summary>
    public const double OwnLayerGb = 1;
    public const int MaxOtherLayers = 3;

    /// <summary>LLM apps in the order they are stacked and colored.</summary>
    public static readonly string[] AppOrder =
        { Sessions.Harness.LmStudio, Sessions.Harness.Unsloth, Sessions.Harness.Strata, Sessions.Harness.Basalt, Sessions.Harness.Ollama, Sessions.Harness.LlamaCpp, Sessions.Harness.Jan };

    public static VramTimeline Load(RigWatchDb db, IEnumerable<SensorInfo> sensors, long fromMs, long toMs, int historySeconds)
    {
        var hours = (toMs - fromMs) / 3_600_000.0;
        var (tier, rowSeconds) = hours <= 48 ? (Tier.Fine, BucketAggregator.FineIntervalSeconds) : hours <= 90 * 24 ? (Tier.History, historySeconds) : (Tier.Long, 3600);
        var steps = (int)Math.Clamp((toMs - fromMs) / 1000 / rowSeconds, 1, 360);
        (double[] Sum, double[] Samples) Read(string key) => Spread(db.QueryBuckets(key, tier, fromMs - rowSeconds * 1000L, toMs), fromMs, toMs, steps);
        var own = sensors.Where(s => SensorKeys.IsVramByProgram(s.Key)).ToList();
        var used = Read(SensorKeys.GpuVramUsed);
        var programs = own.Select(s => (s.Name, IsLlm: s.Key.StartsWith(SensorKeys.GpuVramLlmApp, StringComparison.Ordinal), Read(s.Key).Sum)).ToList();
        return Build(fromMs, toMs, used.Sum, used.Samples, programs, db.FirstStored(own.Select(s => s.Key), tier));
    }

    /// <summary>Spreads stored rows over equal steps: the sum of all samples in each step, and how many there were.</summary>
    internal static (double[] Sum, double[] Samples) Spread(IEnumerable<BucketPoint> rows, long fromMs, long toMs, int steps)
    {
        var (sum, count) = (new double[steps], new double[steps]);
        var width = (toMs - fromMs) / (double)steps;
        foreach (var r in rows)
        {
            // A row can be longer than a step, so it counts for every step whose middle it covers.
            var first = Math.Max(0, (int)Math.Ceiling((r.StartMs - fromMs) / width - 0.5));
            var last = Math.Min(steps - 1, (int)Math.Ceiling((r.StartMs + r.IntervalSeconds * 1000.0 - fromMs) / width - 0.5) - 1);
            if (last < first && (r.StartMs + r.IntervalSeconds * 500.0 - fromMs) / width is var at and >= 0 && at < steps)
                first = last = (int)at;
            for (var i = first; i <= last; i++)
                (sum[i], count[i]) = (sum[i] + r.Avg * r.Samples, count[i] + r.Samples);
        }
        return (sum, count);
    }

    /// <param name="usedSum">Sum of all samples of the total, with <paramref name="samples"/> saying how many.</param>
    /// <param name="programs">The same sums by program. A program only has samples while it holds VRAM, so they are averaged over the total's.</param>
    /// <param name="splitFromMs">When programs were first recorded; before version 2.3 only the total was.</param>
    internal static VramTimeline Build(long fromMs, long toMs, double[] usedSum, double[] samples, IReadOnlyList<(string Name, bool IsLlm, double[] Sum)> programs, long? splitFromMs)
    {
        var steps = usedSum.Length;
        var width = (toMs - fromMs) / (double)steps;
        var times = Enumerable.Range(0, steps).Select(i => fromMs + (long)((i + 0.5) * width)).ToArray();
        var used = usedSum.Select((s, i) => samples[i] > 0 ? s / samples[i] : double.NaN).ToArray();
        // The step in which recording by program began counts as split.
        var split = times.Select(t => splitFromMs is { } from && t + width / 2 > from).ToArray();

        var clean = programs.Select(p => (p.Name, p.IsLlm, Gb: p.Sum.Select((s, i) => samples[i] > 0 ? s / samples[i] : 0).ToArray()))
            .Where(p => p.Gb.Any(v => v > 0)).ToList();
        // Windows counts memory that two programs share twice, so the parts can add up to a little more than the total.
        for (var i = 0; i < steps; i++)
            if (clean.Sum(p => p.Gb[i]) is var sum && sum > used[i])
                foreach (var p in clean)
                    p.Gb[i] *= used[i] / sum;

        var all = clean.Select(p => new VramLayer(p.Name, p.IsLlm ? VramLayerKind.LlmApp : VramLayerKind.Program, p.Gb)).OrderByDescending(p => p.Peak).ToList();
        var layers = all.Where(p => p.Kind == VramLayerKind.LlmApp)
            .OrderBy(p => Array.IndexOf(AppOrder, p.Name) is >= 0 and var at ? at : AppOrder.Length).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        layers.AddRange(all.Where(p => p.Kind == VramLayerKind.Program && p.Peak >= OwnLayerGb).Take(MaxOtherLayers));
        var rest = new double[steps];
        var unknown = new double[steps];
        for (var i = 0; i < steps; i++)
            if (!double.IsNaN(used[i]))
                (split[i] ? rest : unknown)[i] = Math.Max(0, used[i] - layers.Sum(l => l.Gb[i]));
        if (rest.Any(v => v > 0))
            layers.Add(new VramLayer("Windows and smaller programs", VramLayerKind.Rest, rest));
        if (unknown.Any(v => v > 0))
            layers.Add(new VramLayer("Not split by program yet", VramLayerKind.NotRecorded, unknown));
        return new VramTimeline(times, used, layers, all);
    }
}
