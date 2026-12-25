using LibreHardwareMonitor.Hardware;
using RigWatch.Core.Model;
using RigWatch.Core.Sensors;

namespace RigWatch.Core.Tests;

public class GpuVendorTests
{
    private static GpuAdapter A(string name, GpuVendor vendor, double own, double shared = 16) => new(name, vendor, own, shared, $"luid_{name}");

    private static readonly GpuAdapter Rtx = A("NVIDIA GeForce RTX 5070 Ti", GpuVendor.Nvidia, 15.9);
    private static readonly GpuAdapter Rx = A("AMD Radeon RX 9070 XT", GpuVendor.Amd, 15.9);
    private static readonly GpuAdapter Arc = A("Intel(R) Arc(TM) B580 Graphics", GpuVendor.Intel, 11.9);
    private static readonly GpuAdapter Uhd = A("Intel(R) UHD Graphics 770", GpuVendor.Intel, 0.125);
    private static readonly GpuAdapter RyzenGraphics = A("AMD Radeon(TM) Graphics", GpuVendor.Amd, 2);
    private static readonly GpuAdapter Laptop = A("AMD Radeon 780M Graphics", GpuVendor.Amd, 4);
    private static readonly GpuAdapter StrixHalo = A("AMD Radeon(TM) 8060S Graphics", GpuVendor.Amd, 96);

    [Fact]
    public void Integrated_graphics_are_told_apart_from_cards()
    {
        Assert.All(new[] { Uhd, RyzenGraphics, Laptop, A("Intel(R) Arc(TM) 140V GPU", GpuVendor.Intel, 0.1) }, a => Assert.True(a.IsIntegrated, a.Name));
        Assert.All(new[] { Rtx, Rx, Arc, StrixHalo, A("AMD Radeon RX 6400", GpuVendor.Amd, 4) }, a => Assert.False(a.IsIntegrated, a.Name));
    }

    [Fact]
    public void The_card_is_the_main_gpu_and_integrated_graphics_only_stand_in_without_one()
    {
        static string Names(IReadOnlyList<GpuSlot> s) => string.Join(", ", s.Select(x => $"{x.Prefix}={x.Adapter.Name}"));
        Assert.Equal($"gpu0={Rx.Name}", Names(GpuAdapters.Choose(new[] { RyzenGraphics, Rx }, 0)));
        Assert.Equal($"gpu0={Uhd.Name}", Names(GpuAdapters.Choose(new[] { Uhd }, 0)));
        Assert.Equal("", Names(GpuAdapters.Choose(new[] { Rtx, Uhd }, 1)));
        Assert.Equal($"gpu1={Arc.Name}", Names(GpuAdapters.Choose(new[] { Rtx, Arc }, 1)));
        Assert.Equal($"gpu0={Rtx.Name}", Names(GpuAdapters.Choose(new[] { Rtx }, 0)));
    }

    [Fact]
    public void Hardware_is_matched_to_the_adapter_without_guessing()
    {
        var slots = GpuAdapters.Choose(new[] { Rx }, 0);
        var none = Array.Empty<GpuSlot?>();
        Assert.Same(slots[0], LhmSource.MatchSlot("AMD Radeon RX 9070 XT", GpuVendor.Amd, slots, none));
        Assert.Same(slots[0], LhmSource.MatchSlot("Radeon RX 9070 XT", GpuVendor.Amd, slots, none));
        // The processor's graphics must not fill the card's place when the driver lists them first.
        Assert.Null(LhmSource.MatchSlot("AMD Radeon(TM) Graphics", GpuVendor.Amd, slots, none));
        Assert.Null(LhmSource.MatchSlot("AMD Radeon RX 9070 XT", GpuVendor.Amd, slots, slots));
        Assert.Null(LhmSource.MatchSlot("Intel(R) Arc(TM) B580 Graphics", GpuVendor.Intel, slots, none));
    }

