using RigWatch.Core;
using RigWatch.Core.Model;
using RigWatch.Core.Query;
using RigWatch.Core.Sampling;
using RigWatch.Core.Settings;

namespace RigWatch.App.Charts;

public sealed record LoadedSeries(string Key, SeriesPoints Points, SeriesSource Source);

/// <summary>
/// Loads chart data at the right resolution for the visible range. Database reads are split into
/// aligned chunks and cached, so panning back and forth reuses data instead of re-querying.
/// Thread-safe; called from background tasks.
/// </summary>
public sealed class SeriesLoader
{
    private const int MaxCachedChunks = 800;
    private readonly MonitorService _monitor;
    private readonly Func<AppSettings> _settings;
    private readonly object _lock = new();
    private readonly Dictionary<(string Key, Tier Tier, long Index), LinkedListNode<CacheEntry>> _cache = new();
    private readonly LinkedList<CacheEntry> _lru = new();

    public SeriesLoader(MonitorService monitor, Func<AppSettings> settings)
    {
        _monitor = monitor;
        _settings = settings;
    }

    public LoadedSeries Load(string key, long fromMs, long toMs, int maxPoints) =>
        LoadForView(key, fromMs, toMs, fromMs, toMs, maxPoints);

    /// <summary>
    /// Loads [fromMs, toMs] (the view plus prefetch margins) at the resolution chosen for the visible
    /// range [viewFromMs, viewToMs].
    /// </summary>
    public LoadedSeries LoadForView(string key, long fromMs, long toMs, long viewFromMs, long viewToMs, int maxPoints)
    {
        var now = TimeUtil.NowMs();
        var settings = _settings();
        var source = SeriesShaper.ChooseSource(viewFromMs, viewToMs, now, _monitor.Ring.OldestTimestamp, settings.Retention);

        SeriesPoints points;
        long expectedSpacing;
        if (source == SeriesSource.Ring)
        {
            var (t, v) = _monitor.Ring.Snapshot(key, fromMs, toMs);
            points = SeriesShaper.FromRaw(t, v);
            // The ring starts with 10 s buckets backfilled from the database after a restart.
            expectedSpacing = Math.Max(settings.PollSeconds, BucketAggregator.FineIntervalSeconds) * 1000L;
        }
        else
        {
            var tier = SeriesShaper.ToTier(source);
            var buckets = ReadBuckets(key, tier, fromMs, toMs, now);
            points = SeriesShaper.FromBuckets(buckets);
            expectedSpacing = buckets.Count > 0 ? buckets.Max(b => b.IntervalSeconds) * 1000L : IntervalMs(tier, settings);

            // The newest bucket is still open in memory; fill the tail from the ring so live views stay current.
            if (toMs >= now - expectedSpacing * 2)
            {
                var tailFrom = buckets.Count > 0 ? buckets[^1].StartMs + buckets[^1].IntervalSeconds * 1000L : fromMs;
                var (t, v) = _monitor.Ring.Snapshot(key, Math.Max(tailFrom, fromMs), toMs);
                points = SeriesShaper.Append(points, SeriesShaper.FromRaw(t, v));
            }
        }

        var binMs = Math.Max(1, (toMs - fromMs) / Math.Max(2, maxPoints));
        points = SeriesShaper.Downsample(points, fromMs, toMs, maxPoints);
        points = SeriesShaper.InsertGaps(points, Math.Max(expectedSpacing * 3, binMs * 3));
        return new LoadedSeries(key, points, source);
    }

    private static long IntervalMs(Tier tier, AppSettings settings) => tier switch
    {
        Tier.Fine => BucketAggregator.FineIntervalSeconds * 1000L,
        Tier.History => settings.HistoryIntervalMinutes * 60_000L,
        _ => BucketAggregator.LongIntervalSeconds * 1000L,
    };

    private static long ChunkMs(Tier tier) => tier switch
    {
        Tier.Fine => 6 * SeriesShaper.HourMs,
        Tier.History => 7 * SeriesShaper.DayMs,
        _ => 180 * SeriesShaper.DayMs,
    };

    private List<BucketPoint> ReadBuckets(string key, Tier tier, long fromMs, long toMs, long nowMs)
    {
        var chunk = ChunkMs(tier);
        var result = new List<BucketPoint>();
        for (var idx = FloorDiv(fromMs, chunk); idx <= FloorDiv(toMs, chunk); idx++)
        {
            var chunkFrom = idx * chunk;
            var chunkTo = chunkFrom + chunk - 1;
            var data = GetChunk(key, tier, idx, chunkFrom, chunkTo, nowMs);
            foreach (var b in data)
                if (b.StartMs >= fromMs - chunk && b.StartMs <= toMs)
                    result.Add(b);
        }
        result.RemoveAll(b => b.StartMs + b.IntervalSeconds * 1000L < fromMs);
        return result;
    }

    private IReadOnlyList<BucketPoint> GetChunk(string key, Tier tier, long idx, long fromMs, long toMs, long nowMs)
    {
        var cacheKey = (key, tier, idx);
        lock (_lock)
        {
            if (_cache.TryGetValue(cacheKey, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                return node.Value.Data;
            }
        }

        var data = _monitor.Db.QueryBuckets(key, tier, fromMs, toMs);

        // Chunks that may still receive rows are never cached.
        var settled = toMs < nowMs - 2 * SeriesShaper.HourMs;
        if (settled)
        {
            lock (_lock)
            {
                if (!_cache.ContainsKey(cacheKey))
                {
                    _cache[cacheKey] = _lru.AddFirst(new CacheEntry(cacheKey, data));
                    while (_lru.Count > MaxCachedChunks)
                    {
                        var last = _lru.Last!;
                        _lru.RemoveLast();
                        _cache.Remove(last.Value.Id);
                    }
                }
            }
        }
        return data;
    }

    public (IReadOnlyList<EventRecord> Events, IReadOnlyList<LlmSessionRecord> Sessions) LoadOverlays(long fromMs, long toMs)
    {
        var events = _monitor.Db.QueryEvents(fromMs, toMs, Severity.Info, limit: 400)
            .Where(e => e.Severity >= Severity.Warning || e.Kind is EventKinds.Throttle or EventKinds.Trend)
            .ToList();
        var sessions = _monitor.Db.QuerySessions(fromMs, toMs);
        return (events, sessions);
    }

    public long EarliestMs()
    {
        var db = _monitor.Db.EarliestTimestamp();
        var ring = _monitor.Ring.OldestTimestamp;
        return new[] { db, ring }.Where(v => v != null).Select(v => v!.Value).DefaultIfEmpty(TimeUtil.NowMs() - SeriesShaper.HourMs).Min();
    }

    public void Invalidate()
    {
        lock (_lock)
        {
            _cache.Clear();
            _lru.Clear();
        }
    }

    private static long FloorDiv(long a, long b) => a >= 0 ? a / b : (a - b + 1) / b;

    private sealed record CacheEntry((string Key, Tier Tier, long Index) Id, IReadOnlyList<BucketPoint> Data);
}
