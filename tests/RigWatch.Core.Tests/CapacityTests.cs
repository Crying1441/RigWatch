using RigWatch.Core.Model;
using RigWatch.Core.Sensors;

namespace RigWatch.Core.Tests;

public class CapacityTests
{
    [Fact]
    public void Vram_is_measured_against_the_card_not_the_recent_peak()
    {
        // The numbers an RTX 5070 Ti reports with a 9B model loaded.
        var values = new Dictionary<string, double> { [SensorKeys.GpuVramUsed] = 9.94, [SensorKeys.GpuVramTotal] = 16303 / 1024.0 };
        var c = SensorCapacity.For(SensorKeys.GpuVramUsed, values)!.Value;
        Assert.Equal(16, c.Nominal);
        Assert.Equal(15.92, c.Total, 2);
    }

    [Fact]
    public void Ram_shows_installed_size_but_keeps_usable_size_for_percentages()
    {
        var values = new Dictionary<string, double> { [SensorKeys.RamUsed] = 39, [SensorKeys.RamTotal] = 63.75, [SensorKeys.RamInstalled] = 64 };
        Assert.Equal(new SensorCapacity(63.75, 64), SensorCapacity.For(SensorKeys.RamUsed, values));
        values.Remove(SensorKeys.RamInstalled);
        Assert.Equal(new SensorCapacity(63.75, 63.75), SensorCapacity.For(SensorKeys.RamUsed, values));
    }

    [Fact]
    public void Each_gpu_uses_its_own_total()
    {
        var values = new Dictionary<string, double> { [SensorKeys.GpuVramTotal] = 16, ["gpu1.vram.total"] = 24 };
        Assert.Equal(24, SensorCapacity.For("gpu1.vram.used", values)!.Value.Total);
    }

    [Theory]
    [InlineData(SensorKeys.GpuTempCore)]
    [InlineData(SensorKeys.RamPct)]
    [InlineData(SensorKeys.GpuVramFree)]
    public void Readings_without_a_maximum_have_none(string key) =>
        Assert.Null(SensorCapacity.For(key, new Dictionary<string, double> { [SensorKeys.GpuVramTotal] = 16, [SensorKeys.RamTotal] = 64 }));

    [Theory]
    [InlineData(15.92, 16)]
    [InlineData(11.99, 12)]
    [InlineData(23.99, 24)]
    [InlineData(10.5, 10.5)] // Not close to a whole size: leave it alone.
    public void Nominal_size_snaps_only_when_close(double reported, double expected) =>
        Assert.Equal(expected, SensorCapacity.NominalSize(reported), 3);

    private static GpuProcess P(string name, double dedicated, double shared, double? load, bool llm) => new(1, name, dedicated, shared, load, llm ? "LM Studio" : null);

    private static Dictionary<string, double> Llm(double vramPct, params GpuProcess[] processes)
    {
        var values = new Dictionary<string, double> { [SensorKeys.GpuVramPct] = vramPct };
        GpuProcessSource.AddLlmReadings(processes, values);
        return values;
    }

    [Fact]
    public void Runtime_windows_are_not_mistaken_for_a_loaded_model()
    {
        var v = Llm(62, P("llama-server", 7.6, 0.2, 80, true), P("LM Studio", 0.1, 0, 10, true), P("game", 3, 0, 40, false));
        Assert.Equal(7.6, v[SensorKeys.GpuVramLlm], 6);
        Assert.Equal(80, v[SensorKeys.GpuLoadLlm], 6);
        Assert.Equal(0, v[SensorKeys.GpuVramSpill]);
    }

    [Fact]
    public void Shared_memory_counts_as_overflow_only_when_the_card_is_full()
    {
        var p = P("llama-server", 15, 4, 20, true);
        Assert.Equal(0, Llm(70, p)[SensorKeys.GpuVramSpill]);
        Assert.Equal(4, Llm(97, p)[SensorKeys.GpuVramSpill]);
    }

    [Fact]
    public void Llm_load_is_absent_when_the_driver_cannot_attribute_it() =>
        Assert.False(Llm(50, P("llama-server", 7, 0, null, true)).ContainsKey(SensorKeys.GpuLoadLlm));

    [Fact]
    public void Process_id_is_read_from_counter_instance_names()
    {
        Assert.Equal(39748, GpuProcessSource.PidOf("pid_39748_luid_0x00000000_0x00015D13_phys_0"));
        Assert.Null(GpuProcessSource.PidOf("luid_0x00000000_0x00015D13_phys_0"));
    }
}
