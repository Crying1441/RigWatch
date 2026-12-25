using RigWatch.Core.Model;
using RigWatch.Core.Sampling;
using RigWatch.Core.Storage;

namespace RigWatch.Core.Query;

/// <summary>Chart-ready series: parallel arrays in Unix ms. A NaN row marks a gap (the app was closed).</summary>
public sealed class SeriesPoints
{
    public static readonly SeriesPoints Empty = new(Array.Empty<long>(), Array.Empty<double>(), Array.Empty<double>(), Array.Empty<double>());

    public SeriesPoints(long[] times, double[] min, double[] avg, double[] max)
    {
        Times = times;
        Min = min;
        Avg = avg;
        Max = max;
    }

    public long[] Times { get; }
    public double[] Min { get; }
    public double[] Avg { get; }
    public double[] Max { get; }
    public int Count => Times.Length;
}

/// <summary>Which stored resolution to read for a visible range.</summary>
public enum SeriesSource
{
    Ring,
    Fine,
    History,
    Long,
}

public static class SeriesShaper
{
    public const long HourMs = 3600_000;
    public const long DayMs = 24 * HourMs;

    /// <summary>
    /// Picks the source for a visible range: the in-memory ring for up to an hour, the 10-second tier up to
    /// about two days, the history tier up to about 90 days, and hourly rollups beyond. Falls back to a
    /// coarser tier when the range starts before a tier's retention.
    /// </summary>
    public static SeriesSource ChooseSource(long fromMs, long toMs, long nowMs, long? ringOldestMs, RetentionPolicy policy)
    {
        var span = toMs - fromMs;
        if (span <= HourMs && ringOldestMs is { } oldest && fromMs >= oldest)
            return SeriesSource.Ring;

        var source = span <= 2 * DayMs ? SeriesSource.Fine : span <= 90 * DayMs ? SeriesSource.History : SeriesSource.Long;
        if (source == SeriesSource.Fine && fromMs < nowMs - policy.FineDays * DayMs)
            source = SeriesSource.History;
        if (source == SeriesSource.History && fromMs < nowMs - policy.HistoryDays * DayMs)
            source = SeriesSource.Long;
        return source;
    }

    public static Tier ToTier(SeriesSource source) => source switch
    {
        SeriesSource.Fine => Tier.Fine,
        SeriesSource.History => Tier.History,
        _ => Tier.Long,
    };

    public static SeriesPoints FromBuckets(IReadOnlyList<BucketPoint> buckets)
    {
        var n = buckets.Count;
        var t = new long[n];
        var mn = new double[n];
        var av = new double[n];
        var mx = new double[n];
        for (var i = 0; i < n; i++)
        {
            // Plot each bucket at its midpoint so buckets of different sizes line up in time.
            t[i] = buckets[i].StartMs + buckets[i].IntervalSeconds * 500L;
            mn[i] = buckets[i].Min;
            av[i] = buckets[i].Avg;
            mx[i] = buckets[i].Max;
        }
        return new SeriesPoints(t, mn, av, mx);
    }

    public static SeriesPoints FromRaw(long[] times, double[] values)
    {
        var keep = new List<int>(times.Length);
        for (var i = 0; i < times.Length; i++)
            if (!double.IsNaN(values[i]))
                keep.Add(i);
        var t = keep.Select(i => times[i]).ToArray();
        var v = keep.Select(i => values[i]).ToArray();
        return new SeriesPoints(t, v, (double[])v.Clone(), (double[])v.Clone());
    }

    /// <summary>Appends points strictly after the last point of <paramref name="head"/>.</summary>
    public static SeriesPoints Append(SeriesPoints head, SeriesPoints tail)
    {
        var last = head.Count > 0 ? head.Times[^1] : long.MinValue;
        var start = Array.FindIndex(tail.Times, t => t > last);
        if (start < 0)
            return head;
        return new SeriesPoints(
            head.Times.Concat(tail.Times[start..]).ToArray(),
            head.Min.Concat(tail.Min[start..]).ToArray(),
            head.Avg.Concat(tail.Avg[start..]).ToArray(),
            head.Max.Concat(tail.Max[start..]).ToArray());
    }

    /// <summary>
    /// Reduces to at most <paramref name="maxPoints"/> time bins across [from, to]. Each bin keeps the lowest
    /// min, the highest max and the mean of averages, so short spikes stay visible at any zoom level.
    /// </summary>
    public static SeriesPoints Downsample(SeriesPoints p, long fromMs, long toMs, int maxPoints)
    {
        if (p.Count <= maxPoints || toMs <= fromMs || maxPoints < 2)
            return p;

        var binMs = Math.Max(1, (toMs - fromMs) / maxPoints);
        var t = new List<long>(maxPoints + 2);
        var mn = new List<double>(maxPoints + 2);
        var av = new List<double>(maxPoints + 2);
        var mx = new List<double>(maxPoints + 2);

        var i = 0;
        while (i < p.Count)
        {
            var bin = FloorDiv(p.Times[i] - fromMs, binMs);
            double lo = double.MaxValue, hi = double.MinValue, sum = 0;
            long tSum = 0;
            var n = 0;
            while (i < p.Count && FloorDiv(p.Times[i] - fromMs, binMs) == bin)
            {
                if (!double.IsNaN(p.Avg[i]))
                {
                    lo = Math.Min(lo, p.Min[i]);
                    hi = Math.Max(hi, p.Max[i]);
                    sum += p.Avg[i];
                    tSum += p.Times[i] - fromMs;
                    n++;
                }
                i++;
            }
            if (n == 0)
                continue;
            t.Add(fromMs + tSum / n);
            mn.Add(lo);
            av.Add(sum / n);
            mx.Add(hi);
        }
        return new SeriesPoints(t.ToArray(), mn.ToArray(), av.ToArray(), mx.ToArray());
    }

    /// <summary>Inserts a NaN row wherever consecutive points are further apart than <paramref name="maxGapMs"/>.</summary>
    public static SeriesPoints InsertGaps(SeriesPoints p, long maxGapMs)
    {
        if (p.Count < 2)
            return p;
        var t = new List<long>(p.Count + 8);
        var mn = new List<double>(p.Count + 8);
        var av = new List<double>(p.Count + 8);
        var mx = new List<double>(p.Count + 8);
        for (var i = 0; i < p.Count; i++)
        {
            if (i > 0 && p.Times[i] - p.Times[i - 1] > maxGapMs)
            {
                t.Add((p.Times[i] + p.Times[i - 1]) / 2);
                mn.Add(double.NaN);
                av.Add(double.NaN);
                mx.Add(double.NaN);
            }
            t.Add(p.Times[i]);
            mn.Add(p.Min[i]);
            av.Add(p.Avg[i]);
            mx.Add(p.Max[i]);
        }
        return new SeriesPoints(t.ToArray(), mn.ToArray(), av.ToArray(), mx.ToArray());
    }

    /// <summary>Display-only moving average of the avg line; NaN gaps reset the window.</summary>
    public static double[] MovingAverage(double[] values, int window)
    {
        var result = new double[values.Length];
        var queue = new Queue<double>();
        double sum = 0;
        for (var i = 0; i < values.Length; i++)
        {
            var v = values[i];
            if (double.IsNaN(v))
            {
                queue.Clear();
                sum = 0;
                result[i] = double.NaN;
                continue;
            }
            queue.Enqueue(v);
            sum += v;
            if (queue.Count > window)
                sum -= queue.Dequeue();
            result[i] = sum / queue.Count;
        }
        return result;
    }

    private static long FloorDiv(long a, long b) => a >= 0 ? a / b : (a - b + 1) / b;
}
