using VRAMbo.Core.Model;
using VRAMbo.Core.Settings;

namespace VRAMbo.Core.Tests;

public sealed class CardCatalogTests
{
    private static SensorInfo S(string key, string hardware = "Card", SensorCategory category = SensorCategory.Load) => new(key, key, "", hardware, category);

    /// <summary>Everything an NVIDIA card without a hotspot sensor and a PC without CPU temperatures report.</summary>
    private static readonly SensorInfo[] TypicalPc = new[]
    {
        SensorKeys.CpuLoadECores, SensorKeys.CpuLoadPCores, SensorKeys.CpuLoadTotal, SensorKeys.GpuClockCore, SensorKeys.GpuClockMem, SensorKeys.GpuEnergyTotal,
        SensorKeys.GpuFanPct, SensorKeys.GpuFanRpm, SensorKeys.GpuLoadCore, SensorKeys.GpuLoadLlm, SensorKeys.GpuLoadMemCtrl, SensorKeys.GpuPcieGen, SensorKeys.GpuPcieWidth,
        SensorKeys.GpuPower, SensorKeys.GpuPowerLimit, SensorKeys.GpuPowerPct, SensorKeys.GpuTempCore, SensorKeys.GpuTempMemory, SensorKeys.GpuThrottleThermal,
        SensorKeys.GpuVramLlmApp + "LM Studio", SensorKeys.GpuVramProgram + "chrome", SensorKeys.GpuVramFree, SensorKeys.GpuVramLlm, SensorKeys.GpuVramPct,
        SensorKeys.GpuVramShared, SensorKeys.GpuVramSpill, SensorKeys.GpuVramTotal, SensorKeys.GpuVramUsed, SensorKeys.LlmIdleMinutes, SensorKeys.RamCommit,
        SensorKeys.RamCommitLimit, SensorKeys.RamCommitPct, SensorKeys.RamInstalled, SensorKeys.RamPct, SensorKeys.RamTotal, SensorKeys.RamUsed,
    }.Select(k => S(k)).ToArray();

    [Fact]
    public void Each_question_gets_one_card()
    {
        Assert.Equal(new[]
        {
            SensorKeys.LlmSpeed, SensorKeys.GpuVramLlm, SensorKeys.GpuVramSpill,
            SensorKeys.GpuTempCore, SensorKeys.GpuTempMemory, SensorKeys.GpuVramUsed, SensorKeys.GpuLoadCore, SensorKeys.GpuPower, SensorKeys.GpuFanPct, SensorKeys.GpuClockCore,
            SensorKeys.CpuLoadTotal, SensorKeys.RamUsed, SensorKeys.RamCommit,
        }, CardCatalog.Offer(TypicalPc, readsTokenSpeed: true).Select(c => c.Key));
        Assert.DoesNotContain(CardCatalog.Offer(TypicalPc, readsTokenSpeed: false), c => c.Key == SensorKeys.LlmSpeed);
    }

    [Fact]
    public void Nothing_that_is_offered_counts_as_retired()
    {
        var all = TypicalPc.Concat(new[] { SensorKeys.GpuTempHotspot }.Select(k => S(k))).ToList();
        var offered = CardCatalog.Offer(all, true);
        Assert.Equal(14, offered.Count);
        Assert.All(offered, c => Assert.False(CardCatalog.IsRetired(c.Key, out _), c.Key));
        Assert.All(AppSettings.DefaultCards(), c => Assert.False(CardCatalog.IsRetired(c.Key, out _), c.Key));
        // And a replacement must be a card that exists.
        foreach (var s in all)
            if (CardCatalog.IsRetired(s.Key, out var replacement) && replacement != null)
                Assert.Contains(offered, c => c.Key == replacement);
    }

    [Fact]
    public void Lesser_readings_step_in_when_the_better_one_is_missing()
    {
        string[] Offer(params string[] keys) => CardCatalog.Offer(keys.Select(k => S(k)).ToList(), false).Select(c => c.Key).ToArray();
        Assert.Equal(new[] { SensorKeys.GpuFanRpm }, Offer(SensorKeys.GpuFanRpm));
        Assert.Equal(new[] { SensorKeys.GpuFanPct }, Offer(SensorKeys.GpuFanRpm, SensorKeys.GpuFanPct));
        Assert.Empty(Offer());
    }

