using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RigWatch.App.Theme;

namespace RigWatch.App.Controls;

public sealed record PlotAxis(double Min, double Max, IReadOnlyList<(double At, string Text)> Ticks, string Title, bool Log = false)
{
    internal double Share(double v) => Log
        ? (Math.Log2(Math.Max(v, 1e-9)) - Math.Log2(Min)) / (Math.Log2(Max) - Math.Log2(Min))
        : (v - Min) / (Max - Min);

    internal double Value(double share) => Log
        ? Math.Pow(2, Math.Log2(Min) + share * (Math.Log2(Max) - Math.Log2(Min)))
        : Min + share * (Max - Min);

    /// <summary>An axis from 0 with about five round steps that ends above <paramref name="max"/>.</summary>
    public static PlotAxis FromZero(double max, string title, Func<double, string>? format = null) => Between(0, max, title, format);

    public static PlotAxis Between(double min, double max, string title, Func<double, string>? format = null)
    {
        var raw = Math.Max(max - min, 1e-6) / 5;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = new[] { 1, 2, 2.5, 5, 10 }.First(s => s * magnitude >= raw * 0.999) * magnitude;
        var (from, to) = (Math.Floor(min / step + 1e-9) * step, Math.Ceiling(max / step - 1e-9) * step);
        if (to <= from)
            to = from + step;
        var ticks = new List<(double, string)>();
        for (var i = 0; from + i * step <= to + step / 1000; i++)
            ticks.Add((from + i * step, format?.Invoke(from + i * step) ?? (from + i * step).ToString("#,0.##", CultureInfo.CurrentCulture)));
        return new PlotAxis(from, to, ticks, title);
    }
}

public abstract record PlotMark;

/// <summary>One band of a stack. NaN leaves a gap.</summary>
public sealed record PlotArea(IReadOnlyList<double> X, IReadOnlyList<double> From, IReadOnlyList<double> To, Color Color) : PlotMark;

public sealed record PlotLine(IReadOnlyList<Point> Points, Color Color, string? EndLabel = null) : PlotMark;

/// <param name="Label">Drawn beside the dot when there is room; the list next to the chart always has it.</param>
/// <param name="Tag">What the dot stands for. Dots without one don't react to the mouse.</param>
public sealed record PlotDot(Point At, Color Color, double Radius, string? Label = null, object? Tag = null, double Opacity = 1) : PlotMark;

/// <summary>A dashed line across the plot, such as the size of the card.</summary>
public sealed record PlotLimit(double Y, string Text) : PlotMark;

/// <param name="Index">Position in the snap list, or -1.</param>
public sealed record PlotHover(int Index, PlotDot? Dot, Point Mouse);

/// <summary>
/// Draws the graphs on the Insights page: areas, lines and labelled dots on one pair of axes. The page decides what is
/// drawn and what the tooltip says.
/// <para>
/// The mouse only redraws <see cref="_top"/>. There can be well over a thousand dots, and Windows usually draws them without
/// the graphics card here, so drawing them again for every move makes the graph unusable.
/// </para>
/// </summary>
public sealed class InsightPlot : FrameworkElement
{
    /// <summary>A dot answers to the mouse from this far away.</summary>
    private const double Reach = 24;

    private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Brush Surface = Palette.Brush(Palette.Card);
    private static readonly Brush TickInk = Palette.Brush(Palette.TextSecondary);
    private static readonly Brush LabelInk = Palette.Brush(Palette.Text);

    private PlotAxis? _x, _y;
    private IReadOnlyList<PlotMark> _marks = Array.Empty<PlotMark>();
    private IReadOnlyList<double>? _snap;
    private IReadOnlyList<PlotDot> _targets = Array.Empty<PlotDot>();
    private Rect _area;
    private PlotHover? _hover;

    // Bottom to top, all above what OnRender draws. The faint dots are kept as a finished picture, so a tooltip that moves
    // over them doesn't have them drawn again either.
    private readonly Layer _faint = new(), _front = new(), _top = new();
    private readonly Layer[] _layers;

