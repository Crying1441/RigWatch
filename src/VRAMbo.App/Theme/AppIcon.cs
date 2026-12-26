using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Theme;

/// <summary>
/// The app's icons. They are drawn when needed, in a space of 64 by 64, instead of being shipped as a file for every
/// combination of icon and color.
/// </summary>
public static class AppIcon
{
    private sealed record Tone(string Body, string Pin, string Dark, string Band, string Knot);

    private static readonly Dictionary<AppIconTone, Tone> Tones = new()
    {
        [AppIconTone.Bone] = new("#EFE7CF", "#BFAE7E", "#1C231C", "#DB2F2A", "#A51C1A"),
        [AppIconTone.Jungle] = new("#93B067", "#DCC47C", "#18200F", "#DB2F2A", "#A01A18"),
        [AppIconTone.Blue] = new("#3C82C4", "#E6C07B", "#07182A", "#E5352F", "#A81C1B"),
        [AppIconTone.Graphite] = new("#9AA1AA", "#D3D7DC", "#14171A", "#DB2F2A", "#A01A18"),
        [AppIconTone.Violet] = new("#A78BFA", "#DCD2FF", "#1B1238", "#E5352F", "#A51C1A"),
    };

    /// <summary>Sizes in the window's icon: title bar and taskbar, at the usual scalings of Windows.</summary>
    private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64 };

    /// <summary>For shortcuts, which can also be large, such as on the desktop.</summary>
    private static readonly int[] FileSizes = Sizes.Append(256).ToArray();

    public static string Name(AppIconKind kind) => kind switch
    {
        AppIconKind.HeadbandChip => "Headband chip",
        AppIconKind.MemoryStack => "Memory stack",
        AppIconKind.TiedV => "Tied V",
        AppIconKind.LevelChip => "Level chip",
        _ => "Thermometer",
    };

    /// <param name="tiny">For about 20 pixels and less, where pins and thin lines would only blur.</param>
    public static DrawingImage Image(AppIconKind kind, AppIconTone tone, bool tiny = false)
    {
        var image = new DrawingImage(Draw(kind, tone, tiny));
        image.Freeze();
        return image;
    }

    /// <summary>The icon of a window, which Windows also shows in the taskbar.</summary>
    public static ImageSource ForWindow(AppIconKind kind, AppIconTone tone)
    {
        if (kind == AppIconKind.Thermometer)
            return BitmapFrame.Create(new Uri("pack://application:,,,/Assets/VRAMbo.ico"));

        // WPF picks the size that Windows asks for out of its pictures.
        return BitmapFrame.Create(new MemoryStream(Ico(kind, tone, Sizes)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    /// <summary>The contents of an .ico file.</summary>
    public static byte[] File(AppIconKind kind, AppIconTone tone) => Ico(kind, tone, FileSizes);

    private static byte[] Ico(AppIconKind kind, AppIconTone tone, int[] sizes)
    {
        var pictures = sizes.Select(size => Png(kind, tone, size)).ToList();
        using var file = new MemoryStream();
        using (var writer = new BinaryWriter(file, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            writer.Write((short)0);
            writer.Write((short)1);
            writer.Write((short)sizes.Length);
            var at = 6 + 16 * sizes.Length;
            for (var i = 0; i < sizes.Length; i++)
            {
                // 256 doesn't fit, and is written as 0.
                writer.Write((byte)sizes[i]);
                writer.Write((byte)sizes[i]);
                writer.Write((short)0);
                writer.Write((short)1);
                writer.Write((short)32);
                writer.Write(pictures[i].Length);
                writer.Write(at);
                at += pictures[i].Length;
            }
            foreach (var picture in pictures)
                writer.Write(picture);
        }
        return file.ToArray();
    }

    public static byte[] Png(AppIconKind kind, AppIconTone tone, int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawImage(Image(kind, tone, tiny: size <= 20), new Rect(0, 0, size, size));
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = new MemoryStream();
        encoder.Save(file);
        return file.ToArray();
    }

    private static DrawingGroup Draw(AppIconKind kind, AppIconTone tone, bool tiny)
    {
        var t = Tones[tone];
        var shapes = kind switch
        {
            AppIconKind.HeadbandChip when tiny => new[]
            {
                (Box(3, 4, 48, 56, 9), t.Body),
                ("M12 36 24 41V50H12ZM42 36 30 41V50H42Z", t.Dark),
                ("M48 18 63 10V28H56L62 42 50 40 46 30Z", t.Knot),
                (Box(0, 14, 53, 17, 2), t.Band),
            },
            AppIconKind.HeadbandChip => new[]
            {
                ("M13 3h6v8h-6zM24 3h6v8h-6zM35 3h6v8h-6zM13 53h6v8h-6zM24 53h6v8h-6zM35 53h6v8h-6z", t.Pin),
                (Box(5, 8, 44, 48, 9), t.Body),
                ("M13 34 24.5 38.5V45H15.5A2.5 2.5 0 0 1 13 42.5ZM41 34 29.5 38.5V45H38.5A2.5 2.5 0 0 0 41 42.5Z", t.Dark),
                ("M50 20C55 16 58 21 63.5 13.5L63 25C59 30 55.5 25.5 50 27Z", t.Band),
                ("M50 25C56 27.5 56 34.5 62.5 37L56.5 43.5C51 40 51.5 33 47.5 30Z", t.Knot),
                (Box(3, 17, 48, 12.5, 2.5), t.Band),
                (Box(46, 16, 8, 14.5, 3.5), t.Knot),
            },
            AppIconKind.MemoryStack => new[]
            {
                (Box(5, 49, 44, 11, 3.5), t.Body),
                (Box(5, 34.5, 44, 11, 3.5), t.Body),
                (Box(5, 20, 44, 11, 3.5), t.Body.Insert(1, "60")),
                ("M49 7C54 3 58 8 63.5 1L63 12C59 17 55 13 49 14Z", t.Band),
                ("M49 12C55 14 56 21 62.5 23.5L57 30C51 26 51 20 47 17Z", t.Knot),
                (Box(3, 4.5, 48, 12, 3), t.Band),
                (Box(45.5, 3.5, 8, 14, 3.5), t.Knot),
            },
            AppIconKind.TiedV => new[]
            {
                ("M2 6H17.5L27.5 40 37.5 6H53L36 60H19Z", t.Body),
                ("M48 18C53 14 57 19 63.5 11.5L63 23C58 28 54 24 47 25Z", t.Band),
                ("M47 23C54 25 54 32.5 61 35L55 41.5C49 38 50 31 45 28Z", t.Knot),
                ("M4.8 15H20.2L23.7 27H8.6ZM34.8 15H50.2L46.4 27H31.3Z", t.Band),
            },
            AppIconKind.LevelChip => new[]
            {
                ("M14 2h7v9h-7zM28.5 2h7v9h-7zM43 2h7v9h-7zM14 53h7v9h-7zM28.5 53h7v9h-7zM43 53h7v9h-7z", t.Pin),
                (Box(6, 7, 52, 50, 10), t.Body),
                (Box(15, 35, 8.5, 13, 2), t.Dark),
                (Box(27.7, 26, 8.5, 22, 2), t.Dark),
                (Box(40.5, 16, 8.5, 32, 2), t.Band),
            },
            _ => Array.Empty<(string, string)>(),
        };

        var icon = new DrawingGroup();
        using (var dc = icon.Open())
        {
            // Always as large as this, or the icon would be stretched to fill what its shapes leave empty.
            dc.DrawRectangle(Brushes.Transparent, null, kind is AppIconKind.LevelChip or AppIconKind.Thermometer ? new Rect(0, 0, 64, 64) : new Rect(-1, -1.5, 67, 67));
            if (kind == AppIconKind.Thermometer)
                DrawThermometer(dc);
            // A dark outline, so that the light icons also stand out on a light taskbar.
            var line = Paint(t.Dark);
            var outline = new Pen(line, 5) { LineJoin = PenLineJoin.Round };
            outline.Freeze();
            if (kind != AppIconKind.LevelChip)
                foreach (var (shape, color) in shapes.Where(s => s.Item2 != t.Dark))
                    dc.DrawGeometry(line, outline, Geometry.Parse(shape));
            foreach (var (shape, color) in shapes)
                dc.DrawGeometry(Paint(color), null, Geometry.Parse(shape));
        }
        icon.Freeze();
        return icon;
    }

    private static void DrawThermometer(DrawingContext dc)
    {
        var fill = new LinearGradientBrush(Palette.Hex("#22D3EE"), Palette.Hex("#A78BFA"), 45);
        dc.DrawRoundedRectangle(fill, null, new Rect(2, 2, 60, 60), 14, 14);
        var ink = Paint("#0F1115");
        dc.DrawGeometry(null, new Pen(ink, 4), Geometry.Parse("M32 13a6 6 0 0 0-6 6v15.5a10.5 10.5 0 1 0 12 0V19a6 6 0 0 0-6-6Z"));
        dc.DrawLine(new Pen(ink, 4) { StartLineCap = PenLineCap.Round }, new Point(32, 27), new Point(32, 43));
        dc.DrawEllipse(ink, null, new Point(32, 43), 5, 5);
    }

    private static SolidColorBrush Paint(string color) => Palette.Brush(Palette.Hex(color));

    /// <summary>A rounded rectangle, written like the other shapes.</summary>
    private static string Box(double x, double y, double w, double h, double r) => FormattableString.Invariant(
        $"M{x + r} {y}H{x + w - r}A{r} {r} 0 0 1 {x + w} {y + r}V{y + h - r}A{r} {r} 0 0 1 {x + w - r} {y + h}H{x + r}A{r} {r} 0 0 1 {x} {y + h - r}V{y + r}A{r} {r} 0 0 1 {x + r} {y}Z");
}
