using System.Windows.Media;
using VRAMbo.Core.Model;
using SpColor = ScottPlot.Color;

namespace VRAMbo.App.Theme;

/// <summary>Shared colors so every sensor has the same accent on cards, legends and charts.</summary>
public static class Palette
{
    private static Look Look => Appearance.Look;

    public static Color Card => Look.Card;
    public static Color Border => Look.Border;
    public static Color Grid => Look.Grid;
    public static Color Text => Look.Text;
    public static Color TextSecondary => Look.TextSecondary;
    public static Color TextMuted => Look.TextMuted;
    public static Color Accent => Look.Accent;
    public static Color Ok => Look.Ok;
    public static Color Warn => Look.Warn;
    public static Color Crit => Look.Crit;
    public static Color OnStatus => Look.OnStatus;
    public static Color Session => Look.Session;
    public static Color Second => Look.Second;
    public static Color Raised => Look.Raised;

    /// <summary>The background of the overlay.</summary>
    public static Color Overlay => Look.IsLight ? Look.Raised : Look.Well;

    private static readonly Color Cyan = Hex("#22D3EE");
    private static readonly Color Orange = Hex("#FB923C");
    private static readonly Color Magenta = Hex("#E879F9");
    private static readonly Color Yellow = Hex("#FACC15");
    private static readonly Color Violet = Hex("#A78BFA");
    private static readonly Color Green = Hex("#4ADE80");

    /// <summary>The lines of up to four sessions that are compared.</summary>
    public static Color[] Compared => new[] { Cyan, Orange, Magenta, Green }.Select(Readable).ToArray();

    /// <summary>
    /// Colors for telling apps and models apart on the Insights page, always handed out in this order. Checked for color
    /// blindness and contrast against the card color of every look; neighbors in the list stay distinguishable.
    /// </summary>
    public static Color[] Series => Look.IsLight ? LightSeries : DarkSeries;

    private static readonly Color[] LightSeries =
    {
        Hex("#257DE0"), Hex("#D9601C"), Hex("#00967A"), Hex("#B07600"), Hex("#D6407E"), Hex("#008A17"), Hex("#7A5CE6"), Hex("#DC4B4C"),
    };

    private static readonly Color[] DarkSeries =
    {
        Hex("#338CED"), Hex("#E76624"), Hex("#00A888"), Hex("#D28E05"), Hex("#E24D8B"), Hex("#0AAC23"), Hex("#9887EF"), Hex("#EB6263"),
    };

    /// <summary>One blue from faint to strong, for things that have an order, such as months.</summary>
    public static Color[] Ordered => Look.IsLight ? LightOrdered : DarkOrdered;

    private static readonly Color[] LightOrdered = { Hex("#84B9F3"), Hex("#519CED"), Hex("#257DE0"), Hex("#1B64BE"), Hex("#0F4A96"), Hex("#0A2F61") };
    private static readonly Color[] DarkOrdered = { Hex("#1757AC"), Hex("#2370CD"), Hex("#338CED"), Hex("#6AABF1"), Hex("#9DC8F7"), Hex("#CCE3FD") };

    /// <summary>An unused day, then five steps of use.</summary>
    public static Color[] UsageLevels => Look.IsLight
        ? LightOrdered.Take(5).Prepend(Look.Track).ToArray()
        : DarkUsage.Prepend(Look.Theme == Core.Settings.AppTheme.Default ? Look.Grid : Look.Border).ToArray();

    private static readonly Color[] DarkUsage = { Hex("#1757AC"), Hex("#2370CD"), Hex("#338CED"), Hex("#6AABF1"), Hex("#B6D5F8") };

    /// <summary>Programs that aren't LLM apps: present, but not what the page is about.</summary>
    public static Color[] Neutral => Look.IsLight ? LightNeutral : DarkNeutral;

    private static readonly Color[] LightNeutral = { Hex("#7E8896"), Hex("#98A2AF"), Hex("#B0B9C4"), Hex("#C6CDD6"), Hex("#DAE0E6") };
    private static readonly Color[] DarkNeutral = { Hex("#8A94A6"), Hex("#6A7486"), Hex("#505A6B"), Hex("#3A4250"), Hex("#2A303B") };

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

    /// <summary>The color of a reading in charts and lists, where it has to differ from the others.</summary>
    public static Color For(string key)
    {
        if (Fixed.TryGetValue(key, out var c))
            return Readable(c);
        var hash = 0;
        foreach (var ch in key)
            hash = hash * 31 + ch;
        return Readable(Fallback[Math.Abs(hash % Fallback.Length)]);
    }

    /// <summary>The color of a reading that is shown on its own. Most looks only use three for these.</summary>
    public static Color ForCard(string key) => key.Contains("temp", StringComparison.Ordinal) ? Look.OwnHeat ?? Look.Cards?.Heat ?? For(key)
        : key.Contains(".fan.", StringComparison.Ordinal) || key.Contains("power", StringComparison.Ordinal) || key.Contains(".clock.", StringComparison.Ordinal)
            ? Look.OwnPower ?? Look.Cards?.Power ?? For(key)
        : Look.OwnUse ?? Look.Cards?.Use ?? For(key);

    /// <summary>The colors were picked for a dark background. On a light one they are darkened until lines stand out (3 to 1).</summary>
    private static Color Readable(Color c)
    {
        if (!Look.IsLight)
            return c;
        while (1.05 / (Luminance(c) + 0.05) < 3.2)
            c = Color.FromRgb((byte)(c.R * 0.95), (byte)(c.G * 0.95), (byte)(c.B * 0.95));
        return c;

        static double Luminance(Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        static double Linear(byte v) => v / 255.0 is var x && x <= 0.04045 ? x / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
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

    /// <summary>What a see-through color looks like on another one.</summary>
    public static Color Over(Color top, Color below)
    {
        byte Mix(byte a, byte b) => (byte)(b + (a - b) * top.A / 255);
        return Color.FromRgb(Mix(top.R, below.R), Mix(top.G, below.G), Mix(top.B, below.B));
    }

    public static SpColor Sp(Color c, byte? alpha = null) => new(c.R, c.G, c.B, alpha ?? c.A);

    public static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
