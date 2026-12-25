using RigWatch.Core.Model;
using RigWatch.Core.Sessions;

namespace RigWatch.Core.Tests;

public class SessionTrackerTests
{
    private static Sample S(long sec, string? process, double load, double temp = 60, double power = 200, double thermal = 0) =>
        new(sec * 1000, new Dictionary<string, double>
        {
            [SensorKeys.GpuLoadCore] = load,
            [SensorKeys.GpuTempCore] = temp,
            [SensorKeys.GpuPower] = power,
            [SensorKeys.GpuThrottleThermal] = thermal,
        }, process);

    [Fact]
    public void Starts_only_with_known_process_and_busy_gpu()
    {
        var tracker = new LlmSessionTracker();
        tracker.Update(S(0, null, 90));
        tracker.Update(S(1, "ollama", 5));
        Assert.Null(tracker.Current);
        tracker.Update(S(2, "ollama", 90));
        Assert.NotNull(tracker.Current);
        Assert.Equal("ollama", tracker.Current!.Process);
    }

    [Fact]
    public void Records_each_loaded_model_once_and_ignores_models_when_idle()
    {
        var tracker = new LlmSessionTracker();
        tracker.NoteModels(new[] { "ignored" });
        tracker.Update(S(0, "LM Studio", 90));
        tracker.NoteModels(new[] { "Qwen3 27B · IQ3_S · 32k ctx" });
        tracker.NoteModels(new[] { "Qwen3 27B · IQ3_S · 32k ctx", "Gemma 12B · Q4_K_M" });
        Assert.Equal("Qwen3 27B · IQ3_S · 32k ctx, Gemma 12B · Q4_K_M", tracker.Current!.Model);
    }

    [Fact]
    public void Ends_after_idle_period_with_summary()
    {
        var tracker = new LlmSessionTracker(idleEndSeconds: 120);
        LlmSessionSummary? ended = null;
        tracker.Ended += s => ended = s;

        for (var t = 0; t <= 60; t++)
            tracker.Update(S(t, "llama-server", 95, temp: 60 + t / 6.0, power: 360, thermal: t > 50 ? 1 : 0));
        tracker.Update(S(100, "llama-server", 0));
        Assert.Null(ended);
        tracker.Update(S(181, "llama-server", 0));

        Assert.NotNull(ended);
        Assert.Null(tracker.Current);
        Assert.Equal(60, ended!.DurationSeconds, 3);
        Assert.Equal(70, ended.PeakGpuCore!.Value, 3);
        Assert.Equal(360, ended.AvgPowerW!.Value, 3);
        Assert.Equal(6.0, ended.EnergyWh, 3);
        Assert.Equal(10, ended.ThermalThrottleSeconds, 3);
    }

    [Fact]
    public void Brief_dips_do_not_split_a_session()
    {
        var tracker = new LlmSessionTracker(idleEndSeconds: 120);
        var started = 0;
        tracker.Started += _ => started++;
        tracker.Update(S(0, "ollama", 90));
        tracker.Update(S(60, "ollama", 0));
        tracker.Update(S(100, "ollama", 90));
        tracker.Update(S(200, "ollama", 90));
        Assert.Equal(1, started);
        Assert.Equal(200, tracker.Current!.DurationSeconds, 3);
    }

    [Fact]
    public void Process_watcher_matches_case_insensitively_and_strips_exe()
    {
        var watcher = new LlmProcessWatcher(new[] { "Ollama.exe", "LM Studio" }, TimeSpan.Zero, () => new[] { "explorer", "ollama" });
        Assert.Equal("ollama", watcher.Current());
        watcher.SetNames(new[] { "koboldcpp" });
        Assert.Null(watcher.Current());
    }
}