    private static Dictionary<string, double> Map(GpuAdapter? adapter, params (SensorType, string, float?)[] sensors) =>
        LhmSource.MapGpu(sensors, adapter == null ? null : new GpuSlot("gpu0", adapter)).ToDictionary(r => r.Key, r => Math.Round(r.Value, 3));

    [Fact]
    public void Amd_card_readings()
    {
        var r = Map(Rx,
            (SensorType.Temperature, "GPU Core", 61), (SensorType.Temperature, "GPU Memory", 84), (SensorType.Temperature, "GPU Hot Spot", 79),
            (SensorType.Temperature, "GPU VR SoC", 0), (SensorType.Clock, "GPU Core", 2900), (SensorType.Clock, "GPU Memory", 2518),
            (SensorType.Load, "GPU Core", 97), (SensorType.Load, "GPU Memory", 60), (SensorType.Fan, "GPU Fan", 0), (SensorType.Control, "GPU Fan", 0),
            (SensorType.Power, "GPU Core", 200), (SensorType.Power, "GPU Package", 304),
            (SensorType.SmallData, "GPU Memory Used", 8192), (SensorType.SmallData, "GPU Memory Total", 16384), (SensorType.SmallData, "GPU Memory Free", null));
        Assert.Equal((61, 84, 79), (r["temp.core"], r["temp.memory"], r["temp.hotspot"]));
        Assert.Equal((304, 97, 2900, 0, 0), (r["power.board"], r["load.core"], r["clock.core"], r["fan.rpm"], r["fan.pct"]));
        Assert.Equal((8, 16, 8, 50), (r["vram.used"], r["vram.total"], r["vram.free"], r["vram.pct"]));
    }

    [Fact]
    public void Intel_card_uses_whole_card_power_and_skips_missing_temperatures()
    {
        var r = Map(Arc,
            (SensorType.Temperature, "GPU Core", 55), (SensorType.Temperature, "GPU Memory", 0), (SensorType.Power, "GPU Package", 120),
            (SensorType.Power, "GPU Total", 165), (SensorType.Load, "GPU Core", 88), (SensorType.Fan, "GPU Fan 1", 900), (SensorType.Fan, "GPU Fan 2", 1100),
            (SensorType.SmallData, "GPU Memory Used", 6144));
        Assert.Equal((165, 88, 1100, 6), (r["power.board"], r["load.core"], r["fan.rpm"], r["vram.used"]));
        Assert.Equal(11.9, r["vram.total"]);
        Assert.False(r.ContainsKey("temp.memory"));
    }

    [Fact]
    public void Integrated_graphics_leave_memory_to_the_windows_counters()
    {
        var r = Map(Uhd, (SensorType.Power, "GPU Power", 9), (SensorType.SmallData, "D3D Shared Memory Used", 900), (SensorType.SmallData, "D3D Dedicated Memory Used", 100));
        Assert.Equal(new[] { "power.board" }, r.Keys);
        Assert.Equal(16.125, Uhd.UsableGb);
    }

    [Fact]
    public void Engine_counters_give_load_like_task_manager()
    {
        var loads = GpuProcessSource.LoadByProcess(new[]
        {
            ("pid_10_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 10d), ("pid_10_luid_0x0_0x1_phys_0_eng_5_engtype_Compute", 70d),
            ("pid_20_luid_0x0_0x1_phys_0_eng_5_engtype_Compute", 25d), ("pid_20_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 5d),
        }, out var total);
        Assert.Equal((70, 25, 95), (loads[10], loads[20], total));
    }

    [Fact]
    public void Windows_totals_only_fill_in_what_the_driver_left_out()
    {
        var values = new Dictionary<string, double>();
        GpuProcessSource.AddMemoryTotals(4, 16, values);
        Assert.Equal((4, 16, 12, 25), (values[SensorKeys.GpuVramUsed], values[SensorKeys.GpuVramTotal], values[SensorKeys.GpuVramFree], values[SensorKeys.GpuVramPct]));
        GpuProcessSource.AddMemoryTotals(9, 10, values);
        Assert.Equal(4, values[SensorKeys.GpuVramUsed]);
    }
}
