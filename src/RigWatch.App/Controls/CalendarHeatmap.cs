using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RigWatch.App.Theme;

namespace RigWatch.App.Controls;

/// <summary>A year of days as small squares, a column per week. Darker squares had less going on.</summary>
public sealed class CalendarHeatmap : FrameworkElement
{
    public const int Weeks = 53;
    private const double Gap = 3, LeftWidth = 34, TopHeight = 20, MaxCell = 19;

    private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Brush Ink = Palette.Brush(Palette.TextSecondary);

    private DateOnly _first, _last;
    private Func<DateOnly, int>? _level;
    private DateOnly? _hover;
    private double _cell;

    /// <summary>The first square: the start of the week 52 weeks before the one <paramref name="today"/> is in.</summary>
    public static DateOnly FirstDay(DateOnly today)
    {
        var back = ((int)today.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        return today.AddDays(-back - 7 * (Weeks - 1));
    }

    public event Action<DateOnly?, Point>? Hover;
    public event Action<DateOnly>? DayClicked;

    /// <param name="level">0 (nothing) to 5 for a day.</param>
    public void Show(DateOnly today, Func<DateOnly, int> level)
    {
        (_first, _last, _level) = (FirstDay(today), today, level);
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 1000 : available.Width;
        _cell = Math.Clamp((width - LeftWidth) / Weeks - Gap, 4, MaxCell);
        return new Size(width, TopHeight + 7 * (_cell + Gap));
    }

    private Rect Box(DateOnly day)
    {
        var n = day.DayNumber - _first.DayNumber;
        return new Rect(LeftWidth + n / 7 * (_cell + Gap), TopHeight + n % 7 * (_cell + Gap), _cell, _cell);
    }

    private DateOnly? DayAt(Point p)
    {
        // The gap belongs to the square before it, so there are no dead spots between days.
        var (week, row) = ((int)Math.Floor((p.X - LeftWidth) / (_cell + Gap)), (int)Math.Floor((p.Y - TopHeight) / (_cell + Gap)));
        if (_level == null || week is < 0 or >= Weeks || row is < 0 or > 6)
            return null;
        var day = _first.AddDays(week * 7 + row);
        return day <= _last ? day : null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        var day = DayAt(p);
        Cursor = day != null ? Cursors.Hand : null;
        if (day != _hover)
            InvalidateVisual();
        _hover = day;
        Hover?.Invoke(day, p);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = null;
        Hover?.Invoke(null, default);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (DayAt(e.GetPosition(this)) is { } day)
            DayClicked?.Invoke(day);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (_level == null)
            return;
        FormattedText Text(string s) => new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11.5, Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        for (var row = 1; row < 7; row += 2)
        {
            var text = Text(_first.AddDays(row).ToString("ddd", CultureInfo.CurrentCulture));
            dc.DrawText(text, new Point(0, TopHeight + row * (_cell + Gap) + (_cell - text.Height) / 2));
        }
        var lastRight = double.NegativeInfinity;
        for (var day = _first; day <= _last; day = day.AddDays(1))
        {
            var box = Box(day);
            if (day.Day == 1 || day == _first)
            {
                var text = Text(day.ToString(day.Month == 1 ? "MMM yyyy" : "MMM", CultureInfo.CurrentCulture));
                // A month that starts mid-week is named above the first full column.
                var x = day.Day == 1 && box.Y > TopHeight ? box.X + _cell + Gap : box.X;
                if (x > lastRight + 8 && x + text.Width <= ActualWidth && (day.Day == 1 || day.Day < 15))
                {
                    dc.DrawText(text, new Point(x, 0));
                    lastRight = x + text.Width;
                }
            }
            dc.DrawRoundedRectangle(Palette.Brush(Palette.UsageLevels[Math.Clamp(_level(day), 0, 5)]),
                day == _hover ? new Pen(Palette.Brush(Palette.Text), 1.5) : null, box, 3, 3);
        }
    }
}
