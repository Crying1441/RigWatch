using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using VRAMbo.Core.Model;

namespace VRAMbo.Core.Sensors;

/// <summary>One reading sent by the sensor helper.</summary>
internal sealed record HelperReading(string Key, string Name, string Unit, string Hardware, SensorCategory Category, double Value);

[JsonSerializable(typeof(HelperReading[]))]
internal sealed partial class HelperJson : JsonSerializerContext;

/// <summary>
/// What the sensor helper and VRAMbo agree on. The helper only ever writes to the pipe and VRAMbo only reads, so nothing
/// a normal program says can reach the code that runs with admin rights.
/// </summary>
internal static class HelperProtocol
{
    /// <summary>The number changes when the format does.</summary>
    public const string PipeName = "VRAMbo.Sensors.1";
    public const string ServiceName = "VRAMboSensorHelper";
    public const string DisplayName = "VRAMbo Sensor Helper";
    public const string ExeName = "VRAMbo.SensorHelper.exe";

    /// <summary>The same as the Version in VRAMbo.SensorHelper.csproj.</summary>
    public const string HelperVersion = "1.0.0";
    public const int MaxBytes = 64 * 1024;

    /// <summary>In Program Files, where only administrators can change it.</summary>
    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), DisplayName);
    public static string InstalledExe => Path.Combine(InstallDir, ExeName);

    /// <summary>The length in four bytes, then JSON.</summary>
    public static byte[] Encode(HelperReading[] readings)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(readings, HelperJson.Default.HelperReadingArray);
        var message = new byte[4 + json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(message, json.Length);
        json.CopyTo(message, 4);
        return message;
    }

    /// <summary>
    /// Another program could have opened the pipe first and pretend to be the helper, so this trusts nothing: messages
    /// have a size limit, and only readings the helper is there for are kept.
    /// </summary>
    /// <exception cref="InvalidDataException">The message isn't one of the helper's.</exception>
    public static async Task<HelperReading[]> ReadAsync(Stream stream, CancellationToken stop)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, stop).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxBytes)
            throw new InvalidDataException($"Unexpected message length {length}");
        var json = new byte[length];
        await stream.ReadExactlyAsync(json, stop).ConfigureAwait(false);
        try
        {
            return (JsonSerializer.Deserialize(json, HelperJson.Default.HelperReadingArray) ?? []).Where(IsExpected).ToArray();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Unreadable message", ex);
        }
    }

    private static bool IsExpected(HelperReading? r) =>
        r is { Key: not null, Name: not null, Unit: not null, Hardware: not null } && double.IsFinite(r.Value) && Enum.IsDefined(r.Category)
        && (r.Key.StartsWith("cpu.", StringComparison.Ordinal) || r.Key.StartsWith("board.", StringComparison.Ordinal)
            || r.Key.StartsWith("storage", StringComparison.Ordinal));
}
