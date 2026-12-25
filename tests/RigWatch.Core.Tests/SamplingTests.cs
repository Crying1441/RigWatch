using RigWatch.Core.Sampling;

namespace RigWatch.Core.Tests;

public class SamplingTests
{
    private static Dictionary<string, double> V(double v) => new() { ["t"] = v };

    [Fact]
    public void Aggregator_computes_min_avg_max_and_emits_on_rollover()
    {
        var agg = new BucketAggregator(historyIntervalSeconds: 60);
        Assert.Empty(agg.Add(0, V(40)));
        Assert.Empty(agg.Add(4_000, V(50)));
        Assert.Empty(agg.Add(9_000, V(60)));

        var rows = agg.Add(10_000, V(70));
        var fine = Assert.Single(rows, r => r.Tier == Tier.Fine);
        Assert.Equal(0, fine.StartMs);
        Assert.Equal(40, fine.Min);
        Assert.Equal(50, fine.Avg, 6);
        Assert.Equal(60, fine.Max);
        Assert.Equal(3, fine.Samples);
        Assert.DoesNotContain(rows, r => r.Tier == Tier.History);
    }

    [Fact]
    public void Aggregator_aligns_history_buckets_to_interval()
    {
        var agg = new BucketAggregator(historyIntervalSeconds: 300);
        agg.Add(290_000, V(1));
        var rows = agg.Add(300_000, V(2));
        var history = Assert.Single(rows, r => r.Tier == Tier.History);
        Assert.Equal(0, history.StartMs);
        Assert.Equal(300, history.IntervalSeconds);
    }

    [Fact]
    public void Changing_history_interval_flushes_open_bucket_and_uses_new_size()
    {
        var agg = new BucketAggregator(historyIntervalSeconds: 300);
        agg.Add(10_000, V(5));
        var flushed = agg.SetHistoryInterval(480);
        var row = Assert.Single(flushed);
        Assert.Equal(Tier.History, row.Tier);
        Assert.Equal(300, row.IntervalSeconds);

        agg.Add(20_000, V(6));
        var later = agg.Add(480_000, V(7));
        Assert.Equal(480, Assert.Single(later, r => r.Tier == Tier.History).IntervalSeconds);
    }

    [Fact]
    public void FlushAll_emits_every_tier()
    {
        var agg = new BucketAggregator(60);
        agg.Add(1_000, V(3));
        var rows = agg.FlushAll();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal(3, r.Avg));
    }

    [Fact]
    public void Aggregator_ignores_nan()
    {
        var agg = new BucketAggregator(60);
        agg.Add(0, V(double.NaN));
        agg.Add(1_000, V(10));
        var fine = agg.FlushAll().Single(r => r.Tier == Tier.Fine);
        Assert.Equal(1, fine.Samples);
    }

    [Fact]
    public void RingBuffer_wraps_and_returns_oldest_first()
    {
        var ring = new RingBuffer(3);
        for (var i = 0; i < 5; i++)
            ring.Add(i * 1000, V(i));
        var (times, values) = ring.Snapshot("t", 0);
        Assert.Equal(new long[] { 2000, 3000, 4000 }, times);
        Assert.Equal(new double[] { 2, 3, 4 }, values);
        Assert.Equal(4, ring.Latest("t"));
        Assert.Equal(2000, ring.OldestTimestamp);
    }

    [Fact]
    public void RingBuffer_marks_missing_keys_as_nan()
    {
        var ring = new RingBuffer(4);
        ring.Add(0, new Dictionary<string, double> { ["a"] = 1, ["b"] = 2 });
        ring.Add(1000, new Dictionary<string, double> { ["a"] = 3 });
        var (_, b) = ring.Snapshot("b", 0);
        Assert.Equal(2, b[0]);
        Assert.True(double.IsNaN(b[1]));
        Assert.Null(ring.Latest("b"));
    }
}
