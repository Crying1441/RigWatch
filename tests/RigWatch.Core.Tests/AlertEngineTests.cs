using RigWatch.Core.Model;
using RigWatch.Core.Rules;

namespace RigWatch.Core.Tests;

public class AlertEngineTests
{
    private static Sample S(long sec, params (string Key, double Value)[] values) =>
        new(sec * 1000, values.ToDictionary(v => v.Key, v => v.Value), null);

    private static AlertRule Hot(int sustain = 30, int cooldown = 600) => new()
    {
        Id = "hot", Name = "Hot", SensorKey = "temp", Threshold = 80, SustainSeconds = sustain, CooldownSeconds = cooldown,
    };

    [Fact]
    public void Fires_only_after_sustain_time()
    {
        var engine = new AlertEngine(new[] { Hot() });
        Assert.Empty(engine.Evaluate(S(0, ("temp", 85))));
        Assert.Empty(engine.Evaluate(S(29, ("temp", 85))));
        var e = Assert.Single(engine.Evaluate(S(30, ("temp", 86))));
        Assert.Equal(EventKinds.Threshold, e.Kind);
        Assert.Equal(86, e.Value);
        Assert.Equal(Severity.Warning, engine.ActiveLevels()["temp"]);
    }

    [Fact]
    public void Short_spike_does_not_fire()
    {
        var engine = new AlertEngine(new[] { Hot() });
        engine.Evaluate(S(0, ("temp", 90)));
        engine.Evaluate(S(10, ("temp", 70)));
        Assert.Empty(engine.Evaluate(S(35, ("temp", 90))));
        Assert.Empty(engine.ActiveLevels());
    }

    [Fact]
    public void Cooldown_suppresses_repeat_events_but_state_stays_active()
    {
        var engine = new AlertEngine(new[] { Hot(sustain: 0, cooldown: 600) });
        Assert.Single(engine.Evaluate(S(0, ("temp", 90))));
        engine.Evaluate(S(1, ("temp", 70)));
        Assert.Empty(engine.Evaluate(S(100, ("temp", 90))));
        Assert.True(engine.ActiveLevels().ContainsKey("temp"));
        engine.Evaluate(S(101, ("temp", 70)));
        Assert.Single(engine.Evaluate(S(700, ("temp", 90))));
    }

    [Fact]
    public void Missing_sensor_never_fires()
    {
        var engine = new AlertEngine(new[] { Hot(sustain: 0) });
        Assert.Empty(engine.Evaluate(S(0, ("other", 100))));
    }

    [Fact]
    public void Flag_rule_fires_immediately_as_throttle()
    {
        var rule = AlertRule.Defaults().Single(r => r.Id == "gpu-thermal-throttle");
        var engine = new AlertEngine(new[] { rule });
        var e = Assert.Single(engine.Evaluate(S(0, (SensorKeys.GpuThrottleThermal, 1))));
        Assert.Equal(EventKinds.Throttle, e.Kind);
    }

    [Fact]
    public void Fan_losing_ground_needs_full_window_of_rising_temperature()
    {
        var rule = AlertRule.Defaults().Single(r => r.Id == "fan-losing");
        var engine = new AlertEngine(new[] { rule });
        for (var t = 0; t < 110; t += 10)
            Assert.Empty(engine.Evaluate(S(t, (SensorKeys.GpuFanPct, 95), (SensorKeys.GpuTempCore, 70 + t / 10.0))));
        var e = Assert.Single(engine.Evaluate(S(120, (SensorKeys.GpuFanPct, 95), (SensorKeys.GpuTempCore, 82))));
        Assert.Equal(EventKinds.Trend, e.Kind);
        Assert.Equal(SensorKeys.GpuTempCore, e.SensorKey);
    }

    [Fact]
    public void Fan_losing_ground_ignores_stable_temperature()
    {
        var rule = AlertRule.Defaults().Single(r => r.Id == "fan-losing");
        var engine = new AlertEngine(new[] { rule });
        for (var t = 0; t <= 200; t += 10)
            Assert.Empty(engine.Evaluate(S(t, (SensorKeys.GpuFanPct, 95), (SensorKeys.GpuTempCore, 75))));
    }

    [Fact]
    public void Critical_outranks_warning_for_same_sensor()
    {
        var rules = AlertRule.Defaults().Where(r => r.Id.StartsWith("gpu-mem")).ToList();
        var engine = new AlertEngine(rules);
        engine.Evaluate(S(0, (SensorKeys.GpuTempMemory, 101)));
        engine.Evaluate(S(30, (SensorKeys.GpuTempMemory, 101)));
        Assert.Equal(Severity.Critical, engine.ActiveLevels()[SensorKeys.GpuTempMemory]);
    }
}