    public InsightPlot()
    {
        ClipToBounds = true;
        Focusable = false;
        _layers = new[] { _faint, _front, _top };
        foreach (var layer in _layers)
            AddVisualChild(layer);
    }

    /// <summary>A drawing the mouse passes through, which saves searching its shapes on every move.</summary>
    private sealed class Layer : DrawingVisual
    {
        protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;
    }

    protected override int VisualChildrenCount => _layers.Length;

    protected override Visual GetVisualChild(int index) => _layers[index];

    /// <summary>The empty parts receive the mouse too.</summary>
    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) => new PointHitTestResult(this, hitTestParameters.HitPoint);

    /// <summary>The mouse moved to another dot or step, or away (null).</summary>
    public event Action<PlotHover?>? Hover;

    /// <param name="snapX">When given, the whole height reacts and a vertical line jumps between these positions.</param>
    public void Show(PlotAxis x, PlotAxis y, IReadOnlyList<PlotMark> marks, IReadOnlyList<double>? snapX = null)
    {
        (_x, _y, _marks, _snap) = (x, y, marks, snapX);
        _targets = marks.OfType<PlotDot>().Where(d => d.Tag != null).ToList();
        if (_hover != null)
            Update(IsMouseOver ? Mouse.GetPosition(this) : null, always: true);
        InvalidateVisual();
    }

    public void Clear()
    {
        (_x, _y, _marks, _snap, _targets, _hover) = (null, null, Array.Empty<PlotMark>(), null, Array.Empty<PlotDot>(), null);
        InvalidateVisual();
    }

    private Point At(double x, double y) => new(_area.Left + _x!.Share(x) * _area.Width, _area.Bottom - _y!.Share(y) * _area.Height);

    protected override void OnMouseMove(MouseEventArgs e) => Update(e.GetPosition(this));

    protected override void OnMouseLeave(MouseEventArgs e) => Update(null);

    private void Update(Point? mouse, bool always = false)
    {
        PlotHover? next = null;
        if (mouse is { } m && _x != null && _area.Width > 0)
        {
            if (_snap is { Count: > 0 } snap)
            {
                if (m.X >= _area.Left - 4 && m.X <= _area.Right + 4 && m.Y >= _area.Top && m.Y <= _area.Bottom)
                {
                    var at = _x.Value((m.X - _area.Left) / _area.Width);
                    next = new PlotHover(Enumerable.Range(0, snap.Count).MinBy(i => Math.Abs(snap[i] - at)), null, m);
                }
            }
            else if (_targets.MinBy(d => (At(d.At.X, d.At.Y) - m).LengthSquared) is { } dot && (At(dot.At.X, dot.At.Y) - m).Length <= Reach)
            {
                next = new PlotHover(-1, dot, m);
            }
        }
        if (next == null && _hover == null && !always)
            return;
        var changed = next?.Index != _hover?.Index || !ReferenceEquals(next?.Dot, _hover?.Dot);
        _hover = next;
        Hover?.Invoke(next);
        if (changed)
            DrawTop();
    }

    private FormattedText Text(string text, Brush ink, double size = 11.5) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        if (_x == null || _y == null || ActualWidth < 120 || ActualHeight < 100)
        {
            foreach (var layer in _layers)
                layer.RenderOpen().Close();
            return;
        }

        var yTicks = _y.Ticks.Select(t => (t.At, Text: Text(t.Text, TickInk))).ToList();
        var ends = _marks.OfType<PlotLine>().Where(l => l.EndLabel != null).Select(l => Text(l.EndLabel!, LabelInk).Width).DefaultIfEmpty(0).Max();
        var left = yTicks.Max(t => t.Text.Width) + 12;
        _area = new Rect(new Point(left, 28), new Point(Math.Max(left + 40, ActualWidth - Math.Max(18, ends + 14)), ActualHeight - 42));

        // Axes and grid: solid hairlines that stay in the background.
        var grid = new Pen(Palette.Brush(Palette.Grid), 1);
        foreach (var (at, text) in yTicks)
        {
            var y = Math.Round(At(_x.Min, at).Y) + 0.5;
            dc.DrawLine(grid, new Point(_area.Left, y), new Point(_area.Right, y));
            dc.DrawText(text, new Point(_area.Left - 8 - text.Width, y - text.Height / 2));
        }
        dc.DrawText(Text(_y.Title, TickInk), new Point(0, 2));
        var lastRight = double.NegativeInfinity;
        foreach (var (at, label) in _x.Ticks)
        {
            var text = Text(label, TickInk);
            var x = At(at, _y.Min).X;
            var start = Math.Clamp(x - text.Width / 2, 0, Math.Max(0, ActualWidth - text.Width));
            dc.DrawLine(grid, new Point(Math.Round(x) + 0.5, _area.Bottom), new Point(Math.Round(x) + 0.5, _area.Bottom + 4));
            if (start < lastRight + 10)
                continue;
            dc.DrawText(text, new Point(start, _area.Bottom + 7));
            lastRight = start + text.Width;
        }
        var title = Text(_x.Title, TickInk);
        dc.DrawText(title, new Point(_area.Left + (_area.Width - title.Width) / 2, _area.Bottom + 24));

        foreach (var area in _marks.OfType<PlotArea>())
            DrawArea(dc, area);
        foreach (var limit in _marks.OfType<PlotLimit>())
        {
            var y = Math.Round(At(_x.Min, limit.Y).Y) + 0.5;
            dc.DrawLine(new Pen(TickInk, 1.5) { DashStyle = new DashStyle(new[] { 4.0, 2.7 }, 0) }, new Point(_area.Left, y), new Point(_area.Right, y));
            var text = Text(limit.Text, TickInk);
            dc.DrawText(text, new Point(_area.Right - text.Width - 4, y - text.Height - 2));
        }

        // Faint dots first, so that lines and the dots that matter stay on top.
        var dots = _marks.OfType<PlotDot>().ToList();
        using (var faint = _faint.RenderOpen())
        {
            foreach (var kind in dots.Where(d => d.Opacity < 1).GroupBy(d => (d.Color, d.Opacity)))
            {
                var (color, opacity) = kind.Key;
                var ink = Palette.Brush(Color.FromArgb((byte)Math.Round(255 * opacity), color.R, color.G, color.B));
                foreach (var dot in kind)
                    faint.DrawEllipse(ink, null, At(dot.At.X, dot.At.Y), dot.Radius, dot.Radius);
            }
        }
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (_faint.CacheMode is not BitmapCache cache || cache.RenderAtScale != scale)
            _faint.CacheMode = new BitmapCache(scale);

        using (var front = _front.RenderOpen())
        {
            foreach (var line in _marks.OfType<PlotLine>())
                DrawLine(front, line);
            foreach (var dot in dots.Where(d => d.Opacity >= 1))
                DrawDot(front, dot);
            DrawLabels(front, dots);
        }
        DrawTop();
    }

    /// <summary>What follows the mouse: a vertical line, or a ring around the dot.</summary>
    private void DrawTop()
    {
        using var dc = _top.RenderOpen();
        if (_hover == null || _x == null || _y == null)
            return;
        if (_hover.Dot is { } dot)
        {
            DrawDot(dc, dot);
            dc.DrawEllipse(null, new Pen(LabelInk, 1.5), At(dot.At.X, dot.At.Y), dot.Radius + 3, dot.Radius + 3);
        }
        else if (_snap != null && _hover.Index >= 0 && _hover.Index < _snap.Count)
        {
            var x = Math.Round(At(_snap[_hover.Index], _y.Min).X) + 0.5;
            dc.DrawLine(new Pen(TickInk, 1), new Point(x, _area.Top), new Point(x, _area.Bottom));
        }
    }

    private void DrawArea(DrawingContext dc, PlotArea a)
    {
        var fill = Palette.Brush(a.Color);
        var gap = new Pen(Surface, 1.5) { LineJoin = PenLineJoin.Round };
        for (var i = 0; i < a.X.Count;)
        {
            if (double.IsNaN(a.To[i])) { i++; continue; }
            var from = i;
            while (i < a.X.Count && !double.IsNaN(a.To[i])) i++;
            var top = Enumerable.Range(from, i - from).Select(k => At(a.X[k], a.To[k])).ToList();
            var bottom = Enumerable.Range(from, i - from).Select(k => At(a.X[k], a.From[k])).ToList();
            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                g.BeginFigure(top[0], true, true);
                g.PolyLineTo(top.Skip(1).Concat(Enumerable.Reverse(bottom)).ToList(), false, false);
            }
            dc.DrawGeometry(fill, null, shape);
            // A sliver of background separates the bands, except where a band is too thin to spare it.
            for (var k = 1; k < top.Count; k++)
                if (bottom[k].Y - top[k].Y > 5 && bottom[k - 1].Y - top[k - 1].Y > 5)
                    dc.DrawLine(gap, top[k - 1], top[k]);
        }
    }

    private void DrawLine(DrawingContext dc, PlotLine line)
    {
        if (line.Points.Count == 0)
            return;
        var points = line.Points.Select(p => At(p.X, p.Y)).ToList();
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(points[0], false, false);
            g.PolyLineTo(points.Skip(1).ToList(), true, true);
        }
        dc.DrawGeometry(null, new Pen(Palette.Brush(line.Color), 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, shape);
    }

    private void DrawDot(DrawingContext dc, PlotDot dot)
    {
        var at = At(dot.At.X, dot.At.Y);
        dc.DrawEllipse(Surface, null, at, dot.Radius + 2, dot.Radius + 2);
        dc.DrawEllipse(Palette.Brush(dot.Color), null, at, dot.Radius, dot.Radius);
    }

    /// <summary>Each label goes where it covers nothing: right, left, above or below its dot. One that fits nowhere is left out.</summary>
    private void DrawLabels(DrawingContext dc, IReadOnlyList<PlotDot> dots)
    {
        var taken = dots.Where(d => d.Opacity >= 1).Select(d => (Dot: (PlotDot?)d, Box: Around(At(d.At.X, d.At.Y), d.Radius + 2))).ToList();
        foreach (var line in _marks.OfType<PlotLine>().Where(l => l.EndLabel != null && l.Points.Count > 0))
        {
            var text = Text(line.EndLabel!, LabelInk);
            var end = At(line.Points[^1].X, line.Points[^1].Y);
            var box = new Rect(end.X + 10, end.Y - text.Height / 2, text.Width, text.Height);
            if (box.Right > ActualWidth || taken.Any(t => t.Box.IntersectsWith(box)))
                continue;
            dc.DrawText(text, box.TopLeft);
            taken.Add((null, box));
        }
        foreach (var dot in _marks.OfType<PlotDot>().Where(d => d.Label != null))
        {
            var text = Text(dot.Label!, LabelInk);
            var (at, r) = (At(dot.At.X, dot.At.Y), dot.Radius + 6);
            var spots = new[]
            {
                new Point(at.X + r, at.Y - text.Height / 2), new Point(at.X - r - text.Width, at.Y - text.Height / 2),
                new Point(at.X - text.Width / 2, at.Y - r - text.Height), new Point(at.X - text.Width / 2, at.Y + r),
            };
            foreach (var spot in spots)
            {
                var box = new Rect(spot, new Size(text.Width, text.Height));
                if (!_area.Contains(box) || taken.Any(t => !ReferenceEquals(t.Dot, dot) && t.Box.IntersectsWith(box)))
                    continue;
                // Keeps grid lines from running through the words.
                dc.DrawRectangle(Surface, null, box);
                dc.DrawText(text, spot);
                taken.Add((null, box));
                break;
            }
        }
    }

    private static Rect Around(Point p, double r) => new(p.X - r, p.Y - r, 2 * r, 2 * r);
}
