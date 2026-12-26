using System.Windows;
using System.Windows.Media;
using VRAMbo.App.Theme;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Controls;

/// <summary>A small drawing of the window in one of the ready-made looks.</summary>
public sealed class LookPreview(AppearanceSettings preset) : FrameworkElement
{
    protected override Size MeasureOverride(Size available) => new(152, 98);

    protected override void OnRender(DrawingContext dc)
    {
        var look = Look.Of(preset.Theme);
        var (w, h) = (ActualWidth, ActualHeight);
        void Box(double x, double y, double width, double height, Color color, double round = 1.5) =>
            dc.DrawRoundedRectangle(Palette.Brush(color), null, new Rect(x, y, width, height), round, round);

        var clip = new RectangleGeometry(new Rect(0, 0, w, h), 6, 6);
        clip.Freeze();
        dc.PushClip(clip);
        Box(0, 0, w, h, look.Theme == AppTheme.Default ? Palette.Hex("#1A1D23") : look.Ground, 0);
        var tabs = preset.Menu == MenuStyle.Top;
        var left = tabs ? 7 : preset.Menu == MenuStyle.Slim ? 17 : 37;
        if (look.Page.A > 0)
            Box(left - 5, 13, w, h, look.Page, 4);
        if (preset.HeatGlow)
        {
            var brush = new RadialGradientBrush(Color.FromArgb(150, 214, 128, 52), Color.FromArgb(0, 214, 128, 52))
                { Center = new Point(0.5, 1.05), GradientOrigin = new Point(0.5, 1.05), RadiusX = 0.8, RadiusY = 0.62 };
            brush.Freeze();
            dc.DrawRectangle(brush, null, new Rect(0, 0, w, h));
        }
        if (preset.Background == BackgroundStyle.Circuit)
        {
            var pen = new Pen(Palette.Brush(look.Trace), 1.2);
            foreach (var x in new[] { 92.0, 97, 102 })
            {
                dc.DrawLine(pen, new Point(x, 0), new Point(x, 9));
                dc.DrawLine(pen, new Point(x, 9), new Point(x + 11, 20));
            }
        }

        dc.DrawImage(AppIcon.Image(preset.Icon, preset.IconTone), new Rect(5, 2.5, 9, 9));
        var ink = Color.FromArgb(150, look.TextSecondary.R, look.TextSecondary.G, look.TextSecondary.B);
        for (var i = 0; i < 5; i++)
        {
            if (tabs)
                Box(20 + i * 13, 5.5, 10, 2.5, i == 0 ? look.Accent : ink);
            else
                Box(5, 17 + i * 9, preset.Menu == MenuStyle.Slim ? 6 : 23, i == 0 ? 6 : 2.5, i == 0 ? look.Selected : ink);
        }

        var right = w - 7;
        var span = right - left;
        if (preset.Dashboard == DashboardLayout.MemoryFirst)
        {
            Box(left, 16, span, 32, look.Card, 3);
            Box(left + 5, 20, 20, 6, look.Text);
            Box(left + 5, 31, span - 10, 7, look.Track, 2);
            Box(left + 5, 31, (span - 10) * 0.44, 7, look.Session, 2);
            Box(left + 5 + (span - 10) * 0.45, 31, (span - 10) * 0.12, 7, look.Second, 1);
            Box(left + 5, 42, span * 0.5, 2, ink);
            Box(left, 53, span, 38, look.Card, 3);
            for (var i = 0; i < 3; i++)
                Cell(left + span / 3 * i + 4, 57, span / 3 - 8, 30, i == 0 ? look.Cards!.Value.Heat : i == 1 ? look.Cards!.Value.Power : look.Cards!.Value.Use, look.Text);
        }
        else
        {
            for (var i = 0; i < 6; i++)
            {
                var (x, y) = (left + (span + 4) / 3 * (i % 3), 18 + i / 3 * 37.0);
                Box(x, y, (span - 8) / 3, 33, look.Card, 3);
                Cell(x + 4, y + 4, (span - 8) / 3 - 8, 25, Palette.Hex(new[] { "#22D3EE", "#E879F9", "#FACC15", "#A78BFA", "#60A5FA", "#2DD4BF" }[i]), look.Text);
            }
        }
        dc.Pop();

        void Cell(double x, double y, double width, double height, Color line, Color text)
        {
            Box(x, y, Math.Min(11, width), 5, text);
            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                g.BeginFigure(new Point(x, y + height - 2), false, false);
                g.PolyLineTo(new[] { new Point(x + width * 0.25, y + height - 2), new Point(x + width * 0.4, y + height - 9), new Point(x + width * 0.65, y + height - 8), new Point(x + width, y + height - 10) }, true, true);
            }
            shape.Freeze();
            dc.DrawGeometry(null, new Pen(Palette.Brush(line), 1.3), shape);
        }
    }
}