    [Fact]
    public void A_second_graphics_card_gets_the_same_cards_under_its_own_name()
    {
        var offered = CardCatalog.Offer(new[] { S("gpu0.vram.used", "RTX 5070 Ti"), S("gpu1.vram.used", "Radeon 890M"), S("gpu1.vram.pct", "Radeon 890M"), S("gpu1.fan.rpm", "Radeon 890M") }, false);
        Assert.Equal(new[] { ("gpu0.vram.used", "Graphics card"), ("gpu1.vram.used", "Radeon 890M"), ("gpu1.fan.rpm", "Radeon 890M") }, offered.Select(c => (c.Key, c.Group)));
        Assert.True(CardCatalog.IsRetired("gpu1.vram.pct", out var replacement));
        Assert.Equal("gpu1.vram.used", replacement);
    }

    [Fact]
    public void A_retired_card_goes_quietly_when_its_replacement_is_already_there()
    {
        var s = new AppSettings();
        s.DashboardCards.Add(new DashboardCard { Key = SensorKeys.GpuVramPct });
        s.DashboardCards.Add(new DashboardCard { Key = SensorKeys.GpuVramLlm, Visible = false });
        var before = s.DashboardCards.Where(c => c.Key != SensorKeys.GpuVramPct).Select(c => (c.Key, c.Visible)).ToList();
        s.Normalize();
        Assert.Equal(before, s.DashboardCards.Select(c => (c.Key, c.Visible)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_retired_card_hands_its_place_to_a_hidden_replacement(bool replacementFirst)
    {
        var old = new DashboardCard { Key = SensorKeys.RamPct };
        var hidden = new DashboardCard { Key = SensorKeys.RamUsed, Visible = false };
        var cards = new List<DashboardCard> { new() { Key = "a" }, replacementFirst ? hidden : old, new() { Key = "b" }, replacementFirst ? old : hidden, new() { Key = "c" } };
        CardCatalog.Retire(cards);
        Assert.Equal(replacementFirst ? new[] { "a", "b", SensorKeys.RamUsed, "c" } : new[] { "a", SensorKeys.RamUsed, "b", "c" }, cards.Select(c => c.Key));
        Assert.All(cards, c => Assert.True(c.Visible));
    }

    [Fact]
    public void Two_retired_cards_with_the_same_replacement_leave_one()
    {
        var cards = new[] { SensorKeys.CpuLoadPCores, SensorKeys.CpuLoadECores, SensorKeys.GpuClockMem, "board.temp.vrm" }.Select(k => new DashboardCard { Key = k }).ToList();
        cards.Add(new DashboardCard { Key = SensorKeys.GpuVramFree, Visible = false });
        CardCatalog.Retire(cards);
        Assert.Equal(new[] { SensorKeys.CpuLoadTotal }, cards.Select(c => c.Key));
    }

    [Fact]
    public void Readings_that_need_admin_rights_are_gone_after_upgrading()
    {
        string[] gone = [SensorKeys.CpuTempPackage, SensorKeys.CpuTempHottest, SensorKeys.CpuTempPCoreAvg, SensorKeys.CpuPowerPackage, "board.temp.vrm", "storage0.temp"];
        // Old history still knows them, so they must not be offered because of that.
        Assert.Empty(CardCatalog.Offer(gone.Select(k => S(k)).ToList(), false));
        var s = new AppSettings();
        var (cards, rules) = (s.DashboardCards.Count, s.AlertRules.Count);
        s.DashboardCards.AddRange(gone.Select(k => new DashboardCard { Key = k }));
        s.AlertRules.AddRange(gone.Select(k => new VRAMbo.Core.Rules.AlertRule { Id = k, SensorKey = k }));
        s.Normalize();
        Assert.Equal((cards, rules), (s.DashboardCards.Count, s.AlertRules.Count));
        Assert.Contains(s.DashboardCards, c => c.Key == SensorKeys.CpuLoadTotal);
        Assert.False(SensorKeys.IsDiscontinued(SensorKeys.CpuLoadTotal));
    }

    [Fact]
    public void Someone_upgrading_gets_the_token_speed_card_once()
    {
        var s = new AppSettings();
        s.DashboardCards.RemoveAll(c => c.Key == SensorKeys.LlmSpeed);
        s.Normalize();
        Assert.True(Assert.Single(s.DashboardCards, c => c.Key == SensorKeys.LlmSpeed).Visible);
        s.DashboardCards.Single(c => c.Key == SensorKeys.LlmSpeed).Visible = false;
        s.Normalize();
        Assert.False(Assert.Single(s.DashboardCards, c => c.Key == SensorKeys.LlmSpeed).Visible);
    }
}
