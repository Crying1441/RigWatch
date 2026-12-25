// Fills a RigWatch database with a year of synthetic history, LLM sessions, and events so the UI can be
// checked at every zoom level. Usage: RigWatch.DemoSeed <data-dir>  (then run RigWatch with RIGWATCH_DATA_DIR set).
using System.Diagnostics;
using RigWatch.Core.Model;
using RigWatch.Core.Sampling;
using RigWatch.Core.Storage;

var dir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "RigWatchDemo");
Directory.CreateDirectory(dir);
var dbPath = Path.Combine(dir, "rigwatch.db");
foreach (var f in Directory.GetFiles(dir, "rigwatch.db*"))
    File.Delete(f);

var db = new RigWatchDb(dbPath);
const string gpu = "NVIDIA GeForce RTX 5070 Ti";
var sensors = new[]
{
    new SensorInfo(SensorKeys.GpuTempCore, "GPU core", "°C", gpu, SensorCategory.Temperature),
    new SensorInfo(SensorKeys.GpuTempMemory, "GPU memory junction", "°C", gpu, SensorCategory.Temperature),
    new SensorInfo(SensorKeys.GpuLoadCore, "GPU load", "%", gpu, SensorCategory.Load),
    new SensorInfo(SensorKeys.GpuPower, "GPU board power", "W", gpu, SensorCategory.Power),
    new SensorInfo(SensorKeys.GpuVramUsed, "VRAM used", "GB", gpu, SensorCategory.Memory),
    new SensorInfo(SensorKeys.GpuFanPct, "GPU fan", "%", gpu, SensorCategory.Fan),
    new SensorInfo(SensorKeys.CpuLoadTotal, "CPU load", "%", "CPU", SensorCategory.Load),
    new SensorInfo(SensorKeys.RamPct, "RAM used", "%", "Memory", SensorCategory.Memory),
};
db.EnsureSensors(sensors);

var rng = new Random(42);
var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
const long step = 10_000;
var start = (now - 365L * 86_400_000) / 3_600_000 * 3_600_000;
var fineFrom = now - 7L * 86_400_000;
var historyFrom = now - 90L * 86_400_000;
var spikeAt = now - 20L * 86_400_000;

// LLM sessions: 0-3 per day, 20-150 minutes each, mostly in the evening.
var sessions = new List<(long Start, long End)>();
for (var day = start; day < now; day += 86_400_000)
{
    var count = rng.Next(0, 4);
    for (var i = 0; i < count; i++)
    {
        var s = day + (long)((10 + rng.NextDouble() * 13) * 3_600_000);
        var e = s + (long)((20 + rng.NextDouble() * 130) * 60_000);
        if (e < now - 600_000 && sessions.All(x => e < x.Start || s > x.End))
            sessions.Add((s, e));
    }
}
sessions.Sort();

// Machine off overnight on some days, leaving gaps.
var offWindows = new List<(long, long)>();
for (var day = start; day < now - 86_400_000; day += 86_400_000)
{
    if (rng.NextDouble() < 0.35)
    {
        var s = day + (long)((1 + rng.NextDouble() * 2) * 3_600_000);
        offWindows.Add((s, s + (long)((4 + rng.NextDouble() * 4) * 3_600_000)));
    }
}

var aggs = sensors.ToDictionary(s => s.Key, _ => new Dictionary<Tier, Acc>());
var pending = new List<BucketRow>();
var noise = new Random(7);
var sessionIdx = 0;
var offIdx = 0;
var sw = Stopwatch.StartNew();

