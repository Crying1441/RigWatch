using RigWatch.Core.Model;
using RigWatch.Core.Settings;

namespace RigWatch.Core.Tests;

public sealed class HistoryCatalogTests
{
    private static readonly Dictionary<string, SensorInfo> Sensors = new (string Key, string Unit, SensorCategory Category)[]
    {
        (SensorKeys.GpuTempCore, "°C", SensorCategory.Temperature), (SensorKeys.GpuTempMemory, "°C", SensorCategory.Temperature),
        (SensorKeys.GpuLoadCore, "%", SensorCategory.Load), (SensorKeys.GpuLoadMemCtrl, "%", SensorCategory.Load), (SensorKeys.GpuLoadLlm, "%", SensorCategory.Load),
        (SensorKeys.GpuClockCore, "MHz", SensorCategory.Clock), (SensorKeys.GpuClockMem, "MHz", SensorCategory.Clock),
        (SensorKeys.GpuFanPct, "%", SensorCategory.Fan), (SensorKeys.GpuFanRpm, "RPM", SensorCategory.Fan),
        (SensorKeys.GpuPower, "W", SensorCategory.Power), (SensorKeys.GpuPowerPct, "%", SensorCategory.Power), (SensorKeys.GpuPowerLimit, "W", SensorCategory.Power),
        (SensorKeys.GpuVramUsed, "GB", SensorCategory.Memory), (SensorKeys.GpuVramPct, "%", SensorCategory.Memory), (SensorKeys.GpuVramFree, "GB", SensorCategory.Memory),
        (SensorKeys.GpuVramTotal, "GB", SensorCategory.Info), (SensorKeys.GpuVramLlm, "GB", SensorCategory.Memory), (SensorKeys.GpuVramShared, "GB", SensorCategory.Memory),
        (SensorKeys.GpuVramSpill, "GB", SensorCategory.Memory), (SensorKeys.GpuVramProgram + "chrome", "GB", SensorCategory.Memory),
        (SensorKeys.GpuThrottleThermal, "flag", SensorCategory.Flag), (SensorKeys.GpuThrottlePower, "flag", SensorCategory.Flag),
        (SensorKeys.GpuThrottleHw, "flag", SensorCategory.Flag), (SensorKeys.GpuThrottleMask, "bits", SensorCategory.Flag),
        (SensorKeys.GpuPcieGen, "", SensorCategory.Info), (SensorKeys.GpuPcieWidth, "x", SensorCategory.Info), (SensorKeys.GpuEnergyTotal, "Wh", SensorCategory.Info),
        (SensorKeys.CpuLoadTotal, "%", SensorCategory.Load), (SensorKeys.CpuLoadPCores, "%", SensorCategory.Load), (SensorKeys.CpuLoadECores, "%", SensorCategory.Load),
        (SensorKeys.RamUsed, "GB", SensorCategory.Memory), (SensorKeys.RamPct, "%", SensorCategory.Memory), (SensorKeys.RamTotal, "GB", SensorCategory.Info),
        (SensorKeys.RamInstalled, "GB", SensorCategory.Info), (SensorKeys.RamCommit, "GB", SensorCategory.Memory), (SensorKeys.RamCommitPct, "%", SensorCategory.Memory),
        (SensorKeys.RamCommitLimit, "GB", SensorCategory.Info), (SensorKeys.LlmIdleMinutes, "min", SensorCategory.Info), (SensorKeys.LlmSpeed, "tok/s", SensorCategory.Info),
    }.ToDictionary(s => s.Key, s => new SensorInfo(s.Key, s.Key, s.Unit, "", s.Category));

    private static readonly HashSet<string> Known = Sensors.Keys.ToHashSet();

    private static string[] In(HistoryPlace place) => Known.Where(k => HistoryCatalog.PlaceOf(k, Known) == place).OrderBy(k => k, StringComparer.Ordinal).ToArray();

    [Fact]
    public void The_list_has_one_entry_for_each_line()
    {
        Assert.Equal(new[]
        {
            SensorKeys.CpuLoadTotal, SensorKeys.GpuClockCore, SensorKeys.GpuFanPct, SensorKeys.GpuLoadCore, SensorKeys.GpuPower, SensorKeys.GpuTempCore, SensorKeys.GpuTempMemory,
            SensorKeys.GpuThrottlePower, SensorKeys.GpuThrottleThermal, SensorKeys.GpuVramLlm, SensorKeys.GpuVramSpill, SensorKeys.GpuVramUsed, SensorKeys.LlmSpeed,
            SensorKeys.RamCommit, SensorKeys.RamUsed,
        }, In(HistoryPlace.Listed));
        Assert.Equal(new[]
        {
            SensorKeys.CpuLoadECores, SensorKeys.CpuLoadPCores, SensorKeys.GpuClockMem, SensorKeys.GpuLoadLlm, SensorKeys.GpuLoadMemCtrl, SensorKeys.GpuThrottleHw,
            SensorKeys.GpuVramShared, SensorKeys.LlmIdleMinutes,
        }, In(HistoryPlace.Detail));
    }

