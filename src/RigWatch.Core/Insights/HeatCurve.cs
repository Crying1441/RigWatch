namespace RigWatch.Core.Insights;

/// <summary>Averages over the same few minutes. <c>FanMin</c> is null on cards that don't report a fan.</summary>
public readonly record struct HeatRow(long StartMs, int Seconds, double Watts, double Celsius, double? FanMin);

public readonly record struct HeatPoint(double Watts, double Celsius, double Minutes);

public sealed record HeatSeries(DateOnly From, string Label, IReadOnlyList<HeatPoint> Points);

/// <summary>GPU temperature against power, one line per month. When the line climbs, the cooler is doing a worse job.</summary>
public static class HeatCurve
{
    public const int BinWatts = 25;

    /// <summary>A point needs this much time behind it.</summary>
    public const int MinSeconds = 15 * 60;

    /// <summary>Months (or quarters) in order, oldest first.</summary>
    public static IReadOnlyList<HeatSeries> Build(IEnumerable<HeatRow> rows, bool byQuarter, Func<long, DateTime>? toLocal = null)
    {
        toLocal ??= ms => Model.TimeUtil.ToLocal(ms);
        return rows
            // Most cards stop their fans when idle and simply let the chip warm up, which says nothing about cooling.
            .Where(r => r.FanMin is null or > 0)
            .GroupBy(r => toLocal(r.StartMs) is var t ? new DateOnly(t.Year, byQuarter ? (t.Month - 1) / 3 * 3 + 1 : t.Month, 1) : default)
            .OrderBy(g => g.Key)
            .Select(g => new HeatSeries(g.Key, byQuarter ? $"Q{(g.Key.Month - 1) / 3 + 1} {g.Key.Year}" : g.Key.ToString("MMM yyyy"),
                g.GroupBy(r => (int)(r.Watts / BinWatts)).Where(b => b.Sum(r => r.Seconds) >= MinSeconds)
                    .Select(b => new HeatPoint(Stats.Median(b.Select(r => r.Watts)), Stats.Median(b.Select(r => r.Celsius)), b.Sum(r => r.Seconds) / 60.0))
                    .OrderBy(p => p.Watts).ToList()))
            .Where(s => s.Points.Count >= 2).ToList();
    }

    /// <summary>
    /// How much hotter <paramref name="after"/> ran than <paramref name="before"/> at the same power, over the range both
    /// cover. Null when they hardly overlap.
    /// </summary>
    public static double? Change(HeatSeries before, HeatSeries after)
    {
        var from = Math.Max(before.Points[0].Watts, after.Points[0].Watts);
        var to = Math.Min(before.Points[^1].Watts, after.Points[^1].Watts);
        if (to - from < BinWatts)
            return null;
        return Enumerable.Range(0, 21).Average(i => At(after, from + (to - from) * i / 20) - At(before, from + (to - from) * i / 20));
    }

    /// <summary>The line's temperature at a power, which must be within its range.</summary>
    public static double At(HeatSeries s, double watts)
    {
        var i = 1;
        while (i < s.Points.Count - 1 && s.Points[i].Watts < watts)
            i++;
        var (a, b) = (s.Points[i - 1], s.Points[i]);
        return b.Watts <= a.Watts ? a.Celsius : a.Celsius + (b.Celsius - a.Celsius) * Math.Clamp((watts - a.Watts) / (b.Watts - a.Watts), 0, 1);
    }
}