for (var t = start; t <= now; t += step)
{
    while (offIdx < offWindows.Count && offWindows[offIdx].Item2 < t) offIdx++;
    if (offIdx < offWindows.Count && t >= offWindows[offIdx].Item1)
        continue;
    while (sessionIdx < sessions.Count && sessions[sessionIdx].End < t) sessionIdx++;
    var inSession = sessionIdx < sessions.Count && t >= sessions[sessionIdx].Start;
    var warm = inSession ? Math.Min(1, (t - sessions[sessionIdx].Start) / 240_000.0) : 0;

    var dayFrac = (t % 86_400_000) / 86_400_000.0;
    var season = Math.Sin((t - start) / (365.0 * 86_400_000) * 2 * Math.PI - 1.2);
    var ambient = 24 + 3 * season + 2 * Math.Sin(dayFrac * 2 * Math.PI - 2);
    double N(double s) => (noise.NextDouble() - 0.5) * 2 * s;

    var load = inSession ? 88 + N(10) : 3 + Math.Max(0, N(4));
    var power = inSession ? 245 + 35 * warm + N(15) : 22 + N(4);
    var core = ambient + (inSession ? 30 + 18 * warm : 12) + N(0.8);
    var mem = core + (inSession ? 12 + 3 * warm : 6) + N(0.8);
    if (Math.Abs(t - spikeAt) < 15_000)
        mem = 104;
    var vram = inSession ? 13.6 + N(0.3) : 1.4 + N(0.1);
    var fan = inSession ? 45 + 25 * warm + N(2) : 0;
    var cpu = (inSession ? 18 : 6) + Math.Max(0, N(5));
    var ram = 38 + (inSession ? 14 : 0) + N(1.5);

    Add(SensorKeys.GpuTempCore, core);
    Add(SensorKeys.GpuTempMemory, mem);
    Add(SensorKeys.GpuLoadCore, Math.Clamp(load, 0, 100));
    Add(SensorKeys.GpuPower, power);
    Add(SensorKeys.GpuVramUsed, vram);
    Add(SensorKeys.GpuFanPct, Math.Max(0, fan));
    Add(SensorKeys.CpuLoadTotal, Math.Clamp(cpu, 0, 100));
    Add(SensorKeys.RamPct, ram);

    if (pending.Count > 50_000)
    {
        db.WriteBuckets(pending);
        pending.Clear();
    }

    void Add(string key, double v)
    {
        var tiers = aggs[key];
        Push(key, Tier.Long, BucketAggregator.LongIntervalSeconds, tiers);
        if (t >= historyFrom) Push(key, Tier.History, 300, tiers);
        if (t >= fineFrom) Push(key, Tier.Fine, BucketAggregator.FineIntervalSeconds, tiers);

        void Push(string k, Tier tier, int interval, Dictionary<Tier, Acc> map)
        {
            var bucketStart = t / (interval * 1000L) * interval * 1000L;
            if (map.TryGetValue(tier, out var acc) && acc.Start != bucketStart)
            {
                pending.Add(acc.ToRow(k, tier, interval));
                map.Remove(tier);
            }
            if (!map.TryGetValue(tier, out acc))
                map[tier] = acc = new Acc { Start = bucketStart, Min = v, Max = v };
            acc.Add(v);
        }
    }
}
foreach (var (key, tiers) in aggs)
    foreach (var (tier, acc) in tiers)
        pending.Add(acc.ToRow(key, tier, tier switch { Tier.Fine => 10, Tier.History => 300, _ => 3600 }));
db.WriteBuckets(pending);

foreach (var (s, e) in sessions)
{
    var minutes = (e - s) / 60_000.0;
    var (model, speed) = rng.Next(3) switch
    {
        0 => ("Llama 3.1 8B · Q4_K_M · 16k ctx", 96.0),
        1 => ("Mistral Nemo 12B · Q5_K_M · 16k ctx", 61.0),
        _ => ("Gemma 3 12B · Q4_K_M · 8k ctx", 68.0),
    };
    var app = new[] { "LM Studio", "LM Studio", "Unsloth", "Strata", "Basalt", "Ollama" }[rng.Next(6)];
    speed *= 0.95 + rng.NextDouble() * 0.1;
    var tokens = (long)(minutes * 60 * speed * 0.55);
    var summary = new LlmSessionSummary
    {
        Process = app,
        StartMs = s,
        EndMs = e,
        DurationSeconds = minutes * 60,
        PeakGpuCore = 72 + rng.NextDouble() * 6,
        AvgGpuCore = 66 + rng.NextDouble() * 5,
        PeakMemoryJunction = 86 + rng.NextDouble() * 6,
        AvgMemoryJunction = 80 + rng.NextDouble() * 5,
        PeakVramGb = 13.9,
        PeakVramPct = 87,
        AvgPowerW = 265,
        PeakPowerW = 292,
        AvgGpuLoad = 88,
        Model = model,
        Replies = (int)(tokens / 480) + 1,
        PromptTokens = tokens / 3,
        OutputTokens = tokens,
        AvgTokensPerSecond = speed,
        AvgFirstTokenSeconds = 0.05 + rng.NextDouble() * 0.2,
        EnergyWh = 265 * minutes / 60,
    };
    var id = db.InsertSession(summary.Process, s, summary);
    db.UpdateSession(id, e, summary);
    db.AddEvent(new EventRecord(0, s, EventKinds.Session, Severity.Info, null, null, $"{summary.Process} session started"));
    if (rng.NextDouble() < 0.15)
        db.AddEvent(new EventRecord(0, s + (e - s) / 2, EventKinds.Threshold, Severity.Warning, SensorKeys.GpuTempMemory, 95.5,
            "GPU memory junction above 95 °C for 30 s (95.5 °C)"));
}
db.AddEvent(new EventRecord(0, spikeAt, EventKinds.Threshold, Severity.Critical, SensorKeys.GpuTempMemory, 104,
    "GPU memory junction reached 104 °C (critical threshold 100 °C)"));
db.AddEvent(new EventRecord(0, spikeAt + 5_000, EventKinds.Throttle, Severity.Warning, SensorKeys.GpuThrottleThermal, 1,
    "GPU thermal throttling started"));

Console.WriteLine($"Seeded {sessions.Count} sessions into {dbPath} in {sw.Elapsed.TotalSeconds:0.0}s ({db.FileSizeBytes() / 1e6:0.0} MB)");

sealed class Acc
{
    public long Start;
    public double Min, Max, Sum;
    public int Count;

    public void Add(double v)
    {
        Min = Math.Min(Min, v);
        Max = Math.Max(Max, v);
        Sum += v;
        Count++;
    }

    public BucketRow ToRow(string key, Tier tier, int interval) =>
        new(key, tier, Start, interval, Min, Sum / Count, Max, Count);
}
