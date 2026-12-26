using System.Windows;
using System.Windows.Media;
using VRAMbo.App.Theme;
using VRAMbo.Core.Insights;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Controls;

/// <summary>
/// What lies behind the pages: circuit lines, and the light at the bottom that follows the temperatures. Windows draws this
/// without the graphics card, so it is only drawn again when the light has visibly changed.
/// </summary>
public sealed class Backdrop : FrameworkElement
{
    /// <summary>From 0 to 1 in this many steps, which is about one degree each.</summary>
    private const int Steps = 40;

    private static readonly (double Level, Color Color)[] Heat =
    {
        (0, Color.FromRgb(44, 125, 168)), (HeatLevel.Warm, Color.FromRgb(70, 132, 122)), (0.5, Color.FromRgb(198, 146, 62)),
        (0.78, Color.FromRgb(224, 112, 46)), (1, Color.FromRgb(226, 48, 42)),
    };

    private int? _step;

    public Backdrop()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    /// <summary>The heat from 0 to 1, or null to leave the light off.</summary>
    public void Show(double? level)
    {
        var step = level is { } l ? (int?)Math.Round(Math.Clamp(l, 0, 1) * Steps) : null;
        if (step == _step)
            return;
        _step = step;
        InvalidateVisual();
    }

    /// <summary>Faint while the card is cool, because then there is nothing to know, and at full strength when it is too hot.</summary>
    internal static (Color Color, double Strength) Light(double level)
    {
        var i = 1;
        while (i < Heat.Length - 1 && level > Heat[i].Level)
            i++;
        var ((from, a), (to, b)) = (Heat[i - 1], Heat[i]);
        var share = Math.Clamp((level - from) / (to - from), 0, 1);
        byte Mix(byte x, byte y) => (byte)Math.Round(x + (y - x) * share);
        var strength = level <= HeatLevel.Warm ? 0.3 : 0.3 + 1.4 * Math.Min(1, (level - HeatLevel.Warm) / 0.6);
        return (Color.FromRgb(Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B)), strength);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var (w, h) = (ActualWidth, ActualHeight);
        if (w < 1 || h < 1)
            return;
        if (Appearance.Settings.Background == BackgroundStyle.Circuit)
            DrawCircuit(dc, w, h);
        if (Appearance.Settings.HeatGlow && _step is { } step)
        {
            var (color, strength) = Light((double)step / Steps);
            strength = Math.Min(0.62, strength * Appearance.Look.Glow);
            Glow(0.62 * w, 0.75 * w, 420, strength);
            Glow(0.06 * w, 0.52 * w, 300, strength * 0.6);

            void Glow(double x, double radiusX, double radiusY, double alpha)
            {
                var center = new Point(x, h * 1.04);
                var brush = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Center = center, GradientOrigin = center, RadiusX = radiusX, RadiusY = radiusY };
                // Fades like light does. Straight to nothing would leave a visible edge.
                foreach (var (at, share) in new[] { (0.0, 1.0), (0.35, 0.62), (0.7, 0.19), (1.0, 0.0) })
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(255 * alpha * share), color.R, color.G, color.B), at));
                brush.Freeze();
                var top = Math.Max(0, center.Y - radiusY);
                var left = Math.Max(0, x - radiusX);
                dc.DrawRectangle(brush, null, new Rect(left, top, Math.Min(w, x + radiusX) - left, h - top));
            }
        }
    }

    /// <summary>Only along the edges and in the gap of the header, where no text can end up on top of a line.</summary>
    private static void DrawCircuit(DrawingContext dc, double w, double h)
    {
        var pen = new Pen(Palette.Brush(Appearance.Look.Trace), 2) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        void Lines(double x, double y, string path)
        {
            var shape = Geometry.Parse(path).Clone();
            shape.Transform = new TranslateTransform(x, y);
            shape.Freeze();
            dc.DrawGeometry(null, pen, shape);
        }
        // The titles of the pages need the room in a small window.
        if (w >= 1360)
            Lines(w - 640, 0, "M0 0V58L36 94H140L176 130M16 0V52L42 78H147L199 130M32 0V46L48 62H154L222 130M290 130V96L260 66H230M218 66a6 6 0 1 0 12 0a6 6 0 1 0-12 0");
        Lines(w - 28, h * 0.4, "M0 0H14L28-14M0 16H20L28 8M0 32H28");
        Lines(w - 28, h * 0.8, "M0 0H28M0 16H20L28 24");
        Lines(w * 0.28, h - 26, "M0 0V8L18 26M16 0V2L40 26M260 0V26M276 0V26M308 13a6 6 0 1 0 12 0a6 6 0 1 0-12 0M320 13H594L607 26");
    }
}
