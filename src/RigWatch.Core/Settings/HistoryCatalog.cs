using RigWatch.Core.Model;

namespace RigWatch.Core.Settings;

public enum HistoryPlace
{
    /// <summary>In the list on the History page.</summary>
    Listed,

    /// <summary>For specialists: folded away under "More detail".</summary>
    Detail,

    /// <summary>Draws the same line as a listed reading, or never changes.</summary>
    Unlisted,
}

/// <summary>
/// Which readings the History page offers. Everything is still recorded, and an unlisted reading can still be drawn
/// by a saved view or an event that uses it.
/// </summary>
public static class HistoryCatalog
{
    public static HistoryPlace PlaceOf(string key, IReadOnlySet<string> known)
    {
        if (SensorKeys.IsInternal(key) || ListedAs(key, known) != key)
            return HistoryPlace.Unlisted;
        if (key.StartsWith("board.temp.", StringComparison.Ordinal))
            return HistoryPlace.Detail;
        return GpuPart(key, out _) switch
        {
            "vram.total" or "power.limit" or "pcie.gen" or "pcie.width" => HistoryPlace.Unlisted,
            "clock.mem" or "load.memctrl" or "load.llm" or "vram.shared" or "temp.delta" or "throttle.hw" => HistoryPlace.Detail,
            not null => HistoryPlace.Listed,
            null => key switch
            {
                SensorKeys.RamTotal or SensorKeys.RamInstalled or SensorKeys.RamCommitLimit => HistoryPlace.Unlisted,
                SensorKeys.CpuLoadPCores or SensorKeys.CpuLoadECores or SensorKeys.CpuTempPCoreAvg or SensorKeys.CpuTempECoreAvg
                    or SensorKeys.LlmIdleMinutes => HistoryPlace.Detail,
                SensorKeys.CpuTempHottest when known.Contains(SensorKeys.CpuTempPackage) => HistoryPlace.Detail,
                _ => HistoryPlace.Listed,
            },
        };
    }

    /// <summary>The entry that stands for a reading: itself, or the one that draws the same line.</summary>
    public static string ListedAs(string key, IReadOnlySet<string> known)
    {
        var same = GpuPart(key, out var gpu) switch
        {
            "vram.pct" or "vram.free" => gpu + "vram.used",
            "power.pct" => gpu + "power.board",
            // RPM has gaps where the fan stands still; the percentage doesn't.
            "fan.rpm" => gpu + "fan.pct",
            _ => key switch
            {
                SensorKeys.RamPct => SensorKeys.RamUsed,
                SensorKeys.RamCommitPct => SensorKeys.RamCommit,
                _ => key,
            },
        };
        return known.Contains(same) ? same : key;
    }

    /// <summary>The same amount as a share of its maximum, for the entries that are drawn in either unit.</summary>
    public static string? PercentOf(string key) => key switch
    {
        SensorKeys.RamUsed => SensorKeys.RamPct,
        SensorKeys.RamCommit => SensorKeys.RamCommitPct,
        _ => GpuPart(key, out var gpu) == "vram.used" ? gpu + "vram.pct" : null,
    };

    /// <summary>
    /// What to draw for a selection. Next to watts or a load, 10 GB would be a flat line at the bottom, so amounts of
    /// memory become percentages there. They stay in GB on their own, and next to a GB reading that has no percentage.
    /// </summary>
    public static IReadOnlyList<string> Draw(IReadOnlyList<string> selected, IReadOnlyDictionary<string, SensorInfo> sensors)
    {
        // Temperatures have an axis of their own, and an on/off line has no scale to fit.
        var sharing = selected.Select(k => sensors.TryGetValue(k, out var s) ? s : null)
            .OfType<SensorInfo>().Where(s => s.UsesSecondaryAxis && s.Category != SensorCategory.Flag).ToList();
        string? Percent(string key) => PercentOf(key) is { } p && sensors.ContainsKey(p) ? p : null;
        if (sharing.All(s => s.Unit == "GB") || sharing.Any(s => s.Unit == "GB" && Percent(s.Key) == null))
            return selected.Distinct().ToList();
        return selected.Select(k => Percent(k) ?? k).Distinct().ToList();
    }

    /// <summary>"vram.used" for gpu0.vram.used, with "gpu0." in <paramref name="gpu"/>. Null for anything else.</summary>
    private static string? GpuPart(string key, out string gpu)
    {
        gpu = "";
        var dot = key.IndexOf('.');
        if (dot < 4 || !key.StartsWith("gpu", StringComparison.Ordinal) || !key.AsSpan(3, dot - 3).ContainsOnlyDigits())
            return null;
        gpu = key[..(dot + 1)];
        return key[(dot + 1)..];
    }

    private static bool ContainsOnlyDigits(this ReadOnlySpan<char> text) => !text.ContainsAnyExceptInRange('0', '9');
}
