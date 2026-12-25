using System.Windows.Media;
using RigWatch.Core.Model;
using SpColor = ScottPlot.Color;

namespace RigWatch.App.Theme;

/// <summary>Shared colors so every sensor has the same accent on cards, legends and charts.</summary>
public static class Palette
{
    public static readonly Color Background = Hex("#0F1115");
    public static readonly Color Card = Hex("#171A21");
    public static readonly Color Border = Hex("#262B36");
    public static readonly Color Grid = Hex("#222733");
    public static readonly Color Text = Hex("#E6E8EE");
    public static readonly Color TextSecondary = Hex("#9AA3B2");
    public static readonly Color TextMuted = Hex("#6B7280");
    public static readonly Color Ok = Hex("#4ADE80");
    public static readonly Color Warn = Hex("#FBBF24");
    public static readonly Color Crit = Hex("#F87171");
    public static readonly Color Session = Hex("#A78BFA");

    public static readonly Color Cyan = Hex("#22D3EE");
    public static readonly Color Orange = Hex("#FB923C");
    public static readonly Color Magenta = Hex("#E879F9");
    public static readonly Color Yellow = Hex("#FACC15");
    public static readonly Color Violet = Hex("#A78BFA");
    public static readonly Color Green = Hex("#4ADE80");

    /// <summary>
    /// Colors for telling apps and models apart on the Insights page, always handed out in this order. Checked for color
    /// blindness and contrast against the card color; neighbors in the list stay distinguishable.
    /// </summary>
    public static readonly Color[] Series =
    {
        Hex("#338CED"), Hex("#E76624"), Hex("#00A888"), Hex("#D28E05"), Hex("#E24D8B"), Hex("#0AAC23"), Hex("#9887EF"), Hex("#EB6263"),
    };

    /// <summary>One blue from dim to bright, for things that have an order, such as months.</summary>
    public static readonly Color[] Ordered = { Hex("#1757AC"), Hex("#2370CD"), Hex("#338CED"), Hex("#6AABF1"), Hex("#9DC8F7"), Hex("#CCE3FD") };

    /// <summary>An unused day, then five steps of use.</summary>
    public static readonly Color[] UsageLevels = { Hex("#222733"), Hex("#1757AC"), Hex("#2370CD"), Hex("#338CED"), Hex("#6AABF1"), Hex("#B6D5F8") };

    /// <summary>Programs that aren't LLM apps: present, but not what the page is about.</summary>
    public static readonly Color[] Neutral = { Hex("#8A94A6"), Hex("#6A7486"), Hex("#505A6B"), Hex("#3A4250"), Hex("#2A303B") };

    private static readonly Color[] Fallback =
    {
        Hex("#60A5FA"), Hex("#2DD4BF"), Hex("#F472B6"), Hex("#FDE68A"), Hex("#93C5FD"), Hex("#FCA5A5"),
        Hex("#86EFAC"), Hex("#C4B5FD"), Hex("#FDBA74"), Hex("#67E8F9"),
    };

    private static readonly Dictionary<string, Color> Fixed = new()
    {
        [SensorKeys.GpuTempCore] = Cyan,
        [SensorKeys.GpuTempHotspot] = Orange,
        [SensorKeys.GpuTempMemory] = Magenta,
        [SensorKeys.GpuTempDelta] = Hex("#FDBA74"),
        [SensorKeys.GpuPower] = Yellow,
        [SensorKeys.GpuPowerPct] = Hex("#FDE047"),
        [SensorKeys.GpuPowerLimit] = Hex("#A16207"),
        [SensorKeys.GpuVramUsed] = Violet,
        [SensorKeys.GpuVramPct] = Violet,
        [SensorKeys.GpuVramFree] = Hex("#5B6475"),
        [SensorKeys.GpuVramLlm] = Hex("#C4B5FD"),
        [SensorKeys.GpuVramShared] = Hex("#FDBA74"),
        [SensorKeys.GpuVramSpill] = Hex("#F87171"),
        [SensorKeys.GpuLoadLlm] = Hex("#C4B5FD"),
        [SensorKeys.LlmSpeed] = Hex("#FDBA74"),
        [SensorKeys.GpuLoadCore] = Hex("#60A5FA"),
        [SensorKeys.GpuLoadMemCtrl] = Hex("#93C5FD"),
        [SensorKeys.GpuFanPct] = Hex("#2DD4BF"),
        [SensorKeys.GpuFanRpm] = Hex("#5EEAD4"),
        [SensorKeys.GpuClockCore] = Hex("#38BDF8"),
        [SensorKeys.GpuClockMem] = Hex("#818CF8"),
        [SensorKeys.CpuTempPackage] = Green,
        [SensorKeys.CpuTempHottest] = Hex("#BEF264"),
        [SensorKeys.CpuTempPCoreAvg] = Hex("#86EFAC"),
        [SensorKeys.CpuTempECoreAvg] = Hex("#6EE7B7"),
        [SensorKeys.CpuLoadTotal] = Green,
        [SensorKeys.CpuLoadPCores] = Hex("#86EFAC"),
        [SensorKeys.CpuLoadECores] = Hex("#6EE7B7"),
        [SensorKeys.CpuPowerPackage] = Hex("#A3E635"),
        [SensorKeys.RamUsed] = Hex("#F472B6"),
        [SensorKeys.RamPct] = Hex("#F472B6"),
        [SensorKeys.RamCommit] = Hex("#FB7185"),
        [SensorKeys.RamCommitPct] = Hex("#FB7185"),
    };

    public static Color For(string key)
    {
        if (Fixed.TryGetValue(key, out var c))
            return c;
        var hash = 0;
        foreach (var ch in key)
            hash = hash * 31 + ch;
        return Fallback[Math.Abs(hash % Fallback.Length)];
    }

    public static Color For(Severity? severity) => severity switch
    {
        Severity.Critical => Crit,
        Severity.Warning => Warn,
        _ => Ok,
    };

    public static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static SpColor Sp(Color c, byte? alpha = null) => new(c.R, c.G, c.B, alpha ?? c.A);

    public static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
