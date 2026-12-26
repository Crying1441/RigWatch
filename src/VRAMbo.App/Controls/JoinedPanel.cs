using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VRAMbo.App.Theme;
using VRAMbo.App.ViewModels;

namespace VRAMbo.App.Controls;

/// <summary>
/// Dashboard cards as one sheet with thin lines between them. The cells share the width, and the height as well while there
/// is room. An expanded card gets a row to itself.
/// </summary>
public sealed class JoinedPanel : Panel
{
    private const double MinCell = 232, MinRow = 150, MaxRow = 215;

    private readonly List<(UIElement Child, Rect Place)> _places = new();
    private readonly List<(Point From, Point To)> _lines = new();

    /// <summary>The height the sheet fills when its cards don't need more.</summary>
    public static readonly DependencyProperty FillHeightProperty = DependencyProperty.Register(nameof(FillHeight), typeof(double), typeof(JoinedPanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double FillHeight
    {
        get => (double)GetValue(FillHeightProperty);
        set => SetValue(FillHeightProperty, value);
    }

    private static bool Expanded(UIElement child) => child is FrameworkElement { DataContext: CardViewModel { IsExpanded: true } };

    /// <summary>As many columns as fit, or one or two fewer when that leaves fewer cells empty.</summary>
    internal static int Columns(double width, int cards)
    {
        var most = Math.Max(1, (int)(width / MinCell));
        if (cards <= 1 || most == 1)
            return 1;
        if (cards <= most)
            return cards;
        return Enumerable.Range(Math.Max(2, most - 2), most - Math.Max(2, most - 2) + 1)
            .OrderBy(c => (c - cards % c) % c).ThenByDescending(c => c).First();
    }

    private double Plan(double width)
    {
        _places.Clear();
        _lines.Clear();
        var cards = InternalChildren.Cast<UIElement>().ToList();
        var columns = Columns(width, cards.Count(c => !Expanded(c)));

        // Rows first, so that their height can be shared out.
        var rows = new List<List<UIElement>>();
        foreach (var card in cards)
        {
            if (Expanded(card) || rows.Count == 0 || rows[^1].Count == columns || Expanded(rows[^1][0]))
                rows.Add(new());
            rows[^1].Add(card);
        }
        var small = rows.Count(r => !Expanded(r[0]));
        var taken = (rows.Count - small) * MetricCard.ExpandedHeight;
        var height = small == 0 ? 0 : Math.Clamp((FillHeight - taken) / small, MinRow, MaxRow);

        var y = 0.0;
        foreach (var row in rows)
        {
            var whole = Expanded(row[0]);
            var h = whole ? MetricCard.ExpandedHeight : height;
            for (var i = 0; i < row.Count; i++)
            {
                _places.Add((row[i], whole ? new Rect(0, y, width, h) : new Rect(width / columns * i, y, width / columns, h)));
                if (!whole && i > 0)
                    _lines.Add((new Point(width / columns * i, y), new Point(width / columns * i, y + h)));
            }
            // The line after the last card of an unfinished row, so that it is closed like the others.
            if (!whole && row.Count < columns)
                _lines.Add((new Point(width / columns * row.Count, y), new Point(width / columns * row.Count, y + h)));
            y += h;
            if (row != rows[^1])
                _lines.Add((new Point(0, y), new Point(width, y)));
        }
        return y;
    }

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsFinite(available.Width) ? available.Width : 800;
        var height = Plan(width);
        foreach (var (child, place) in _places)
            child.Measure(place.Size);
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        Plan(final.Width);
        foreach (var (child, place) in _places)
            child.Arrange(place);
        InvalidateVisual();
        return final;
    }

    protected override void OnRender(DrawingContext dc)
    {
        // Rectangles on whole pixels: a line of one pixel would be smeared over two.
        var brush = Palette.Brush(Palette.Border);
        foreach (var (from, to) in _lines)
            dc.DrawRectangle(brush, null, from.X == to.X ? new Rect(Math.Round(from.X), from.Y, 1, to.Y - from.Y) : new Rect(from.X, Math.Round(from.Y), to.X - from.X, 1));
    }
}
