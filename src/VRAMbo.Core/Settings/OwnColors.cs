using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VRAMbo.Core.Settings;

/// <summary>A color as red, green and blue, and the sums a color picker needs.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>Reads RRGGBB or RGB, with or without the #.</summary>
    public static bool TryParse(string? text, out Rgb color)
    {
        color = default;
        var hex = (text ?? "").Trim();
        if (hex.StartsWith('#'))
            hex = hex[1..];
        if (hex.Length == 3)
            hex = string.Concat(hex.Select(c => new string(c, 2)));
        if (hex.Length != 6 || !hex.All(char.IsAsciiHexDigit))
            return false;
        var n = int.Parse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        color = new((byte)(n >> 16), (byte)(n >> 8), (byte)n);
        return true;
    }

    /// <summary>Hue in degrees, saturation and brightness from 0 to 1.</summary>
    public static Rgb FromHsv(double hue, double saturation, double brightness)
    {
        hue = (hue % 360 + 360) % 360;
        byte Channel(double n)
        {
            var k = (n + hue / 60) % 6;
            return (byte)Math.Round(255 * (brightness - brightness * saturation * Math.Max(0, Math.Min(1, Math.Min(k, 4 - k)))));
        }
        return new(Channel(5), Channel(3), Channel(1));
    }

    public (double Hue, double Saturation, double Brightness) ToHsv()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var range = max - Math.Min(r, Math.Min(g, b));
        var hue = range == 0 ? 0 : max == r ? 60 * ((g - b) / range) : max == g ? 60 * ((b - r) / range + 2) : 60 * ((r - g) / range + 4);
        return ((hue + 360) % 360, max == 0 ? 0 : range / max, max);
    }

    /// <summary>This color with a share of another one, from 0 to 1.</summary>
    public Rgb Mix(Rgb other, double share)
    {
        byte Of(byte a, byte b) => (byte)Math.Round(a + (b - a) * share);
        return new(Of(R, other.R), Of(G, other.G), Of(B, other.B));
    }

    public double Luminance
    {
        get
        {
            static double Linear(byte v) => v / 255.0 is var x && x <= 0.04045 ? x / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
            return 0.2126 * Linear(R) + 0.7152 * Linear(G) + 0.0722 * Linear(B);
        }
    }

    /// <summary>True where black is easier to read on this color than white.</summary>
    public bool IsLight => Luminance > 0.179;

    /// <summary>From 1, the same, to 21, black on white.</summary>
    public double Contrast(Rgb other)
    {
        var (a, b) = (Luminance, other.Luminance);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }
}

/// <summary>Leaves out what this version doesn't know or can't read, so that it doesn't cost the other settings.</summary>
internal sealed class OwnColorsConverter : JsonConverter<Dictionary<ColorPart, string>>
{
    public override Dictionary<ColorPart, string> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        var colors = new Dictionary<ColorPart, string>();
        using var json = JsonDocument.ParseValue(ref reader);
        if (json.RootElement.ValueKind != JsonValueKind.Object)
            return colors;
        foreach (var entry in json.RootElement.EnumerateObject())
        {
            if (Enum.TryParse<ColorPart>(entry.Name, true, out var part) && Enum.IsDefined(part)
                && entry.Value.ValueKind == JsonValueKind.String && Rgb.TryParse(entry.Value.GetString(), out var color))
                colors[part] = color.ToString();
        }
        return colors;
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<ColorPart, string> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (part, color) in value.OrderBy(c => c.Key))
            writer.WriteString(part.ToString(), color);
        writer.WriteEndObject();
    }
}
