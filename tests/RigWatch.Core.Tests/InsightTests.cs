using Microsoft.Data.Sqlite;
using RigWatch.Core.Insights;
using RigWatch.Core.Model;
using RigWatch.Core.Sampling;
using RigWatch.Core.Sensors;
using RigWatch.Core.Sessions;
using RigWatch.Core.Storage;

namespace RigWatch.Core.Tests;

public sealed class InsightTests : IDisposable
{
    private const long Hour = 3_600_000, Day = 24 * Hour;
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("rigwatch-test");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _dir.Delete(recursive: true);
    }

    private static DateTime Utc(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
    private static long Ms(int year, int month, int day, double hour = 0) => new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds() + (long)(hour * Hour);

    private static LlmSessionRecord Session(long start, double hours, long tokens = 0, double wh = 0, string? model = null, double? speed = null, string process = "LM Studio", long? end = null) =>
        new(1, process, start, end ?? start + (long)(hours * Hour), new LlmSessionSummary
        {
            Process = process, StartMs = start, DurationSeconds = hours * 3600, OutputTokens = tokens, EnergyWh = wh, Model = model, AvgTokensPerSecond = speed,
        });

    // ---- speed vs. context ----

    [Fact]
    public void Speed_by_context_takes_the_middle_value_of_each_doubling()
    {
        static ReplyRow R(long ts, string model, int context, double speed, int output = 100) => new(ts, "LM Studio", model, output, speed, context);
        var all = SpeedByContext.Build(new[]
        {
            R(1, "old", 1100, 50),
            R(2, "busy", 1100, 100), R(3, "busy", 1200, 90), R(4, "busy", 1300, 10), R(5, "busy", 9000, 45),
            R(6, "busy", 5000, 999, output: 5), R(7, "busy", 50, 999),
        });
        // Most used first, but colors follow the order in which models first appeared.
        Assert.Equal(new[] { ("busy", 1), ("old", 0) }, all.Select(s => (s.ModelId, s.Order)));
        Assert.Equal(new[] { (1150d, 90d, 3), (8950d, 45d, 1) }, all[0].Steps.Select(s => (s.Context, s.TokensPerSecond, s.Replies)));
        Assert.Equal(0.5, all[0].SpeedKept!.Value, 6);
        Assert.Null(all[1].SpeedKept);
        Assert.Empty(SpeedByContext.Build(Array.Empty<ReplyRow>()));
    }

    // ---- calendar ----

    [Fact]
    public void Calendar_splits_a_session_at_midnight()
    {
        var days = UsageCalendar.Build(new[]
        {
            // 22:00 to 02:00, with an idle wait after it that must not count.
            Session(Ms(2026, 3, 1, 22), 4, tokens: 4000, wh: 800, end: Ms(2026, 3, 2, 5)),
            Session(Ms(2026, 3, 2, 10), 1, tokens: 500, wh: 100),
        }, Ms(2026, 4, 1), Utc);
        Assert.Equal(2, days.Count);
        Assert.Equal(new UsageDay(new DateOnly(2026, 3, 1), 1, 2, 2000, 400), days[new DateOnly(2026, 3, 1)]);
        Assert.Equal(new UsageDay(new DateOnly(2026, 3, 2), 1, 3, 2500, 500), days[new DateOnly(2026, 3, 2)]);
    }

    [Fact]
    public void Calendar_levels_and_streaks()
    {
        var levels = UsageCalendar.Levels(new double[] { 0, 1, 2, 3, 4, 100 });
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, new double[] { 0, 1, 2, 3, 4, 100 }.Select(v => UsageCalendar.Level(v, levels)));
        Assert.Equal(1, UsageCalendar.Level(5, UsageCalendar.Levels(new double[] { 5 })));
        Assert.Empty(UsageCalendar.Levels(new double[] { 0 }));

        var d = new DateOnly(2026, 2, 27);
        Assert.Equal(3, UsageCalendar.LongestStreak(new[] { d.AddDays(9), d.AddDays(2), d, d.AddDays(1), d.AddDays(5) }));
        Assert.Equal(0, UsageCalendar.LongestStreak(Array.Empty<DateOnly>()));
    }

    // ---- efficiency ----

    [Fact]
    public void Efficiency_joins_sessions_of_the_same_model_and_skips_what_cannot_be_told_apart()
    {
        var points = Efficiency.Build(new[]
        {
            Session(0, 1, 1000, 10, "Qwen 9B · Q4_K_M · 32k ctx", 100),
            Session(Day, 1, 3000, 10, "Qwen 9B · Q4_K_M · 8k ctx", 50),
            Session(0, 1, 1000, 5, "Qwen 9B · Q4_K_M · 32k ctx", 80, process: "Unsloth"),
            Session(0, 1, 1000, 5, "Qwen 9B, Gemma 12B", 80),
            Session(0, 1, 50, 5, "Qwen 9B", 80),
            Session(0, 1, 1000, 5, "Qwen 9B"),
            Session(0, 1, 1000, 5, null, 80),
        });
        Assert.Equal(2, points.Count);
        // 4000 tokens in 10 s + 60 s, on 20 Wh = 72 kJ.
        var lm = points.Single(p => p.Runtime == "LM Studio");
        Assert.Equal(("Qwen 9B · Q4_K_M", 4000L, 2), (lm.Model, lm.Tokens, lm.Sessions));
        Assert.Equal(4000 / 70.0, lm.TokensPerSecond, 6);
        Assert.Equal(18, lm.JoulesPerToken, 6);
        Assert.Equal(5, lm.KwhPerMillion, 6);
        // Tied at 18 J, so only the order of equal values is open.
        Assert.Equal(18, points.Single(p => p.Runtime == "Unsloth").JoulesPerToken, 6);
    }

    // ---- heat ----

    private static IEnumerable<HeatRow> Month(int month, double offset, double? fan = 30) =>
        from watts in new[] { 60, 110, 160, 210 }
        from i in Enumerable.Range(0, 4)
        select new HeatRow(Ms(2026, month, 5) + i * 300_000, 300, watts + i, 30 + watts / 10.0 + offset, fan);

    [Fact]
    public void Heat_curve_reports_how_much_hotter_a_later_month_is()
    {
        var series = HeatCurve.Build(Month(1, 0).Concat(Month(4, 5)).Concat(Month(5, 90, fan: 0)).Append(new HeatRow(Ms(2026, 1, 6), 300, 400, 99, 30)), byQuarter: false, Utc);
        // Time without fans is left out, and so is the single five-minute row at 400 W.
        Assert.Equal(new[] { new DateOnly(2026, 1, 1), new DateOnly(2026, 4, 1) }, series.Select(s => s.From));
        Assert.All(series, s => Assert.Equal(4, s.Points.Count));
        Assert.Equal(5, HeatCurve.Change(series[0], series[1])!.Value, 6);
        Assert.Equal(-5, HeatCurve.Change(series[1], series[0])!.Value, 6);
        Assert.Equal(41 + 2.5, HeatCurve.At(series[0], 111.5 + 25), 6);

        var quarters = HeatCurve.Build(Month(1, 0).Concat(Month(3, 0)).Concat(Month(4, 5, fan: null)), byQuarter: true, Utc);
        Assert.Equal(new[] { "Q1 2026", "Q2 2026" }, quarters.Select(q => q.Label));
        Assert.Empty(HeatCurve.Build(Array.Empty<HeatRow>(), false, Utc));
    }

    [Fact]
    public void Heat_curve_makes_no_claim_when_months_hardly_overlap()
    {
        var idle = new HeatSeries(default, "a", new[] { new HeatPoint(50, 40, 60), new HeatPoint(80, 42, 60) });
        var busy = new HeatSeries(default, "b", new[] { new HeatPoint(70, 50, 60), new HeatPoint(250, 70, 60) });
        Assert.Null(HeatCurve.Change(idle, busy));
    }

    // ---- VRAM ----

    [Fact]
    public void Programs_are_recorded_by_name_and_small_ones_are_left_out()
    {
        static GpuProcess P(string name, double gb, string? harness = null) => new(1, name, gb, 0, null, harness);
        var list = GpuProcessSource.ByProgram(new[] { P("node", 6, "LM Studio"), P("LM Studio", 0.3, "LM Studio"), P("game", 2), P("game", 1), P("tiny", 0.05) }).ToList();
        Assert.Equal(new[] { (SensorKeys.GpuVramLlmApp + "LM Studio", "LM Studio"), (SensorKeys.GpuVramProgram + "game", "game") }, list.Select(p => (p.Key, p.Name)));
        Assert.Equal(6.3, list[0].Gb, 6);
        Assert.Equal(GpuProcessSource.RecordMax, GpuProcessSource.ByProgram(Enumerable.Range(0, 40).Select(i => P("p" + i, 1)).ToList()).Count());
        Assert.True(SensorKeys.IsInternal(list[0].Key));
        Assert.False(SensorKeys.IsInternal(SensorKeys.GpuVramUsed));
    }

    [Fact]
    public void Vram_layers_always_add_up_to_what_was_in_use()
    {
        // Four steps of an hour: before programs were recorded, a model running, counted twice, and switched off.
        var t = VramTimeline.Build(0, 4 * Hour, new double[] { 40, 100, 100, 0 }, new double[] { 10, 10, 10, 0 }, new[]
        {
            ("game", false, new double[] { 0, 0, 60, 0 }),
            ("LM Studio", true, new double[] { 0, 80, 60, 0 }),
            ("tidbit", false, new double[] { 0, 2, 0, 0 }),
        }, splitFromMs: Hour);

        Assert.Equal(new[] { ("LM Studio", VramLayerKind.LlmApp), ("game", VramLayerKind.Program), ("Windows and smaller programs", VramLayerKind.Rest), ("Not split by program yet", VramLayerKind.NotRecorded) },
            t.Layers.Select(l => (l.Name, l.Kind)));
        Assert.Equal(new[] { 4, 10, 10, double.NaN }, t.Used);
        for (var i = 0; i < 3; i++)
            Assert.Equal(t.Used[i], t.Layers.Sum(l => l.Gb[i]), 6);
        Assert.Equal(new double[] { 0, 8, 5, 0 }, t.Layers[0].Gb);
        Assert.Equal(new double[] { 4, 0, 0, 0 }, t.Layers[3].Gb);
        Assert.Contains(t.Programs, p => p.Name == "tidbit");
    }

    [Fact]
    public void Vram_timeline_reads_what_the_monitor_stored()
    {
        var db = new RigWatchDb(Path.Combine(_dir.FullName, "v.db"));
        var app = new SensorInfo(SensorKeys.GpuVramLlmApp + "LM Studio", "LM Studio", "GB", "", SensorCategory.Memory);
        var sensors = new[] { new SensorInfo(SensorKeys.GpuVramUsed, "VRAM used", "GB", "", SensorCategory.Memory), app };
        db.EnsureSensors(sensors);
        BucketRow Row(string key, long at, double gb, int samples) => new(key, Tier.Fine, at, 10, gb, gb, gb, samples);
        // The model was loaded for only half of the second row.
        db.WriteBuckets(new[] { Row(SensorKeys.GpuVramUsed, 0, 2, 10), Row(SensorKeys.GpuVramUsed, 10_000, 6, 10), Row(app.Key, 10_000, 8, 5) });

        var t = VramTimeline.Load(db, sensors, 0, 30_000, 300);
        Assert.Equal(new[] { 2, 6, double.NaN }, t.Used);
        Assert.Equal(new double[] { 0, 4, 0 }, t.Layers.Single(l => l.Name == "LM Studio").Gb);
        Assert.Equal(new double[] { 0, 2, 0 }, t.Layers.Single(l => l.Kind == VramLayerKind.Rest).Gb);
        Assert.Equal(new double[] { 2, 0, 0 }, t.Layers.Single(l => l.Kind == VramLayerKind.NotRecorded).Gb);
    }

    // ---- database ----

    [Fact]
    public void Older_history_files_gain_the_context_column_and_keep_their_replies()
    {
        var path = Path.Combine(_dir.FullName, "old.db");
        using (var c = new SqliteConnection($"Data Source={path}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            // The table exactly as versions 2.0 to 2.2 made it.
            cmd.CommandText = """
                CREATE TABLE llm_replies(id INTEGER PRIMARY KEY, ts INTEGER NOT NULL, runtime TEXT NOT NULL, model_id TEXT NOT NULL,
                    prompt_tokens INTEGER NOT NULL, output_tokens INTEGER NOT NULL, tokens_per_s REAL NOT NULL, first_token_s REAL, total_s REAL);
                INSERT INTO llm_replies(ts, runtime, model_id, prompt_tokens, output_tokens, tokens_per_s) VALUES(1, 'LM Studio', 'm', 10, 100, 50);
                """;
            cmd.ExecuteNonQuery();
        }
        // Opening twice must not try to add the column twice.
        _ = new RigWatchDb(path);
        var db = new RigWatchDb(path);
        Assert.Equal(1, db.QueryModelSpeeds()["m"].Replies);
        Assert.Empty(db.QueryReplies());

        db.AddReply(new GenerationStat(2, "LM Studio", "m", 900, 100, 40, null, null, 1000));
        db.AddReply(new GenerationStat(3, "llama.cpp", "m", 900, 100, 40, null, null));
        Assert.Equal(new ReplyRow(2, "LM Studio", "m", 100, 40, 1000), Assert.Single(db.QueryReplies()));
        Assert.Equal(3, db.QueryModelSpeeds()["m"].Replies);
    }

    [Fact]
    public void Heat_rows_use_hourly_data_only_where_finer_data_is_gone()
    {
        var db = new RigWatchDb(Path.Combine(_dir.FullName, "h.db"));
        Assert.Empty(db.QueryHeat(0));
        db.EnsureSensors(new[] { SensorKeys.GpuPower, SensorKeys.GpuTempCore, SensorKeys.GpuFanPct }.Select(k => new SensorInfo(k, k, "", "", SensorCategory.Power)));
        BucketRow Row(string key, Tier tier, long at, int seconds, double v) => new(key, tier, at, seconds, v, v, v, 1);
        db.WriteBuckets(new[] { 0L, Hour, 2 * Hour }.SelectMany(at => new[]
            {
                Row(SensorKeys.GpuPower, Tier.Long, at, 3600, 100), Row(SensorKeys.GpuTempCore, Tier.Long, at, 3600, 50), Row(SensorKeys.GpuFanPct, Tier.Long, at, 3600, 30),
            })
            .Concat(new[] { Row(SensorKeys.GpuPower, Tier.History, Hour, 300, 200), Row(SensorKeys.GpuTempCore, Tier.History, Hour, 300, 60) }).ToList());
        Assert.Equal(new[] { new HeatRow(0, 3600, 100, 50, 30), new HeatRow(Hour, 300, 200, 60, null) }, db.QueryHeat(0));
        Assert.Single(db.QueryHeat(1));
    }
}
