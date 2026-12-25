using RigWatch.Core.Model;
using RigWatch.Core.Query;
using RigWatch.Core.Storage;

namespace RigWatch.Core.Tests;

public class SeriesShaperTests
{
    private const long Min = 60_000;
    private static readonly RetentionPolicy Policy = new(7, 90, 730);

    [Theory]
    [InlineData(30, SeriesSource.Ring)]
    [InlineData(6 * 60, SeriesSource.Fine)]
    [InlineData(7 * 24 * 60, SeriesSource.History)]
    [InlineData(365 * 24 * 60, SeriesSource.Long)]
    public void Chooses_tier_from_visible_span(long spanMinutes, SeriesSource expected)
    {
        var now = 1000 * SeriesShaper.DayMs;
        var ringOldest = now - 60 * Min;
        Assert.Equal(expected, SeriesShaper.ChooseSource(now - spanMinutes * Min, now, now, ringOldest, Policy));
    }

    [Fact]
    public void Falls_back_to_coarser_tier_when_range_is_older_than_retention()
    {
        var now = 1000 * SeriesShaper.DayMs;
        var from = now - 10 * SeriesShaper.DayMs;
        Assert.Equal(SeriesSource.History, SeriesShaper.ChooseSource(from, from + SeriesShaper.DayMs, now, null, Policy));
        var older = now - 120 * SeriesShaper.DayMs;
        Assert.Equal(SeriesSource.Long, SeriesShaper.ChooseSource(older, older + 7 * SeriesShaper.DayMs, now, null, Policy));
    }

    [Fact]
    public void Ring_needs_buffer_to_cover_the_range()
    {
        var now = 1000 * SeriesShaper.DayMs;
        Assert.Equal(SeriesSource.Fine, SeriesShaper.ChooseSource(now - 30 * Min, now, now, now - 5 * Min, Policy));
    }

    [Fact]
    public void Thirty_second_spike_survives_downsampling_at_thirty_day_zoom()
    {
        // 30 days of 10-second buckets at 60 °C with a single 30-second spike to 95 °C.
        const long step = 10_000;
        var from = 0L;
        var to = 30 * SeriesShaper.DayMs;
        var n = (int)(to / step);
        var buckets = new List<BucketPoint>(n);
        var spikeAt = n / 2;
        for (var i = 0; i < n; i++)
        {
            var hot = i >= spikeAt && i < spikeAt + 3;
            buckets.Add(new BucketPoint(i * step, 10, hot ? 70 : 59, hot ? 90 : 60, hot ? 95 : 61));
        }

        var shaped = SeriesShaper.Downsample(SeriesShaper.FromBuckets(buckets), from, to, 2000);

        Assert.True(shaped.Count <= 2001);
        Assert.Equal(95, shaped.Max.Max());
        Assert.Equal(59, shaped.Min.Min());
    }

    [Fact]
    public void Gaps_are_marked_with_nan()
    {
        var p = new SeriesPoints(new long[] { 0, 1000, 2000, 60_000, 61_000 }, new double[5], new double[] { 1, 2, 3, 4, 5 }, new double[5]);
        var g = SeriesShaper.InsertGaps(p, 5_000);
        Assert.Equal(6, g.Count);
        Assert.True(double.IsNaN(g.Avg[3]));
    }

    [Fact]
    public void Append_only_adds_newer_points()
    {
        var head = SeriesShaper.FromRaw(new long[] { 0, 10 }, new double[] { 1, 2 });
        var tail = SeriesShaper.FromRaw(new long[] { 5, 10, 15, 20 }, new double[] { 9, 9, 3, 4 });
        var merged = SeriesShaper.Append(head, tail);
        Assert.Equal(new long[] { 0, 10, 15, 20 }, merged.Times);
    }

    [Fact]
    public void Moving_average_resets_at_gaps()
    {
        var r = SeriesShaper.MovingAverage(new[] { 1.0, 3.0, double.NaN, 10.0 }, 3);
        Assert.Equal(2.0, r[1]);
        Assert.True(double.IsNaN(r[2]));
        Assert.Equal(10.0, r[3]);
    }
}
