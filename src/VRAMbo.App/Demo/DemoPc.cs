using System.Diagnostics;
using VRAMbo.Core.Model;
using VRAMbo.Core.Sensors;
using VRAMbo.Core.Sessions;

namespace VRAMbo.App.Demo;

/// <summary>
/// A made-up PC with a made-up chat running on it. Matches the history that tools\VRAMbo.DemoSeed writes, so the live
/// readings continue where that ends.
/// </summary>
internal sealed class DemoPc : ISimulatedPc
{
    private const string Card = "NVIDIA GeForce RTX 4080", Cpu = "CPU", Memory = "Memory";
    private const double VramTotal = 15.99, PowerLimit = 320, RamTotal = 63.8, CommitLimit = 80;
    private const string ModelId = "Llama-3.1-8B-Instruct-Q4_K_M.gguf";

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Random _rng = new(5);
    private double _last, _core = 61, _load = 60, _replyEnds = 6, _nextStarts;
    private int _context = 900;
    private bool _writing = true;
    private GenerationStat? _finished;

    public string Name => "Demo";
    public string GpuName => Card;

    public IReadOnlyList<SensorInfo> Sensors { get; } = new SensorInfo[]
    {
        new(SensorKeys.GpuTempCore, "GPU core", "°C", Card, SensorCategory.Temperature),
        new(SensorKeys.GpuTempHotspot, "GPU hotspot", "°C", Card, SensorCategory.Temperature),
        new(SensorKeys.GpuTempMemory, "GPU memory junction", "°C", Card, SensorCategory.Temperature),
        new(SensorKeys.GpuLoadCore, "GPU utilization", "%", Card, SensorCategory.Load),
        new(SensorKeys.GpuLoadLlm, "GPU used by LLMs", "%", Card, SensorCategory.Load),
        new(SensorKeys.GpuLoadMemCtrl, "GPU memory controller", "%", Card, SensorCategory.Load),
        new(SensorKeys.GpuClockCore, "GPU core clock", "MHz", Card, SensorCategory.Clock),
        new(SensorKeys.GpuClockMem, "GPU memory clock", "MHz", Card, SensorCategory.Clock),
        new(SensorKeys.GpuFanPct, "GPU fan", "%", Card, SensorCategory.Fan),
        new(SensorKeys.GpuFanRpm, "GPU fan speed", "RPM", Card, SensorCategory.Fan),
        new(SensorKeys.GpuPower, "GPU power", "W", Card, SensorCategory.Power),
        new(SensorKeys.GpuPowerLimit, "GPU power limit", "W", Card, SensorCategory.Power),
        new(SensorKeys.GpuVramUsed, "VRAM used", "GB", Card, SensorCategory.Memory),
        new(SensorKeys.GpuVramPct, "VRAM used", "%", Card, SensorCategory.Memory),
        new(SensorKeys.GpuVramFree, "VRAM free", "GB", Card, SensorCategory.Memory),
        new(SensorKeys.GpuVramTotal, "VRAM total", "GB", Card, SensorCategory.Info),
        new(SensorKeys.GpuVramLlm, "VRAM held by LLMs", "GB", Card, SensorCategory.Memory),
        new(SensorKeys.GpuVramSpill, "Model overflow to RAM", "GB", Card, SensorCategory.Memory),
        new(SensorKeys.GpuThrottleThermal, "Thermal throttle", "flag", Card, SensorCategory.Flag),
        new(SensorKeys.GpuThrottlePower, "Power throttle", "flag", Card, SensorCategory.Flag),
        new(SensorKeys.GpuThrottleHw, "Hardware slowdown", "flag", Card, SensorCategory.Flag),
        new(SensorKeys.CpuLoadTotal, "CPU load", "%", Cpu, SensorCategory.Load),
        new(SensorKeys.CpuLoadPCores, "CPU P-core load", "%", Cpu, SensorCategory.Load),
        new(SensorKeys.CpuLoadECores, "CPU E-core load", "%", Cpu, SensorCategory.Load),
        new(SensorKeys.RamUsed, "RAM used", "GB", Memory, SensorCategory.Memory),
        new(SensorKeys.RamPct, "RAM used", "%", Memory, SensorCategory.Memory),
        new(SensorKeys.RamTotal, "RAM usable", "GB", Memory, SensorCategory.Info),
        new(SensorKeys.RamInstalled, "RAM installed", "GB", Memory, SensorCategory.Info),
        new(SensorKeys.RamCommit, "Committed memory", "GB", Memory, SensorCategory.Memory),
        new(SensorKeys.RamCommitPct, "Committed memory", "%", Memory, SensorCategory.Memory),
        new(SensorKeys.RamCommitLimit, "Commit limit", "GB", Memory, SensorCategory.Info),
    };

