using RigWatch.Core.Model;

namespace RigWatch.Core.Sensors;

public interface ISensorSource : IDisposable
{
    string Name { get; }

    /// <summary>Sensors this source can report. May grow after the first read.</summary>
    IReadOnlyList<SensorInfo> Sensors { get; }

    /// <summary>
    /// Writes current readings into <paramref name="values"/>. Sources run in order and the first
    /// source to report a key wins, so a preferred source should be listed first.
    /// </summary>
    void Read(IDictionary<string, double> values);
}

internal static class SensorDictionaryExtensions
{
    public static void Put(this IDictionary<string, double> values, string key, double? value)
    {
        if (value is { } v && !double.IsNaN(v) && !double.IsInfinity(v))
            values.TryAdd(key, v);
    }
}
