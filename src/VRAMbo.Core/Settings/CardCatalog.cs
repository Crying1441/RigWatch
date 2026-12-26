using System.Text.RegularExpressions;
using VRAMbo.Core.Model;

namespace VRAMbo.Core.Settings;

/// <param name="Why">What the reading is good for, when its name doesn't say.</param>
public sealed record CardChoice(string Key, string Group, string? Why);

/// <summary>
/// Which readings are offered as dashboard cards: one card for each question. A percentage of something already shown
/// against its maximum, a limit that never changes and other detail for specialists stay in History and alerts.
/// </summary>
public static partial class CardCatalog
{
    private const string Models = "Models", Card = "Graphics card", System = "CPU and memory", Drives = "Drives";

    private static readonly (string Key, string Group, string? Why)[] Fixed =
    {
        (SensorKeys.LlmSpeed, Models, "Speed of the latest reply. The card appears after your first one."),
        (SensorKeys.GpuVramLlm, Models, "Your models' share of the VRAM in use"),
        (SensorKeys.GpuVramSpill, Models, "Above 0, the model didn't fit in VRAM and replies slow down"),
    };

    private static readonly (string Suffix, string? Why)[] Gpu =
    {
        ("temp.core", null),
        ("temp.hotspot", "The hottest point on the chip"),
        ("temp.memory", "The VRAM chips, often hotter than the core"),
        ("vram.used", "By every program, out of what the card has"),
        ("load.core", null),
        ("power.board", "Out of the card's power limit"),
        ("fan.pct", null),
        // Only for cards that don't report a percentage.
        ("fan.rpm", null),
        ("clock.core", null),
    };

    private static readonly (string Key, string Group, string? Why)[] Rest =
    {
        (SensorKeys.CpuLoadTotal, System, null),
        (SensorKeys.CpuTempPackage, System, null),
        // Only for processors that don't report the whole package.
        (SensorKeys.CpuTempHottest, System, null),
        (SensorKeys.CpuPowerPackage, System, null),
        (SensorKeys.RamUsed, System, "Out of what is installed"),
        (SensorKeys.RamCommit, System, "RAM plus page file that programs have reserved. When it is full, models fail to load."),
    };

    /// <summary>Cards this PC can fill, in the order they are listed. Token speed is offered before there is one.</summary>
    public static IReadOnlyList<CardChoice> Offer(IReadOnlyCollection<SensorInfo> sensors, bool readsTokenSpeed)
    {
        var known = sensors.Select(s => s.Key).ToHashSet();
        var result = Fixed.Where(c => c.Key == SensorKeys.LlmSpeed ? readsTokenSpeed : known.Contains(c.Key))
            .Select(c => new CardChoice(c.Key, c.Group, c.Why)).ToList();

        var gpus = sensors.Select(s => (Match: GpuKey().Match(s.Key), s.Hardware)).Where(g => g.Match.Success)
            .GroupBy(g => int.Parse(g.Match.Groups[1].Value)).OrderBy(g => g.Key);
        foreach (var gpu in gpus)
        {
            var group = gpu.Key == 0 ? Card : gpu.Select(g => g.Hardware).FirstOrDefault(h => h.Length > 0) ?? $"{Card} {gpu.Key + 1}";
            result.AddRange(Gpu.Select(g => (Key: $"gpu{gpu.Key}.{g.Suffix}", g.Suffix, g.Why))
                .Where(g => known.Contains(g.Key) && !(g.Suffix == "fan.rpm" && known.Contains($"gpu{gpu.Key}.fan.pct")))
                .Select(g => new CardChoice(g.Key, group, g.Why)));
        }
        result.AddRange(Rest.Where(c => known.Contains(c.Key) && !(c.Key == SensorKeys.CpuTempHottest && known.Contains(SensorKeys.CpuTempPackage)))
            .Select(c => new CardChoice(c.Key, c.Group, c.Why)));
        result.AddRange(sensors.Where(s => s.Key.StartsWith("storage", StringComparison.Ordinal) && s.Category == SensorCategory.Temperature)
            .OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => new CardChoice(s.Key, Drives, null)));
        return result;
    }

    /// <summary>A name in everyday words for a card without room to explain itself, or null to use the sensor's own.</summary>
    public static string? PlainName(string key) => key switch
    {
        SensorKeys.GpuTempCore => "GPU temperature",
        SensorKeys.GpuTempMemory => "GPU memory temperature",
        SensorKeys.GpuTempHotspot => "GPU hottest point",
        SensorKeys.GpuLoadCore => "GPU load",
        SensorKeys.GpuFanPct or SensorKeys.GpuFanRpm => "GPU fan",
        SensorKeys.CpuTempPackage or SensorKeys.CpuTempHottest => "CPU temperature",
        SensorKeys.RamUsed => "RAM",
        _ => null,
    };

    /// <summary>
    /// True for a reading that had a card before 2.4. <paramref name="replacement"/> is the card that shows the same
    /// thing, or null when there is none.
    /// </summary>
    public static bool IsRetired(string key, out string? replacement)
    {
        replacement = null;
        if (key.StartsWith("board.temp.", StringComparison.Ordinal))
            return true;
        var gpu = GpuKey().Match(key);
        var suffix = gpu.Success ? key[gpu.Length..] : key;
        var same = suffix switch
        {
            "vram.pct" or "vram.free" when gpu.Success => "vram.used",
            "power.pct" or "power.limit" when gpu.Success => "power.board",
            "load.llm" when gpu.Success => "load.core",
            "clock.mem" or "load.memctrl" or "vram.shared" or "temp.delta" when gpu.Success => "",
            SensorKeys.RamPct => SensorKeys.RamUsed,
            SensorKeys.RamCommitPct => SensorKeys.RamCommit,
            SensorKeys.CpuLoadPCores or SensorKeys.CpuLoadECores => SensorKeys.CpuLoadTotal,
            SensorKeys.CpuTempPCoreAvg or SensorKeys.CpuTempECoreAvg => SensorKeys.CpuTempPackage,
            _ => null,
        };
        if (same is { Length: > 0 })
            replacement = gpu.Value + same;
        return same != null;
    }

    /// <summary>Takes retired cards off a dashboard. Where one was on, the card that shows the same thing takes its place.</summary>
    internal static void Retire(List<DashboardCard> cards)
    {
        for (var i = 0; i < cards.Count; i++)
        {
            if (!IsRetired(cards[i].Key, out var replacement))
                continue;
            var wasOn = cards[i].Visible;
            var other = cards.FirstOrDefault(c => c.Key == replacement);
            if (!wasOn || replacement == null || other is { Visible: true })
            {
                cards.RemoveAt(i--);
                continue;
            }
            cards[i] = new DashboardCard { Key = replacement };
            if (other != null && cards.IndexOf(other) is var at)
            {
                cards.RemoveAt(at);
                if (at < i)
                    i--;
            }
        }
    }

    [GeneratedRegex(@"^gpu(\d{1,2})\.")]
    private static partial Regex GpuKey();
}