    /// <summary>Degrees on top of what the made-up card would have, to see how the app looks when it is hot.</summary>
    public double Hotter { get; init; }

    public IReadOnlyList<GpuProcess> Programs { get; private set; } = Array.Empty<GpuProcess>();

    public LlmRuntimeState Models { get; } = new(
        new[] { new LoadedModel(Harness.LmStudio, ModelId, ModelId, "Llama 3.1 8B", "Q4_K_M", 16384, 4.9, null) },
        new[]
        {
            Downloaded(ModelId, "Llama 3.1 8B Instruct", "Q4_K_M", "8B", 4.9, 131072, "meta-llama"),
            Downloaded("Gemma-3-12B-Q4_K_M.gguf", "Gemma 3 12B", "Q4_K_M", "12B", 7.3, 131072, "google"),
            Downloaded("Mistral-Nemo-12B-Q5_K_M.gguf", "Mistral Nemo 12B", "Q5_K_M", "12B", 8.7, 131072, "mistralai"),
            Downloaded("Qwen3-14B-Q4_K_M.gguf", "Qwen3 14B", "Q4_K_M", "14B", 9.0, 40960, "qwen"),
            Downloaded("Phi-4-Q6_K.gguf", "Phi-4 14B", "Q6_K", "14B", 12.0, 16384, "microsoft"),
            Downloaded("Mistral-Small-24B-Q4_K_S.gguf", "Mistral Small 24B", "Q4_K_S", "24B", 13.5, 32768, "mistralai"),
            Downloaded("Qwen3-32B-Q4_K_M.gguf", "Qwen3 32B", "Q4_K_M", "32B", 19.8, 40960, "qwen"),
            Downloaded("Llama-3.3-70B-Instruct-Q4_K_M.gguf", "Llama 3.3 70B Instruct", "Q4_K_M", "70B", 42.5, 131072, "meta-llama"),
        });

    private static LibraryModel Downloaded(string id, string name, string quant, string size, double gb, long context, string by) =>
        new(Harness.LmStudio, id, name, quant, size, gb, context, $@"D:\Models\{by}\{id}");

    public GenerationStat? TakeReply() => Interlocked.Exchange(ref _finished, null);

