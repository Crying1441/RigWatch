// Fills a RigWatch database with a year of synthetic history, LLM sessions, and events so the UI can be
// checked at every zoom level. Usage: RigWatch.DemoSeed <data-dir>, then run RigWatch with RIGWATCH_DATA_DIR set. A demo build
// (dotnet build -p:Demo=true) started with --simulate continues this history with live readings that are just as made up.
using System.Diagnostics;
using RigWatch.Core.Model;
using RigWatch.Core.Sampling;
using RigWatch.Core.Sessions;
using RigWatch.Core.Storage;

var dir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "RigWatchDemo");
Directory.CreateDirectory(dir);
var dbPath = Path.Combine(dir, "rigwatch.db");
foreach (var f in Directory.GetFiles(dir, "rigwatch.db*"))
    File.Delete(f);

var db = new RigWatchDb(dbPath);
const string gpu = "NVIDIA GeForce RTX 4080";
var sensors = new[]
{
    new SensorInfo(SensorKeys.GpuTempCore, "GPU core", "°C", gpu, SensorCategory.Temperature),
    new SensorInfo(SensorKeys.GpuTempHotspot, "GPU hotspot", "°C", gpu, SensorCategory.Temperature),
    new SensorInfo(SensorKeys.GpuTempMemory, "GPU memory junction", "°C", gpu, SensorCategory.Temperature),
    new SensorInfo(SensorKeys.GpuLoadCore, "GPU utilization", "%", gpu, SensorCategory.Load),
    new SensorInfo(SensorKeys.GpuPower, "GPU power", "W", gpu, SensorCategory.Power),
    new SensorInfo(SensorKeys.GpuVramUsed, "VRAM used", "GB", gpu, SensorCategory.Memory),
    new SensorInfo(SensorKeys.GpuVramPct, "VRAM used", "%", gpu, SensorCategory.Memory),
    new SensorInfo(SensorKeys.GpuClockCore, "GPU core clock", "MHz", gpu, SensorCategory.Clock),
    new SensorInfo(SensorKeys.GpuFanPct, "GPU fan", "%", gpu, SensorCategory.Fan),
    new SensorInfo(SensorKeys.CpuLoadTotal, "CPU load", "%", "CPU", SensorCategory.Load),
    new SensorInfo(SensorKeys.RamPct, "RAM used", "%", "Memory", SensorCategory.Memory),
    new SensorInfo(SensorKeys.RamUsed, "RAM used", "GB", "Memory", SensorCategory.Memory),
    new SensorInfo(SensorKeys.RamCommit, "Committed memory", "GB", "Memory", SensorCategory.Memory),
    new SensorInfo(SensorKeys.RamCommitPct, "Committed memory", "%", "Memory", SensorCategory.Memory),
    new SensorInfo(SensorKeys.GpuVramLlm, "VRAM held by LLMs", "GB", gpu, SensorCategory.Memory),
    new SensorInfo(SensorKeys.LlmSpeed, "Token speed", "tok/s", "LLM", SensorCategory.Info),
};
var apps = new[] { "LM Studio", "LM Studio", "Unsloth", "Strata", "Basalt", "Ollama" };
var programs = new[] { "chrome", "blender", "explorer", "obs64" };
sensors = sensors
    .Concat(apps.Distinct().Select(a => new SensorInfo(SensorKeys.GpuVramLlmApp + a, a, "GB", gpu, SensorCategory.Memory)))
    .Concat(programs.Select(p => new SensorInfo(SensorKeys.GpuVramProgram + p, p, "GB", gpu, SensorCategory.Memory))).ToArray();
db.EnsureSensors(sensors);

// File name, description, size in VRAM, context limit, and speed with an empty chat.
var models = new (string File, string Name, double Gb, int Context, double Speed, double Watts)[]
{
    ("Llama-3.1-8B-Instruct-Q4_K_M.gguf", "Llama 3.1 8B · Q4_K_M · 16k ctx", 6.6, 16384, 96, 235),
    ("Mistral-Nemo-12B-Q5_K_M.gguf", "Mistral Nemo 12B · Q5_K_M · 16k ctx", 10.4, 16384, 61, 270),
    ("Gemma-3-12B-Q4_K_M.gguf", "Gemma 3 12B · Q4_K_M · 8k ctx", 8.9, 8192, 68, 255),
};

var rng = new Random(42);
var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
const long step = 10_000;
var start = (now - 365L * 86_400_000) / 3_600_000 * 3_600_000;
var fineFrom = now - 7L * 86_400_000;
var historyFrom = now - 90L * 86_400_000;
var spikeAt = now - 20L * 86_400_000;