    [Fact]
    public void Every_stand_in_is_itself_listed()
    {
        foreach (var key in Known)
            if (HistoryCatalog.ListedAs(key, Known) is var other && other != key)
                Assert.Equal(HistoryPlace.Listed, HistoryCatalog.PlaceOf(other, Known));
    }

    [Fact]
    public void A_reading_without_its_better_twin_is_listed()
    {
        Assert.Equal(HistoryPlace.Listed, HistoryCatalog.PlaceOf(SensorKeys.GpuFanRpm, new HashSet<string> { SensorKeys.GpuFanRpm }));
        Assert.Equal(HistoryPlace.Listed, HistoryCatalog.PlaceOf(SensorKeys.CpuTempHottest, new HashSet<string> { SensorKeys.CpuTempHottest }));
        Assert.Equal(HistoryPlace.Detail, HistoryCatalog.PlaceOf(SensorKeys.CpuTempHottest, new HashSet<string> { SensorKeys.CpuTempHottest, SensorKeys.CpuTempPackage }));
        Assert.Equal(HistoryPlace.Detail, HistoryCatalog.PlaceOf("board.temp.vrm", Known));
        // Anything added later shows up until someone decides otherwise.
        Assert.Equal(HistoryPlace.Listed, HistoryCatalog.PlaceOf("storage0.temp", Known));
        Assert.Equal("gpu1.vram.used", HistoryCatalog.ListedAs("gpu1.vram.pct", new HashSet<string> { "gpu1.vram.used" }));
        Assert.Equal("gpux.vram.pct", HistoryCatalog.ListedAs("gpux.vram.pct", new HashSet<string> { "gpux.vram.used" }));
    }

    private static string[] Draw(params string[] keys) => HistoryCatalog.Draw(keys, Sensors).ToArray();

    [Fact]
    public void Memory_is_drawn_in_gigabytes_until_it_shares_the_axis()
    {
        Assert.Equal(new[] { SensorKeys.GpuVramUsed }, Draw(SensorKeys.GpuVramUsed));
        Assert.Equal(new[] { SensorKeys.GpuVramUsed, SensorKeys.RamUsed }, Draw(SensorKeys.GpuVramUsed, SensorKeys.RamUsed));
        Assert.Equal(new[] { SensorKeys.GpuVramUsed, SensorKeys.GpuTempCore, SensorKeys.GpuThrottlePower }, Draw(SensorKeys.GpuVramUsed, SensorKeys.GpuTempCore, SensorKeys.GpuThrottlePower));
        Assert.Equal(new[] { SensorKeys.GpuVramPct, SensorKeys.GpuPower }, Draw(SensorKeys.GpuVramUsed, SensorKeys.GpuPower));
        Assert.Equal(new[] { SensorKeys.RamPct, SensorKeys.RamCommitPct, SensorKeys.CpuLoadTotal }, Draw(SensorKeys.RamUsed, SensorKeys.RamCommit, SensorKeys.CpuLoadTotal));
        // Two amounts of memory are never split over two units.
        Assert.Equal(new[] { SensorKeys.GpuVramUsed, SensorKeys.GpuVramLlm, SensorKeys.GpuLoadCore }, Draw(SensorKeys.GpuVramUsed, SensorKeys.GpuVramLlm, SensorKeys.GpuLoadCore));
    }

    [Fact]
    public void Saved_views_and_events_draw_what_they_ask_for()
    {
        foreach (var view in AppSettings.DefaultViews())
            Assert.Equal(view.Keys, Draw(view.Keys.ToArray()));
        Assert.Equal(new[] { SensorKeys.GpuVramPct }, Draw(SensorKeys.GpuVramPct));
        Assert.Equal(new[] { SensorKeys.GpuVramPct, SensorKeys.GpuLoadCore }, Draw(SensorKeys.GpuVramPct, SensorKeys.GpuVramUsed, SensorKeys.GpuLoadCore));
        Assert.Empty(Draw());
    }
}
