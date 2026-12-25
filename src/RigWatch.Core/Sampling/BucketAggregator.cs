namespace RigWatch.Core.Sampling;

public enum Tier
{
    Fine = 0,
    History = 1,
    Long = 2,
}

/// <summary>One aggregated row: min/avg/max of a sensor over a time bucket.</summary>
public sealed record BucketRow(string Key, Tier Tier, long StartMs, int IntervalSeconds, double Min, double Avg, double Max, int Samples);

/// <summary>
/// Turns raw samples into min/avg/max buckets for each tier. Buckets are aligned to the interval, and a
/// completed bucket is emitted as soon as a sample arrives past its end (or on <see cref="FlushAll"/>).
/// </summary>
public sealed class BucketAggregator
{
    public const int FineIntervalSeconds = 10;
    public const int LongIntervalSeconds = 3600;

    private readonly TierState[] _tiers;

    public BucketAggregator(int historyIntervalSeconds)
    {
        _tiers = new[]
        {
            new TierState(Tier.Fine, FineIntervalSeconds),
            new TierState(Tier.History, Math.Max(10, historyIntervalSeconds)),
            new TierState(Tier.Long, LongIntervalSeconds),
        };
    }

    public int HistoryIntervalSeconds => _tiers[(int)Tier.History].IntervalSeconds;

    /// <summary>Changes the history interval. The open bucket is closed early and only new rows use the new interval.</summary>
    public IReadOnlyList<BucketRow> SetHistoryInterval(int seconds)
    {
        seconds = Math.Max(10, seconds);
        var tier = _tiers[(int)Tier.History];
        if (tier.IntervalSeconds == seconds)
            return Array.Empty<BucketRow>();
        var flushed = tier.Flush();
        _tiers[(int)Tier.History] = new TierState(Tier.History, seconds);
        return flushed;
    }

    public IReadOnlyList<BucketRow> Add(long timestampMs, IReadOnlyDictionary<string, double> values)
    {
        List<BucketRow>? completed = null;
        foreach (var tier in _tiers)
        {
            var rows = tier.Add(timestampMs, values);
            if (rows.Count > 0)
                (completed ??= new List<BucketRow>()).AddRange(rows);
        }
        return completed ?? (IReadOnlyList<BucketRow>)Array.Empty<BucketRow>();
    }

    /// <summary>Emits every open bucket, e.g. on exit. Storage merges these with later rows for the same bucket.</summary>
    public IReadOnlyList<BucketRow> FlushAll() => _tiers.SelectMany(t => t.Flush()).ToList();

    private sealed class TierState
    {
        private readonly Dictionary<string, Accumulator> _acc = new();
        private long _bucketStartMs = long.MinValue;

        public TierState(Tier tier, int intervalSeconds)
        {
            Tier = tier;
            IntervalSeconds = intervalSeconds;
        }

        public Tier Tier { get; }
        public int IntervalSeconds { get; }
        private long IntervalMs => IntervalSeconds * 1000L;

        public IReadOnlyList<BucketRow> Add(long ts, IReadOnlyDictionary<string, double> values)
        {
            var start = ts - Mod(ts, IntervalMs);
            IReadOnlyList<BucketRow> flushed = Array.Empty<BucketRow>();
            if (start != _bucketStartMs)
            {
                flushed = Flush();
                _bucketStartMs = start;
            }

            foreach (var (key, v) in values)
            {
                if (double.IsNaN(v))
                    continue;
                if (!_acc.TryGetValue(key, out var a))
                    _acc[key] = a = new Accumulator();
                a.Add(v);
            }
            return flushed;
        }

        public IReadOnlyList<BucketRow> Flush()
        {
            if (_acc.Count == 0)
                return Array.Empty<BucketRow>();
            var rows = _acc
                .Where(kv => kv.Value.Count > 0)
                .Select(kv => new BucketRow(kv.Key, Tier, _bucketStartMs, IntervalSeconds,
                    kv.Value.Min, kv.Value.Sum / kv.Value.Count, kv.Value.Max, kv.Value.Count))
                .ToList();
            _acc.Clear();
            return rows;
        }

        private static long Mod(long a, long m) => ((a % m) + m) % m;
    }

    private sealed class Accumulator
    {
        public double Min = double.MaxValue;
        public double Max = double.MinValue;
        public double Sum;
        public int Count;

        public void Add(double v)
        {
            if (v < Min) Min = v;
            if (v > Max) Max = v;
            Sum += v;
            Count++;
        }
    }
}