// LLM sessions: 0-3 per day, 20-150 minutes each, mostly in the evening.
var sessions = new List<(long Start, long End, string App, int Model, double Watts)>();
for (var day = start; day < now; day += 86_400_000)
{
    var count = rng.Next(0, 4);
    for (var i = 0; i < count; i++)
    {
        var s = day + (long)((10 + rng.NextDouble() * 13) * 3_600_000);
        var e = s + (long)((20 + rng.NextDouble() * 130) * 60_000);
        if (e < now - 600_000 && sessions.All(x => e < x.Start || s > x.End))
        {
            var model = rng.Next(models.Length);
            sessions.Add((s, e, apps[rng.Next(apps.Length)], model, models[model].Watts * (0.55 + rng.NextDouble() * 0.5)));
        }
    }
}
sessions.RemoveAll(s => s.End > now - 3 * 3_600_000);
// One that just ended, so the last minutes on the dashboard aren't empty.
sessions.Add((now - 26 * 60_000, now - 1_000, "LM Studio", 0, models[0].Watts));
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
    var session = inSession ? sessions[sessionIdx] : default;
    var power = inSession ? session.Watts * (0.88 + 0.12 * warm) + N(12) : 22 + N(4);
    // The cooler slowly collects dust: 6 degrees over the year at full power.
    var dust = 6.0 * (t - start) / (365.0 * 86_400_000) * power / 280;
    var core = ambient + 8 + dust + (inSession ? 0.145 * power * (0.65 + 0.35 * warm) : 4) + N(0.8);
    var mem = core + (inSession ? 12 + 3 * warm : 6) + N(0.8);
    if (Math.Abs(t - spikeAt) < 15_000)
        mem = 104;
    var held = inSession ? models[session.Model].Gb * Math.Min(1, warm * 6) : 0;
    var hour = t % 86_400_000 / 3_600_000.0;
    var rendering = hour is > 15 and < 17.5 && t / 86_400_000 % 3 != 0;
    var chrome = 0.7 + 0.3 * Math.Sin(hour);
    var vram = held + chrome + 0.25 + 0.55 + (rendering ? 3.2 : 0) + N(0.05);
    var fan = inSession ? 42 + 8 * warm + N(1) : 0;
    var cpu = (inSession ? 17 : 6) + Math.Max(0, N(5));
    var ram = 34 + (inSession ? 15 : 0) + N(0.6);

    Add(SensorKeys.GpuTempCore, core);
    Add(SensorKeys.GpuTempHotspot, core + 10.5 + N(0.8));
    Add(SensorKeys.GpuTempMemory, mem);
    Add(SensorKeys.GpuLoadCore, Math.Clamp(load, 0, 100));
    Add(SensorKeys.GpuPower, power);
    Add(SensorKeys.GpuVramUsed, vram);
    Add(SensorKeys.GpuVramPct, vram / 15.99 * 100);
    Add(SensorKeys.GpuClockCore, inSession ? 2700 + N(25) : 2230 + N(20));
    Add(SensorKeys.GpuFanPct, Math.Max(0, fan));
    Add(SensorKeys.CpuLoadTotal, Math.Clamp(cpu, 0, 100));
    Add(SensorKeys.RamPct, ram);
    Add(SensorKeys.RamUsed, ram * 0.638);
    Add(SensorKeys.RamCommit, ram * 0.638 + 11);
    Add(SensorKeys.RamCommitPct, (ram * 0.638 + 11) / 80 * 100);
    Add(SensorKeys.GpuVramLlm, held);
    if (inSession && warm > 0.3 && session.App != "Ollama") Add(SensorKeys.LlmSpeed, models[session.Model].Speed * (0.96 - 0.22 * Math.Min(1, (t - session.Start) % 1_500_000 / 1_500_000.0) + 0.02 * Math.Sin(t / 30_000 * 2.4)));
    // As in the real thing: programs are only known by name since a while ago, and only while they hold something.
    if (t >= now - 20L * 86_400_000)
    {
        if (held > 0.1) Add(SensorKeys.GpuVramLlmApp + session.App, held);
        if (rendering) Add(SensorKeys.GpuVramProgram + "blender", 3.2);
        if (hour > 20) Add(SensorKeys.GpuVramProgram + "obs64", 0.15);
        Add(SensorKeys.GpuVramProgram + "chrome", chrome);
        Add(SensorKeys.GpuVramProgram + "explorer", 0.25);
    }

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

foreach (var (s, e, app, m, watts) in sessions)
{
    var minutes = (e - s) / 60_000.0;
    var (file, model, _, limit, fastest, _) = models[m];
    var speed = fastest * (0.95 + rng.NextDouble() * 0.1) * (app switch { "Basalt" => 1.12, "Strata" => 1.04, "Unsloth" => 0.97, _ => 1 });
    if (s > now - 60L * 86_400_000 && app != "Ollama")
    {
        // A chat that grows with every turn until it is full.
        var context = 60 + rng.Next(200);
        for (var at = s + 60_000; at < e && context < limit * 0.92; at += 60_000 + rng.Next(240_000))
        {
            var (prompt, output) = (context + 40 + rng.Next(500), 60 + rng.Next(700));
            context = prompt + output;
            var tps = speed / (1 + context / (limit * 1.6)) * (0.94 + rng.NextDouble() * 0.12);
            db.AddReply(new GenerationStat(at, app, file, prompt, output, tps, 0.1, output / tps, context));
        }
    }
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
        PeakVramGb = models[m].Gb + 1.5,
        PeakVramPct = (models[m].Gb + 1.5) / 16 * 100,
        AvgPowerW = watts,
        PeakPowerW = watts * 1.08,
        AvgGpuLoad = 88,
        Model = model,
        Replies = (int)(tokens / 480) + 1,
        PromptTokens = tokens / 3,
        OutputTokens = tokens,
        AvgTokensPerSecond = speed,
        AvgFirstTokenSeconds = 0.05 + rng.NextDouble() * 0.2,
        EnergyWh = watts * minutes / 60,
    };
    var id = db.InsertSession(summary.Process, s, summary);
    db.UpdateSession(id, e, summary);
    db.AddEvent(new EventRecord(0, s, EventKinds.Session, Severity.Info, null, null, $"{summary.Process} session started"));
    if (rng.NextDouble() < 0.15)
        db.AddEvent(new EventRecord(0, s + (e - s) / 2, EventKinds.Threshold, Severity.Warning, SensorKeys.GpuTempMemory, 95.5,
            "GPU memory junction above 95 °C for 30 s (95.5 °C)"));
}
foreach (var m in models)
    db.SaveFootprint(new ModelFootprint(m.File, m.Context, m.Gb, now - 86_400_000));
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
