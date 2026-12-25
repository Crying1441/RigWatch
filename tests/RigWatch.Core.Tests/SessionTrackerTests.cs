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

    private static Sample With(long sec, params (string Key, double Value)[] values) =>
        new(sec * 1000, values.ToDictionary(v => v.Key, v => v.Value), "LM Studio");

    [Fact]
    public void A_game_next_to_an_idle_runtime_is_not_a_session()
    {
        var tracker = new LlmSessionTracker();
        tracker.Update(With(0, (SensorKeys.GpuLoadCore, 99), (SensorKeys.GpuLoadLlm, 0)));
        Assert.Null(tracker.Current);
        tracker.Update(With(1, (SensorKeys.GpuLoadCore, 99), (SensorKeys.GpuLoadLlm, 12)));
        Assert.NotNull(tracker.Current);
    }

    [Fact]
    public void Energy_uses_the_gpu_meter_including_pauses_but_not_the_idle_tail()
    {
        var tracker = new LlmSessionTracker(idleEndSeconds: 120);
        LlmSessionSummary? ended = null;
        tracker.Ended += s => ended = s;
        Sample At(long sec, double load, double meter) => With(sec, (SensorKeys.GpuLoadCore, load), (SensorKeys.GpuPower, 999), (SensorKeys.GpuEnergyTotal, meter));

        tracker.Update(At(0, 90, 500));
        tracker.Update(At(10, 90, 501));
        tracker.Update(At(20, 0, 501.5));
        tracker.Update(At(30, 90, 502));
        tracker.Update(At(100, 0, 503));
        tracker.Update(At(200, 0, 504));
        Assert.Equal(2, ended!.EnergyWh, 6);
    }

    [Fact]
    public void Energy_meter_restarting_with_the_driver_does_not_go_negative()
    {
        var tracker = new LlmSessionTracker();
        tracker.Update(With(0, (SensorKeys.GpuLoadCore, 90), (SensorKeys.GpuPower, 360), (SensorKeys.GpuEnergyTotal, 500)));
        tracker.Update(With(10, (SensorKeys.GpuLoadCore, 90), (SensorKeys.GpuPower, 360), (SensorKeys.GpuEnergyTotal, 0.1)));
        Assert.Equal(1, tracker.Current!.EnergyWh, 6);
    }

    [Fact]
    public void Replies_start_a_session_and_add_up()
    {
        var tracker = new LlmSessionTracker();
        tracker.NoteReply(new GenerationStat(500, "LM Studio", "m", 10, 300, 100, 0.1, 3));
        tracker.Update(S(1, "LM Studio", 0));
        tracker.NoteReply(new GenerationStat(1500, "LM Studio", "m", 10, 100, 50, 0.3, 2));
        tracker.Update(S(2, "LM Studio", 0));
        var s = tracker.Current!;
        Assert.Equal((2, 400L, 20L), (s.Replies, s.OutputTokens, s.PromptTokens));
        Assert.Equal(80, s.AvgTokensPerSecond!.Value, 6);
        Assert.Equal(0.2, s.AvgFirstTokenSeconds!.Value, 6);
    }

    [Fact]
    public void Work_moving_to_another_app_becomes_its_own_session()
    {
        var tracker = new LlmSessionTracker();
        var ended = new List<LlmSessionSummary>();
        tracker.Ended += ended.Add;
        for (var t = 0; t <= 30; t++)
            tracker.Update(S(t, "LM Studio", 90));
        // A short burst from another app doesn't cut the session in two.
        for (var t = 31; t <= 35; t++)
            tracker.Update(S(t, "Strata", 90));
        tracker.Update(S(36, "LM Studio", 90));
        Assert.Empty(ended);

        for (var t = 37; t <= 60; t++)
            tracker.Update(S(t, "Strata", 90));
        // A reply from the first app now belongs to neither the new session nor a new one.
        tracker.NoteReply(new GenerationStat(60_500, "LM Studio", "m", 10, 300, 100, 0.1, 3));
        tracker.Update(S(61, "Strata", 90));
        Assert.Equal(0, tracker.Current!.Replies);
        Assert.Equal("LM Studio", Assert.Single(ended).Process);
        Assert.Equal("Strata", tracker.Current!.Process);
    }
}
