using VRAMbo.Core.Model;

namespace VRAMbo.Core.Insights;

/// <summary>How hot the graphics card is as one number, for the glow at the bottom of the window.</summary>
public static class HeatLevel
{
    /// <summary>Below this the card is simply cool, and the glow stays out of the way.</summary>
    public const double Warm = 0.3;

    /// <summary>Where each sensor is cool (0) and where it is too hot (1). The memory chips run hotter than the core.</summary>
    private static readonly (string Suffix, double Cool, double Hot)[] Scales =
    {
        ("temp.core", 45, 88), ("temp.hotspot", 58, 102), ("temp.memory", 58, 102),
    };

    /// <summary>
    /// 0 is cool and 1 is too hot, by the hottest sensor of any graphics card. A temperature alert counts too, so the glow
    /// agrees with thresholds the user has set. Null without a reading.
    /// </summary>
    public static double? Of(Sample sample, IReadOnlyDictionary<string, Severity>? alerts = null)
    {
        double? level = null;
        foreach (var (key, value) in sample.Values)
        {
            if (!key.StartsWith("gpu", StringComparison.Ordinal) || key.IndexOf('.') is not (> 0 and var dot) || !double.IsFinite(value))
                continue;
            var suffix = key.AsSpan(dot + 1);
            foreach (var (name, cool, hot) in Scales)
            {
                if (!suffix.SequenceEqual(name))
                    continue;
                var own = Math.Clamp((value - cool) / (hot - cool), 0, 1);
                if (alerts != null && alerts.TryGetValue(key, out var severity))
                    own = Math.Max(own, severity == Severity.Critical ? 1 : severity == Severity.Warning ? 0.85 : 0);
                level = Math.Max(level ?? 0, own);
            }
        }
        return level;
    }
}
