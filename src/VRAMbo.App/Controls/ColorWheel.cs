using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VRAMbo.App.Theme;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Controls;

/// <summary>Something to pick from by pressing and dragging.</summary>
public abstract class ColorSurface : FrameworkElement
{
    public event Action? Picked;

    protected ColorSurface() => Cursor = Cursors.Cross;

    protected abstract void PickAt(Point at);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        Pick(e);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured)
            Pick(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    private void Pick(MouseEventArgs e)
    {
        PickAt(e.GetPosition(this));
        InvalidateVisual();
        Picked?.Invoke();
    }

    protected static void Marker(DrawingContext dc, Point at, Color color)
    {
        dc.DrawEllipse(null, new Pen(Brushes.Black, 1), at, 8.5, 8.5);
        dc.DrawEllipse(Palette.Brush(color), new Pen(Brushes.White, 2), at, 7, 7);
    }
}

/// <summary>All hues around the edge, fading to white in the middle.</summary>
public sealed class ColorWheel : ColorSurface
{
    private const int Pixels = 360;
    private static readonly WeakReference<BitmapSource?> Wheel = new(null);

    public double Hue { get; private set; }
    public double Saturation { get; private set; }

    public void Show(double hue, double saturation)
    {
        (Hue, Saturation) = (hue, saturation);
        InvalidateVisual();
    }

    private double Radius => Math.Min(ActualWidth, ActualHeight) / 2 - 1;
    private Point Center => new(ActualWidth / 2, ActualHeight / 2);

    protected override void PickAt(Point at)
    {
        var from = at - Center;
        Saturation = Math.Min(1, from.Length / Radius);
        if (from.Length > 0.5)
            Hue = (Math.Atan2(-from.Y, from.X) * 180 / Math.PI + 360) % 360;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Radius <= 0)
            return;
        if (!Wheel.TryGetTarget(out var picture) || picture == null)
            Wheel.SetTarget(picture = Draw());
        dc.DrawImage(picture, new Rect(Center.X - Radius, Center.Y - Radius, 2 * Radius, 2 * Radius));
        var angle = Hue * Math.PI / 180;
        var color = Rgb.FromHsv(Hue, Saturation, 1);
        Marker(dc, Center + new Vector(Math.Cos(angle), -Math.Sin(angle)) * (Saturation * Radius), Color.FromRgb(color.R, color.G, color.B));
    }

    private static BitmapSource Draw()
    {
        const double middle = Pixels / 2.0;
        var data = new byte[Pixels * Pixels * 4];
        for (var y = 0; y < Pixels; y++)
        {
            for (var x = 0; x < Pixels; x++)
            {
                var (dx, dy) = (x + 0.5 - middle, middle - y - 0.5);
                var distance = Math.Sqrt(dx * dx + dy * dy);
                var alpha = Math.Clamp(middle - distance, 0, 1);
                if (alpha == 0)
                    continue;
                var c = Rgb.FromHsv(Math.Atan2(dy, dx) * 180 / Math.PI, Math.Min(1, distance / middle), 1);
                var i = (y * Pixels + x) * 4;
                (data[i], data[i + 1], data[i + 2], data[i + 3]) = (c.B, c.G, c.R, (byte)(255 * alpha));
            }
        }
        var picture = BitmapSource.Create(Pixels, Pixels, 96, 96, PixelFormats.Bgra32, null, data, Pixels * 4);
        picture.Freeze();
        return picture;
    }
}

/// <summary>From black to the full color.</summary>
public sealed class BrightnessBar : ColorSurface
{
    private Color _full = Colors.White;

    public double Value { get; private set; } = 1;

    public void Show(Color full, double value)
    {
        (_full, Value) = (full, value);
        InvalidateVisual();
    }

    protected override void PickAt(Point at) => Value = Math.Clamp((at.X - 9) / Math.Max(1, ActualWidth - 18), 0, 1);

    protected override void OnRender(DrawingContext dc)
    {
        var (w, h) = (ActualWidth, ActualHeight);
        if (w <= 18)
            return;
        // Without this, only the bar itself could be pressed and not the edge around it.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        dc.DrawRoundedRectangle(new LinearGradientBrush(Colors.Black, _full, 0), null, new Rect(0, h / 2 - 6, w, 12), 6, 6);
        Marker(dc, new Point(9 + Value * (w - 18), h / 2), Palette.Over(Color.FromArgb((byte)(255 * Value), _full.R, _full.G, _full.B), Colors.Black));
    }
}
