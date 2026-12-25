namespace RigWatch.Core.Insights;

/// <summary>One finished reply. <c>ContextTokens</c> is the whole conversation when it ended: everything read plus the reply.</summary>
public sealed record ReplyRow(long TimestampMs, string Runtime, string ModelId, int OutputTokens, double TokensPerSecond, int ContextTokens);

/// <param name="Context">Tokens in the conversation, halfway through writing the reply.</param>
public sealed record ContextPoint(double Context, double TokensPerSecond, long TimestampMs, int OutputTokens);

/// <param name="Replies">How many replies the median is taken from.</param>
public sealed record ContextStep(double Context, double TokensPerSecond, int Replies);

/// <param name="Order">0 for the first model ever seen, 1 for the next, …; gives a model the same color for good.</param>
public sealed record ContextSeries(string Runtime, string ModelId, int Order, IReadOnlyList<ContextPoint> Replies, IReadOnlyList<ContextStep> Steps)
{
    /// <summary>Share of the short-conversation speed that is left at the longest one, or null when the range is too small to say.</summary>
    public double? SpeedKept => Steps.Count >= 2 && Steps[^1].Context >= Steps[0].Context * 4 && Steps[0].TokensPerSecond > 0
        ? Steps[^1].TokensPerSecond / Steps[0].TokensPerSecond : null;
}

/// <summary>How a model slows down as the conversation grows.</summary>
public static class SpeedByContext
{
    /// <summary>The speed of a few words says more about timing noise than about the model.</summary>
    public const int MinOutputTokens = 20;

    /// <summary>Most used models first.</summary>
    public static IReadOnlyList<ContextSeries> Build(IEnumerable<ReplyRow> replies)
    {
        var groups = replies.Where(r => r.OutputTokens >= MinOutputTokens && r.ContextTokens >= r.OutputTokens && r.TokensPerSecond > 0)
            .GroupBy(r => (r.Runtime, r.ModelId)).OrderBy(g => g.Min(r => r.TimestampMs)).ToList();
        return groups.Select((g, order) =>
        {
            var points = g.Select(r => new ContextPoint(Math.Max(1, r.ContextTokens - r.OutputTokens / 2.0), r.TokensPerSecond, r.TimestampMs, r.OutputTokens))
                .OrderBy(p => p.Context).ToList();
            // Each step is a doubling: 1k to 2k, 2k to 4k and so on.
            var steps = points.GroupBy(p => (int)Math.Floor(Math.Log2(p.Context)))
                .Select(b => new ContextStep(Stats.Median(b.Select(p => p.Context)), Stats.Median(b.Select(p => p.TokensPerSecond)), b.Count()))
                .OrderBy(s => s.Context).ToList();
            return new ContextSeries(g.Key.Runtime, g.Key.ModelId, order, points, steps);
        }).OrderByDescending(s => s.Replies.Count).ToList();
    }
}

internal static class Stats
{
    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count == 0 ? double.NaN : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
    }
}
