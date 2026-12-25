using RigWatch.Core.Model;
using RigWatch.Core.Sampling;
using RigWatch.Core.Settings;
using RigWatch.Core.Storage;

namespace RigWatch.Core.Tests;

public sealed class StorageTests : IDisposable
{
    private const long Day = 24L * 3600 * 1000;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rigwatch-tests-" + Guid.NewGuid().ToString("N"));
    private readonly RigWatchDb _db;

    public StorageTests()
    {
        _db = new RigWatchDb(Path.Combine(_dir, "test.db"));
        _db.EnsureSensors(new[] { new SensorInfo("t", "Temp", "°C", "hw", SensorCategory.Temperature) });
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Writing_same_bucket_twice_merges_instead_of_replacing()
    {
        _db.WriteBuckets(new[] { new BucketRow("t", Tier.History, 0, 300, 40, 50, 60, 10) });
        _db.WriteBuckets(new[] { new BucketRow("t", Tier.History, 0, 300, 30, 80, 90, 30) });

        var p = Assert.Single(_db.QueryBuckets("t", Tier.History, 0, 1000));
        Assert.Equal(30, p.Min);
        Assert.Equal(90, p.Max);
        Assert.Equal((50 * 10 + 80 * 30) / 40.0, p.Avg, 6);
    }

    [Fact]
    public void Query_filters_by_tier_and_range()
    {
        _db.WriteBuckets(new[]
        {
            new BucketRow("t", Tier.Fine, 0, 10, 1, 1, 1, 1),
            new BucketRow("t", Tier.Fine, 10_000, 10, 2, 2, 2, 1),
            new BucketRow("t", Tier.Fine, 20_000, 10, 3, 3, 3, 1),
            new BucketRow("t", Tier.History, 0, 300, 9, 9, 9, 1),
        });
        var points = _db.QueryBuckets("t", Tier.Fine, 10_000, 20_000);
        Assert.Equal(new[] { 2.0, 3.0 }, points.Select(p => p.Avg));
        Assert.Empty(_db.QueryBuckets("unknown", Tier.Fine, 0, long.MaxValue));
    }

    [Fact]
    public void Retention_rolls_up_expiring_history_into_hours_then_deletes()
    {
        var now = 200 * Day;
        var old = now - 100 * Day;
        var hour = old - old % 3_600_000;
        _db.WriteBuckets(new[]
        {
            new BucketRow("t", Tier.History, hour, 300, 40, 50, 60, 100),
            new BucketRow("t", Tier.History, hour + 300_000, 300, 45, 70, 90, 300),
            new BucketRow("t", Tier.Fine, now - 8 * Day, 10, 1, 1, 1, 1),
            new BucketRow("t", Tier.Fine, now - 1 * Day, 10, 1, 1, 1, 1),
            new BucketRow("t", Tier.Long, now - 800 * Day, 3600, 1, 1, 1, 1),
        });

        var result = Retention.Apply(_db, new RetentionPolicy(7, 90, 730), now);

        Assert.Equal(1, result.RolledUp);
        Assert.Equal(1, result.FineDeleted);
        Assert.Equal(2, result.HistoryDeleted);
        Assert.Equal(1, result.LongDeleted);
        var hourly = Assert.Single(_db.QueryBuckets("t", Tier.Long, 0, long.MaxValue));
        Assert.Equal(hour, hourly.StartMs);
        Assert.Equal(40, hourly.Min);
        Assert.Equal(90, hourly.Max);
        Assert.Equal((50 * 100 + 70 * 300) / 400.0, hourly.Avg, 6);
        Assert.Single(_db.QueryBuckets("t", Tier.Fine, 0, long.MaxValue));
    }

    [Fact]
    public void Retention_keeps_existing_live_hourly_rows()
    {
        var now = 200 * Day;
        var hour = (now - 100 * Day) / 3_600_000 * 3_600_000;
        _db.WriteBuckets(new[]
        {
            new BucketRow("t", Tier.Long, hour, 3600, 10, 20, 30, 360),
            new BucketRow("t", Tier.History, hour, 300, 99, 99, 99, 30),
        });
        var result = Retention.Apply(_db, new RetentionPolicy(7, 90, 730), now);
        Assert.Equal(0, result.RolledUp);
        Assert.Equal(20, Assert.Single(_db.QueryBuckets("t", Tier.Long, 0, long.MaxValue)).Avg);
    }

    [Fact]
    public void Events_and_sessions_round_trip()
    {
        var id = _db.AddEvent(new EventRecord(0, 5_000, EventKinds.Throttle, Severity.Warning, "t", 88, "hot"));
        var e = Assert.Single(_db.QueryEvents(0, 10_000, Severity.Warning));
        Assert.Equal(id, e.Id);
        Assert.Empty(_db.QueryEvents(0, 10_000, Severity.Critical));

        var sid = _db.InsertSession("ollama", 1_000, new LlmSessionSummary { Process = "ollama", StartMs = 1_000, EndMs = 9_000 });
        Assert.Equal(1, _db.CloseOrphanedSessions());
        var s = Assert.Single(_db.QuerySessions(0, 20_000));
        Assert.Equal(sid, s.Id);
        Assert.Equal(9_000, s.EndMs);
    }

    [Fact]
    public void Settings_round_trip_and_normalize()
    {
        var path = Path.Combine(_dir, "settings.json");
        var settings = new AppSettings { PollSeconds = 9, HistoryIntervalMinutes = 8, DrawWithGpu = true };
        settings.AlertRules.RemoveAll(r => r.Id == "vram-full");
        SettingsStore.Save(settings, path);

        var loaded = SettingsStore.Load(path);
        Assert.Equal(5, loaded.PollSeconds);
        Assert.Equal(8, loaded.HistoryIntervalMinutes);
        Assert.True(loaded.DrawWithGpu);
        Assert.Contains(loaded.AlertRules, r => r.Id == "vram-full");
    }
}
