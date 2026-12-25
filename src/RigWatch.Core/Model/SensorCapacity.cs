namespace RigWatch.Core.Model;

/// <summary>
/// The hardware maximum a reading is measured against, e.g. 16 GB for VRAM used. Without it, a reading's recent
/// peak is easily mistaken for the size of the card.
/// </summary>
/// <param name="Total">What the system can actually use, in the reading's unit. Percentages are based on this.</param>
/// <param name="Nominal">The advertised size (16 GB rather than the 15.9 GB the driver exposes).</param>
public readonly record struct SensorCapacity(double Total, double Nominal)
{
    /// <summary>The sensor that reports the maximum for <paramref name="key"/>, or null if it has none.</summary>
    public static string? KeyFor(string key) => key switch
    {
        SensorKeys.RamUsed => SensorKeys.RamTotal,
        SensorKeys.RamCommit => SensorKeys.RamCommitLimit,
        _ when !key.StartsWith("gpu", StringComparison.Ordinal) => null,
        _ when key.EndsWith(".vram.used", StringComparison.Ordinal) => key[..^".used".Length] + ".total",
        _ when key.EndsWith(".vram.llm", StringComparison.Ordinal) => key[..^".llm".Length] + ".total",
        _ when key.EndsWith(".power.board", StringComparison.Ordinal) => key[..^".board".Length] + ".limit",
        _ => null,
    };

    /// <summary>Looks up the maximum for <paramref name="key"/> in one sample's values.</summary>
    public static SensorCapacity? For(string key, IReadOnlyDictionary<string, double> values)
    {
        if (KeyFor(key) is not { } totalKey || !values.TryGetValue(totalKey, out var total) || total <= 0)
            return null;
        if (key == SensorKeys.RamUsed && values.TryGetValue(SensorKeys.RamInstalled, out var installed) && installed >= total)
            return new SensorCapacity(total, installed);
        return new SensorCapacity(total, key.Contains(".vram.", StringComparison.Ordinal) ? NominalSize(total) : total);
    }

    /// <summary>Drivers hold back a little memory, so 16 GB cards report 15.9. Snap to the whole size when it is within 3%.</summary>
    internal static double NominalSize(double gb)
    {
        var whole = Math.Round(gb);
        return whole >= 1 && Math.Abs(whole - gb) / whole <= 0.03 ? whole : gb;
    }
}