    public void Read(IDictionary<string, double> values)
    {
        var t = _clock.Elapsed.TotalSeconds;
        var step = Math.Clamp(t - _last, 0.05, 3);
        _last = t;
        Chat(t);

        double N(double size) => (_rng.NextDouble() - 0.5) * 2 * size;
        // Everything follows the load, each at its own pace.
        _load += ((_writing ? 91 : 14) - _load) * Math.Min(1, step * 1.6);
        var load = Math.Clamp(_load + N(4), 0, 100);
        var power = 30 + 2.35 * _load + N(5);
        _core += (31 + 0.145 * power - _core) * Math.Min(1, step * 0.09);
        var held = 6.6 + _context / 16384.0 * 0.5;
        var other = 1.55 + 0.05 * Math.Sin(t / 9);
        var used = held + other;
        var cpu = 9 + 0.1 * _load + Math.Abs(N(4));
        var ram = 31.4 + 0.5 * Math.Sin(t / 25) + N(0.1);

        void Put(string key, double value) => values[key] = value;
        var core = _core + Hotter;
        Put(SensorKeys.GpuTempCore, core + N(0.3));
        Put(SensorKeys.GpuTempHotspot, core + 10.5 + N(0.5));
        Put(SensorKeys.GpuTempMemory, core + 13 + N(0.4));
        Put(SensorKeys.GpuLoadCore, load);
        Put(SensorKeys.GpuLoadLlm, Math.Max(0, load - 2));
        Put(SensorKeys.GpuLoadMemCtrl, load * 0.72);
        Put(SensorKeys.GpuClockCore, 2210 + 5.5 * _load + N(12));
        Put(SensorKeys.GpuClockMem, 11200);
        Put(SensorKeys.GpuFanPct, 30 + Math.Max(0, _core - 50) * 1.3);
        Put(SensorKeys.GpuFanRpm, 1050 + Math.Max(0, _core - 50) * 42);
        Put(SensorKeys.GpuPower, power);
        Put(SensorKeys.GpuPowerLimit, PowerLimit);
        Put(SensorKeys.GpuVramUsed, used);
        Put(SensorKeys.GpuVramPct, used / VramTotal * 100);
        Put(SensorKeys.GpuVramFree, VramTotal - used);
        Put(SensorKeys.GpuVramTotal, VramTotal);
        Put(SensorKeys.GpuVramLlm, held);
        Put(SensorKeys.GpuVramSpill, 0);
        Put(SensorKeys.GpuThrottleThermal, 0);
        Put(SensorKeys.GpuThrottlePower, 0);
        Put(SensorKeys.GpuThrottleHw, 0);
        Put(SensorKeys.CpuLoadTotal, cpu);
        Put(SensorKeys.CpuLoadPCores, cpu * 1.2);
        Put(SensorKeys.CpuLoadECores, cpu * 0.7);
        Put(SensorKeys.RamUsed, ram);
        Put(SensorKeys.RamPct, ram / RamTotal * 100);
        Put(SensorKeys.RamTotal, RamTotal);
        Put(SensorKeys.RamInstalled, 64);
        Put(SensorKeys.RamCommit, ram + 11);
        Put(SensorKeys.RamCommitPct, (ram + 11) / CommitLimit * 100);
        Put(SensorKeys.RamCommitLimit, CommitLimit);

        Programs = new[]
        {
            new GpuProcess(101, "LM Studio", held, 0, load - 2, Harness.LmStudio),
            new GpuProcess(102, "chrome", 0.72, 0.1, 1.4, null),
            new GpuProcess(103, "explorer", 0.31, 0, null, null),
            new GpuProcess(104, "Code", 0.27, 0, null, null),
            new GpuProcess(105, "obs64", 0.18, 0, null, null),
        };
    }

    /// <summary>Replies of a few seconds with a short pause after each, slowing down a little as the chat grows.</summary>
    private void Chat(double t)
    {
        if (_writing && t >= _replyEnds)
        {
            var speed = 97 / (1 + _context / 26000.0) * (0.98 + _rng.NextDouble() * 0.04);
            var (prompt, output) = (_context + 60 + _rng.Next(180), 260 + _rng.Next(320));
            _context = Math.Min(15000, prompt + output);
            _finished = new GenerationStat(TimeUtil.NowMs(), Harness.LmStudio, ModelId, prompt, output, speed, 0.08 + _rng.NextDouble() * 0.05, output / speed, _context);
            (_writing, _nextStarts) = (false, t + 1.5 + _rng.NextDouble() * 2);
        }
        else if (!_writing && t >= _nextStarts)
        {
            (_writing, _replyEnds) = (true, t + 4 + _rng.NextDouble() * 4);
        }
    }

    public void Dispose()
    {
    }
}
