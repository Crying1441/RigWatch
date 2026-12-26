using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using VRAMbo.App.Charts;
using VRAMbo.App.Theme;
using VRAMbo.Core.Model;
using VRAMbo.Core.Query;
using VRAMbo.Core.Rules;
using ScottPlot;
using ScottPlot.Plottables;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Ellipse = System.Windows.Shapes.Ellipse;
using Palette = VRAMbo.App.Theme.Palette;

namespace VRAMbo.App.Controls;

/// <summary>A legend chip and its series state.</summary>
public sealed partial class SeriesItem : ObservableObject
{
    public SeriesItem(string key, string name, string unit, Color color, bool rightAxis)
    {
        Key = key;
        Name = name;
        Unit = unit;
        Color = color;
        Brush = Palette.Brush(color);
        RightAxis = rightAxis;
    }

    public string Key { get; }
    public string Name { get; }
    public string Unit { get; }
    public Color Color { get; }
    public Brush Brush { get; }
    public bool RightAxis { get; }

    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private string _valueText = "";
}

/// <summary>
/// The shared interactive time-series chart: timeframe presets, wheel zoom, drag pan, Ctrl+drag box zoom,
/// an overview strip with a draggable window, a crosshair tooltip, min/max bands, threshold lines, event
/// markers and LLM session shading. Data loads in the background at a resolution matched to the view.
/// </summary>
public partial class TimeSeriesChart : UserControl
{
    private const int MaxPoints = 2000;
    private const long MinViewMs = 30_000;
    private const double OverviewEdgePx = 7;

    private static readonly (string Label, TimeSpan? Span)[] Presets =
    {
        ("15m", TimeSpan.FromMinutes(15)), ("1h", TimeSpan.FromHours(1)), ("6h", TimeSpan.FromHours(6)),
        ("24h", TimeSpan.FromHours(24)), ("7d", TimeSpan.FromDays(7)), ("30d", TimeSpan.FromDays(30)),
        ("1y", TimeSpan.FromDays(365)), ("All", null),
    };

    private readonly ObservableCollection<SeriesItem> _series = new();
    private readonly Dictionary<string, LoadedSeries> _data = new();
    private readonly Dictionary<string, LoadedSeries> _overviewData = new();
    private readonly DispatcherTimer _debounce;
    private IReadOnlyList<EventRecord> _events = Array.Empty<EventRecord>();
    private IReadOnlyList<LlmSessionRecord> _sessions = Array.Empty<LlmSessionRecord>();

    private long _rangeFrom, _rangeTo, _viewFrom, _viewTo;
    private long _loadedFrom, _loadedTo;
    private bool _live = true;
    private TimeSpan? _presetSpan = TimeSpan.FromHours(1);
    private bool _isAllPreset;
    private int _loadVersion;
    private long _lastLiveLoadMs;
    private long _lastOverviewLoadMs;
    private bool _subscribed;
    private bool _overviewDirty;
    private int _lookVersion = Appearance.Version;

    private enum Drag { None, Pan, Box, OverviewMove, OverviewLeft, OverviewRight }
    private Drag _drag;
    private System.Windows.Point _dragStartWpf;
    private Pixel _dragStartPx;
    private long _dragViewFrom, _dragViewTo;
    private double _dragOverviewX;
    private bool _dragMoved;
    private VerticalLine? _crosshair;
    private HorizontalSpan? _overviewWindow;

    public TimeSeriesChart()
    {
        InitializeComponent();
        Legend.ItemsSource = _series;

        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            _ = LoadAsync(includeOverview: _overviewDirty);
        };

        foreach (var (label, span) in Presets)
        {
            var b = new ToggleButton { Content = label, Style = (Style)FindResource("RwSegment"), Tag = span };
            b.Click += (_, _) => SetPreset(span);
            PresetPanel.Children.Add(b);
        }

        InitPlot(MainPlot, compact: false);
        InitPlot(OverviewPlot, compact: true);
        OverviewPlot.Plot.Axes.Left.TickLabelStyle.IsVisible = false;
        OverviewPlot.Plot.Axes.Left.MajorTickStyle.Length = 0;
        OverviewPlot.Plot.Axes.Left.MinorTickStyle.Length = 0;
        OverviewPlot.Plot.Grid.IsVisible = false;
        OverviewPlot.Plot.Layout.Fixed(new PixelPadding(52, 52, 18, 2));

        MainPlot.PreviewMouseLeftButtonDown += OnPlotMouseDown;
        MainPlot.PreviewMouseMove += OnPlotMouseMove;
        // The buttons need the room more than this note does.
        // What matters least goes first when the window is narrow or the menu is wide.
        Toolbar.SizeChanged += (_, _) =>
        {
            static Visibility From(double needed, double width) => width < needed ? Visibility.Collapsed : Visibility.Visible;
            SourceText.Visibility = From(780, Toolbar.ActualWidth);
            CustomLabel.Visibility = From(690, Toolbar.ActualWidth);
            SmoothToggle.Visibility = LockYToggle.Visibility = From(590, Toolbar.ActualWidth);
            BandToggle.Visibility = From(520, Toolbar.ActualWidth);
        };
        MainPlot.PreviewMouseLeftButtonUp += OnPlotMouseUp;
        MainPlot.PreviewMouseWheel += OnPlotWheel;
        MainPlot.MouseLeave += (_, _) => HideTip();
        OverviewPlot.PreviewMouseLeftButtonDown += OnOverviewDown;
        OverviewPlot.PreviewMouseMove += OnOverviewMove;
        OverviewPlot.PreviewMouseLeftButtonUp += OnOverviewUp;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        var now = Core.Model.TimeUtil.NowMs();
        _rangeTo = _viewTo = now;
        _rangeFrom = _viewFrom = now - (long)_presetSpan.Value.TotalMilliseconds;
        UpdateToolbarState();
    }

    // ------------------------------------------------------------------ public API

    public static readonly DependencyProperty ShowOverviewProperty = DependencyProperty.Register(
        nameof(ShowOverview), typeof(bool), typeof(TimeSeriesChart),
        new PropertyMetadata(true, (d, e) => ((TimeSeriesChart)d).OverviewHost.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed));

    public bool ShowOverview
    {
        get => (bool)GetValue(ShowOverviewProperty);
        set => SetValue(ShowOverviewProperty, value);
    }

    public static readonly DependencyProperty ShowToolbarProperty = DependencyProperty.Register(
        nameof(ShowToolbar), typeof(bool), typeof(TimeSeriesChart),
        new PropertyMetadata(true, (d, e) => ((TimeSeriesChart)d).Toolbar.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed));

    public bool ShowToolbar
    {
        get => (bool)GetValue(ShowToolbarProperty);
        set => SetValue(ShowToolbarProperty, value);
    }

    /// <summary>Extra toolbar content, e.g. a pop-out or collapse button.</summary>
    public object? ToolbarExtra
    {
        get => ExtraPresenter.Content;
        set => ExtraPresenter.Content = value;
    }

    /// <summary>Raised when the user clicks a shaded LLM session. Defaults to opening it in Sessions.</summary>
    public event Action<long>? SessionClicked;

    public IReadOnlyList<string> Keys => _series.Select(s => s.Key).ToList();

    public (long From, long To) VisibleRange => (_viewFrom, _viewTo);

    public void SetSeries(IEnumerable<string> keys)
    {
        var services = AppServices.Current;
        var hidden = _series.Where(s => !s.IsVisible).Select(s => s.Key).ToHashSet();
        _series.Clear();
        var shown = keys.Distinct().ToList();
        foreach (var key in shown)
        {
            var info = services.Monitor.Sensor(key);
            var right = info?.Category is not SensorCategory.Temperature;
            _series.Add(new SeriesItem(key, info?.Name ?? key, info?.Unit ?? "", shown.Count == 1 ? Palette.ForCard(key) : Palette.For(key), right)
            {
                IsVisible = !hidden.Contains(key),
            });
        }
        _data.Clear();
        _overviewData.Clear();
        UpdateLegendValues();
        Reload();
    }

    /// <summary>Shows the last <paramref name="span"/> and follows new data. Null shows all history.</summary>
    public void SetPreset(TimeSpan? span)
    {
        var now = Core.Model.TimeUtil.NowMs();
        _presetSpan = span;
        _isAllPreset = span == null;
        _live = true;
        _rangeTo = _viewTo = now;
        _rangeFrom = _viewFrom = span is { } s ? now - (long)s.TotalMilliseconds : AppServices.Current.Loader.EarliestMs();
        if (_viewTo - _viewFrom < MinViewMs)
            _rangeFrom = _viewFrom = now - (long)TimeSpan.FromHours(1).TotalMilliseconds;
        UpdateToolbarState();
        Reload();
    }

    /// <summary>Shows a fixed historical range and stops following live data.</summary>
    public void SetFixedRange(long fromMs, long toMs, long? viewFromMs = null, long? viewToMs = null)
    {
        _presetSpan = null;
        _isAllPreset = false;
        _live = false;
        _rangeFrom = fromMs;
        _rangeTo = Math.Max(toMs, fromMs + MinViewMs);
        _viewFrom = viewFromMs ?? _rangeFrom;
        _viewTo = viewToMs ?? _rangeTo;
        UpdateToolbarState();
        Reload();
    }

    // ------------------------------------------------------------------ lifecycle

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
            return;
        _subscribed = true;
        AppServices.Current.Tick += OnTick;
        AppServices.Current.SettingsChanged += OnSettingsChanged;
        Appearance.Changed += FollowLook;
        FollowLook();
        if (_live)
            SetPreset(_presetSpan);
        else
            Reload();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
            return;
        _subscribed = false;
        AppServices.Current.Tick -= OnTick;
        AppServices.Current.SettingsChanged -= OnSettingsChanged;
        Appearance.Changed -= FollowLook;
        _debounce.Stop();
    }

    private void OnSettingsChanged() => Render();

    /// <summary>The plots have their own copies of the colors.</summary>
    private void FollowLook()
    {
        if (_lookVersion == Appearance.Version)
            return;
        _lookVersion = Appearance.Version;
        ChartStyle.Apply(MainPlot.Plot);
        ChartStyle.Apply(OverviewPlot.Plot, compact: true);
        // The strip below has colors of its own, and loading only the graph above it would leave them as they were.
        _overviewDirty = true;
        if (_series.Count > 0)
            SetSeries(Keys);
    }

    private void OnTick(Sample sample)
    {
        UpdateLegendValues(sample);
        if (!_live || _drag != Drag.None)
            return;

        var now = sample.TimestampMs;
        var viewSpan = _viewTo - _viewFrom;
        var rangeSpan = _rangeTo - _rangeFrom;
        _viewTo = now;
        _viewFrom = now - viewSpan;
        _rangeTo = now;
        _rangeFrom = _isAllPreset ? _rangeFrom : now - rangeSpan;

        // Short views read the in-memory ring and refresh every tick; long views refresh less often.
        var refreshMs = viewSpan <= SeriesShaper.HourMs ? 0 : viewSpan <= SeriesShaper.DayMs ? 5_000 : 30_000;
        if (now - _lastLiveLoadMs >= refreshMs)
        {
            _lastLiveLoadMs = now;
            _ = LoadAsync(includeOverview: now - _lastOverviewLoadMs >= Math.Max(10_000, refreshMs));
        }
        else
        {
            ApplyLimits();
            UpdateOverviewWindow();
            MainPlot.Refresh();
            OverviewPlot.Refresh();
        }
    }

    // ------------------------------------------------------------------ loading

    private void Reload()
    {
        _debounce.Stop();
        _ = LoadAsync(includeOverview: true);
    }

    private void ScheduleReload()
    {
        // Only reload when the view moved outside the prefetched range or zoomed enough to change resolution.
        var span = _viewTo - _viewFrom;
        var loadedSpan = _loadedTo - _loadedFrom;
        if (!_overviewDirty && _viewFrom >= _loadedFrom && _viewTo <= _loadedTo && span * 3 >= loadedSpan / 2 && span * 3 <= loadedSpan * 2)
            return;
        _debounce.Stop();
        _debounce.Start();
    }

    private async Task LoadAsync(bool includeOverview)
    {
        if (!IsLoaded || _series.Count == 0)
            return;

        // This load replaces one that may have been about to bring the strip up to date.
        includeOverview |= _overviewDirty;
        var version = ++_loadVersion;
        var keys = _series.Select(s => s.Key).ToList();
        var viewFrom = _viewFrom;
        var viewTo = _viewTo;
        var span = viewTo - viewFrom;
        var now = Core.Model.TimeUtil.NowMs();

        // Prefetch one view-width on either side so panning stays smooth.
        var loadFrom = viewFrom - span;
        var loadTo = Math.Min(viewTo + span, now + span / 10);
        var rangeFrom = Math.Min(_rangeFrom, viewFrom);
        var rangeTo = Math.Max(_rangeTo, viewTo);
        var loader = AppServices.Current.Loader;
        var plotWidth = Math.Max(400, (int)(MainPlot.ActualWidth * 1.25));
        var points = Math.Min(MaxPoints, plotWidth) * 3;

        var result = await Task.Run(() =>
        {
            var main = keys.Select(k => loader.LoadForView(k, loadFrom, loadTo, viewFrom, viewTo, points)).ToList();
            var overview = includeOverview
                ? keys.Select(k => loader.LoadForView(k, rangeFrom, rangeTo, rangeFrom, rangeTo, 500)).ToList()
                : null;
            var overlays = loader.LoadOverlays(Math.Min(loadFrom, rangeFrom), Math.Max(loadTo, rangeTo));
            return (main, overview, overlays);
        });

        if (version != _loadVersion)
            return;

        _loadedFrom = loadFrom;
        _loadedTo = loadTo;
        _data.Clear();
        foreach (var s in result.main)
            _data[s.Key] = s;
        if (result.overview != null)
        {
            _overviewDirty = false;
            _lastOverviewLoadMs = now;
            _overviewData.Clear();
            foreach (var s in result.overview)
                _overviewData[s.Key] = s;
        }
        _events = result.overlays.Events;
        _sessions = result.overlays.Sessions;

        var source = result.main.FirstOrDefault()?.Source;
        SourceText.Text = source switch
        {
            SeriesSource.Ring => $"{AppServices.Current.Settings.PollSeconds} s samples",
            SeriesSource.Fine => "10 s buckets",
            SeriesSource.History => $"{AppServices.Current.Settings.HistoryIntervalMinutes} min buckets",
            SeriesSource.Long => "hourly buckets",
            _ => "",
        };

        Render();
        if (result.overview != null)
            RenderOverview();
    }

    // ------------------------------------------------------------------ rendering

    private static void InitPlot(ScottPlot.WPF.WpfPlot wpf, bool compact)
    {
        wpf.UserInputProcessor.Disable();
        wpf.Menu = null;
        ChartStyle.Apply(wpf.Plot, compact);
        var axis = wpf.Plot.Axes.DateTimeTicksBottom();
        if (axis.TickGenerator is ScottPlot.TickGenerators.DateTimeAutomatic ticks)
            ticks.LabelFormatter = dt => FormatTick(dt, wpf.Plot.Axes.Bottom.Range.Span);
        ChartStyle.Apply(wpf.Plot, compact);
    }

    /// <summary>Tick labels sized to the visible span (OADate days) instead of a full timestamp on every tick.</summary>
    private static string FormatTick(DateTime dt, double spanDays)
    {
        if (spanDays < 10.0 / 1440)
            return dt.ToString("h:mm:ss tt");
        if (spanDays < 1.5)
            return dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("ddd MMM d") : dt.ToString("h:mm tt");
        if (spanDays < 8)
            return dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("ddd MMM d") : dt.ToString("ddd h tt");
        if (spanDays < 400)
            return dt.ToString("MMM d");
        return dt.ToString("MMM yyyy");
    }

    private static double X(long ms) => Core.Model.TimeUtil.ToLocal(ms).ToOADate();

    private static long Ms(double x) => Core.Model.TimeUtil.FromLocal(DateTime.FromOADate(x));

    private void Render()
    {
        var plot = MainPlot.Plot;
        plot.Clear();

        var settings = AppServices.Current.Settings;
        var visible = _series.Where(s => s.IsVisible).ToList();
        var anyLeft = false;
        var anyRight = false;
        var any = false;

        foreach (var item in visible)
        {
            if (!_data.TryGetValue(item.Key, out var loaded) || loaded.Points.Count == 0)
                continue;
            any = true;
            var yAxis = item.RightAxis ? plot.Axes.Right : plot.Axes.Left;
            if (item.RightAxis) anyRight = true; else anyLeft = true;

            var p = loaded.Points;
            var avg = SmoothToggle.IsChecked == true ? SeriesShaper.MovingAverage(p.Avg, 5) : p.Avg;
            var color = Palette.Sp(item.Color);
            foreach (var (start, count) in Segments(p.Avg))
            {
                var xs = new double[count];
                for (var i = 0; i < count; i++)
                    xs[i] = X(p.Times[start + i]);
                var ys = avg.AsSpan(start, count).ToArray();

                if (BandToggle.IsChecked == true && count > 1 && loaded.Source != SeriesSource.Ring)
                {
                    var band = plot.Add.FillY(xs, p.Min.AsSpan(start, count).ToArray(), p.Max.AsSpan(start, count).ToArray());
                    band.FillColor = color.WithAlpha(38);
                    band.LineWidth = 0;
                    band.Axes.YAxis = yAxis;

                    // Outline the peaks so a short spike stays visible even when it is one bucket wide.
                    var peak = plot.Add.ScatterLine(xs, p.Max.AsSpan(start, count).ToArray(), color.WithAlpha(95));
                    peak.LineWidth = 1;
                    peak.Axes.YAxis = yAxis;
                }

                if (count == 1)
                {
                    var m = plot.Add.Marker(xs[0], ys[0], MarkerShape.FilledCircle, 5, color);
                    m.Axes.YAxis = yAxis;
                    continue;
                }
                var line = plot.Add.ScatterLine(xs, ys, color);
                line.LineWidth = 2;
                line.Axes.YAxis = yAxis;
            }
        }

        // Scale memory to what is fitted and percentages to 100, so a chart's top edge never looks like the maximum.
        _rightFull = FullScale(visible.Where(s => s.RightAxis && _data.TryGetValue(s.Key, out var d) && d.Points.Count > 0).ToList());
        if (_rightFull is { Label: { } fullLabel } full)
        {
            var top = plot.Add.HorizontalLine(full.Value, 1, Palette.Sp(Palette.TextMuted), LinePattern.Solid);
            top.Axes.YAxis = plot.Axes.Right;
            top.LabelText = fullLabel;
            top.LabelFontSize = 10;
            top.LabelBackgroundColor = Palette.Sp(Palette.Border);
            top.LabelFontColor = Palette.Sp(Palette.Text);
            top.EnableAutoscale = false;
            PlaceLabel(top, right: true);
        }

        // Alert thresholds for visible sensors.
        var thresholds = new List<(double Value, bool Right)>();
        foreach (var rule in settings.AlertRules.Where(r => r.Enabled && r.Kind == AlertKind.Threshold))
        {
            var item = visible.FirstOrDefault(s => s.Key == rule.SensorKey);
            if (item == null || !_data.ContainsKey(item.Key))
                continue;
            var hl = plot.Add.HorizontalLine(rule.Threshold, 1, ChartStyle.Severity(rule.Severity).WithAlpha(170), LinePattern.Dashed);
            hl.Axes.YAxis = item.RightAxis ? plot.Axes.Right : plot.Axes.Left;
            hl.LabelText = $"{rule.Threshold:0}";
            hl.LabelFontSize = 10;
            hl.LabelBackgroundColor = ChartStyle.Severity(rule.Severity).WithAlpha(200);
            hl.LabelFontColor = Palette.Sp(Palette.OnStatus);
            hl.EnableAutoscale = false;
            PlaceLabel(hl, item.RightAxis);
            thresholds.Add((rule.Threshold, item.RightAxis));
        }

        // LLM sessions as shaded regions; past ~2 weeks they turn into noise, so only the active one is kept.
        var now = Core.Model.TimeUtil.NowMs();
        var longView = _viewTo - _viewFrom > 14 * SeriesShaper.DayMs;
        foreach (var s in _sessions.Where(s => !longView || s.EndMs == null))
        {
            var span = plot.Add.HorizontalSpan(X(s.StartMs), X(s.EndMs ?? now));
            span.FillColor = Palette.Sp(Palette.Session, 26);
            span.LineWidth = 0;
            span.EnableAutoscale = false;
        }

        // Event markers; long views keep only critical ones.
        foreach (var e in _events.Where(e => !longView || e.Severity == Severity.Critical).Take(200))
        {
            var vl = plot.Add.VerticalLine(X(e.TimestampMs), 1, ChartStyle.Severity(e.Severity).WithAlpha(150), LinePattern.Dotted);
            vl.EnableAutoscale = false;
        }

        _crosshair = plot.Add.VerticalLine(0, 1, Palette.Sp(Palette.TextMuted, 160), LinePattern.Dashed);
        _crosshair.IsVisible = false;
        _crosshair.EnableAutoscale = false;

        plot.Axes.Left.TickLabelStyle.IsVisible = anyLeft || !anyRight;
        plot.Axes.Right.TickLabelStyle.IsVisible = anyRight;
        plot.Axes.Left.Label.Text = anyLeft ? "°C" : "";
        plot.Axes.Right.Label.Text = anyRight
            ? string.Join(" · ", visible.Where(v => v.RightAxis && _data.ContainsKey(v.Key)).Select(v => v.Unit).Where(u => u.Length > 0).Distinct())
            : "";

        _thresholdsForFit = thresholds;
        EmptyText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        ApplyLimits();
        MainPlot.Refresh();
    }

    /// <summary>Puts a line's label upright on the axis it is measured against.</summary>
    private static void PlaceLabel(HorizontalLine line, bool right)
    {
        line.LabelRotation = 0;
        line.LabelOppositeAxis = right;
        line.ManualLabelAlignment = right ? Alignment.MiddleLeft : Alignment.MiddleRight;
    }

    private List<(double Value, bool Right)> _thresholdsForFit = new();
    private (double Value, string? Label)? _rightFull;

    private static (double Value, string? Label)? FullScale(IReadOnlyList<SeriesItem> items)
    {
        if (items.Count == 0)
            return null;
        if (items.All(i => i.Unit == "%"))
            return (100, null);
        if (items.Any(i => i.Unit != "GB"))
            return null;
        var capacities = items.Select(i => AppServices.Current.Monitor.Capacity(i.Key)).ToList();
        if (capacities.Any(c => c == null))
            return null;
        var largest = capacities.Max(c => c!.Value.Total);
        var nominal = capacities.First(c => c!.Value.Total == largest)!.Value.Nominal;
        // The page file grows and shrinks, so this limit is only today's.
        return (largest, $"{nominal:0.#} GB" + (items.Any(i => i.Key == SensorKeys.RamCommit) ? " now" : ""));
    }

    private static IEnumerable<(int Start, int Count)> Segments(double[] values)
    {
        var start = -1;
        for (var i = 0; i <= values.Length; i++)
        {
            var gap = i == values.Length || double.IsNaN(values[i]);
            if (!gap && start < 0)
                start = i;
            else if (gap && start >= 0)
            {
                yield return (start, i - start);
                start = -1;
            }
        }
    }

    private void ApplyLimits()
    {
        var plot = MainPlot.Plot;
        plot.Axes.SetLimitsX(X(_viewFrom), X(_viewTo));
        if (LockYToggle.IsChecked == true)
            return;

        FitY(false, plot.Axes.Left);
        FitY(true, plot.Axes.Right);
    }

    private void FitY(bool right, IYAxis axis)
    {
        double lo = double.MaxValue, hi = double.MinValue;
        var band = BandToggle.IsChecked == true;
        foreach (var item in _series.Where(s => s.IsVisible && s.RightAxis == right))
        {
            if (!_data.TryGetValue(item.Key, out var d))
                continue;
            var p = d.Points;
            for (var i = 0; i < p.Count; i++)
            {
                if (p.Times[i] < _viewFrom || p.Times[i] > _viewTo || double.IsNaN(p.Avg[i]))
                    continue;
                lo = Math.Min(lo, band ? p.Min[i] : p.Avg[i]);
                hi = Math.Max(hi, band ? p.Max[i] : p.Avg[i]);
            }
        }
        if (right && _rightFull is { } full)
        {
            // Windows can grow the page file, so committed memory may once have been above today's maximum.
            MainPlot.Plot.Axes.SetLimitsY(0, Math.Max(full.Value, hi) * 1.04, axis);
            return;
        }
        if (lo > hi)
        {
            MainPlot.Plot.Axes.SetLimitsY(0, 100, axis);
            return;
        }

        // Pull a nearby alert threshold into view so the margin to it is visible.
        foreach (var (value, r) in _thresholdsForFit)
            if (r == right && value >= hi && value - hi <= Math.Max(15, (hi - lo) * 0.5))
                hi = value;

        var pad = Math.Max((hi - lo) * 0.08, right ? 1 : 2);
        var bottom = lo - pad;
        if (lo >= 0 && bottom < 0)
            bottom = 0;
        MainPlot.Plot.Axes.SetLimitsY(bottom, hi + pad, axis);
    }

    private void RenderOverview()
    {
        var plot = OverviewPlot.Plot;
        plot.Clear();
        var rangeFrom = Math.Min(_rangeFrom, _viewFrom);
        var rangeTo = Math.Max(_rangeTo, _viewTo);

        // Each series is normalized to 0..1 so its shape is readable regardless of units.
        foreach (var item in _series.Where(s => s.IsVisible))
        {
            if (!_overviewData.TryGetValue(item.Key, out var d) || d.Points.Count < 2)
                continue;
            var p = d.Points;
            var valid = p.Avg.Where(v => !double.IsNaN(v)).ToArray();
            if (valid.Length == 0)
                continue;
            var lo = valid.Min();
            var hi = valid.Max();
            var range = Math.Max(1e-9, hi - lo);
            foreach (var (start, count) in Segments(p.Avg))
            {
                if (count < 2)
                    continue;
                var xs = new double[count];
                var ys = new double[count];
                for (var i = 0; i < count; i++)
                {
                    xs[i] = X(p.Times[start + i]);
                    ys[i] = (p.Avg[start + i] - lo) / range;
                }
                var line = plot.Add.ScatterLine(xs, ys, Palette.Sp(item.Color, 190));
                line.LineWidth = 1.2f;
            }
        }

        foreach (var s in _sessions)
        {
            var span = plot.Add.HorizontalSpan(X(s.StartMs), X(s.EndMs ?? Core.Model.TimeUtil.NowMs()));
            span.FillColor = Palette.Sp(Palette.Session, 40);
            span.LineWidth = 0;
        }

        _overviewWindow = plot.Add.HorizontalSpan(X(_viewFrom), X(_viewTo));
        _overviewWindow.FillColor = Palette.Sp(Palette.Accent, 34);
        _overviewWindow.LineColor = Palette.Sp(Palette.Accent, 170);
        _overviewWindow.LineWidth = 1;

        plot.Axes.SetLimitsX(X(rangeFrom), X(rangeTo));
        plot.Axes.SetLimitsY(-0.1, 1.15);
        OverviewPlot.Refresh();
    }

    private void UpdateOverviewWindow()
    {
        if (_overviewWindow == null)
            return;
        _overviewWindow.X1 = X(_viewFrom);
        _overviewWindow.X2 = X(_viewTo);
        OverviewPlot.Plot.Axes.SetLimitsX(X(Math.Min(_rangeFrom, _viewFrom)), X(Math.Max(_rangeTo, _viewTo)));
    }

    private void UpdateLegendValues(Sample? sample = null)
    {
        var services = AppServices.Current;
        foreach (var item in _series)
        {
            var v = sample?.Get(item.Key) ?? services.Monitor.Ring.Latest(item.Key);
            item.ValueText = v is null ? "n/a" : $"{AppServices.Format(v, item.Unit)} {item.Unit}".Trim();
        }
    }

    private void UpdateToolbarState()
    {
        foreach (ToggleButton b in PresetPanel.Children)
        {
            var span = (TimeSpan?)b.Tag;
            b.IsChecked = _live && (span == _presetSpan) && (span != null || _isAllPreset);
        }
        CustomButton.IsChecked = !_live && _presetSpan == null;
        LiveToggle.IsChecked = _live;
        LiveDot.Opacity = _live ? 1 : 0.35;
    }

    // ------------------------------------------------------------------ main plot interaction

    private Pixel PixelOf(MouseEventArgs e) => MainPlot.GetPlotPixelPosition(e);

    private void OnPlotMouseDown(object sender, MouseButtonEventArgs e)
    {
        HideTip();
        if (e.ClickCount == 2)
        {
            if (_presetSpan != null || _isAllPreset)
                SetPreset(_presetSpan);
            else
            {
                _viewFrom = _rangeFrom;
                _viewTo = _rangeTo;
                Reload();
            }
            e.Handled = true;
            return;
        }

        _dragStartPx = PixelOf(e);
        _dragStartWpf = e.GetPosition(Overlay);
        _dragViewFrom = _viewFrom;
        _dragViewTo = _viewTo;
        _dragMoved = false;
        _drag = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? Drag.Box : Drag.Pan;
        MainPlot.CaptureMouse();
        e.Handled = true;
    }

    private void OnPlotMouseMove(object sender, MouseEventArgs e)
    {
        var px = PixelOf(e);
        if (_drag == Drag.Pan)
        {
            var dx = px.X - _dragStartPx.X;
            if (Math.Abs(dx) > 3)
                _dragMoved = true;
            if (!_dragMoved)
                return;
            var width = Math.Max(1, MainPlot.Plot.LastRender.DataRect.Width);
            var span = _dragViewTo - _dragViewFrom;
            var shift = (long)(-dx / width * span);
            var now = Core.Model.TimeUtil.NowMs();
            shift = Math.Min(shift, now + span / 20 - _dragViewTo);
            _viewFrom = _dragViewFrom + shift;
            _viewTo = _dragViewTo + shift;
            if (_live && shift < 0)
            {
                _live = false;
                UpdateToolbarState();
            }
            ExpandRangeToView();
            ApplyLimits();
            UpdateOverviewWindow();
            MainPlot.Refresh();
            OverviewPlot.Refresh();
            ScheduleReload();
            return;
        }

        if (_drag == Drag.Box)
        {
            var p = e.GetPosition(Overlay);
            _dragMoved = Math.Abs(p.X - _dragStartWpf.X) > 3;
            BoxRect.Visibility = Visibility.Visible;
            Canvas.SetLeft(BoxRect, Math.Min(p.X, _dragStartWpf.X));
            Canvas.SetTop(BoxRect, 0);
            BoxRect.Width = Math.Abs(p.X - _dragStartWpf.X);
            BoxRect.Height = Overlay.ActualHeight;
            return;
        }

        ShowTip(px, e.GetPosition(Overlay));
    }

    private void OnPlotMouseUp(object sender, MouseButtonEventArgs e)
    {
        MainPlot.ReleaseMouseCapture();
        var drag = _drag;
        _drag = Drag.None;

        if (drag == Drag.Box)
        {
            BoxRect.Visibility = Visibility.Collapsed;
            if (_dragMoved)
            {
                var a = Ms(MainPlot.Plot.GetCoordinates(_dragStartPx).X);
                var b = Ms(MainPlot.Plot.GetCoordinates(PixelOf(e)).X);
                if (Math.Abs(b - a) >= MinViewMs)
                {
                    _viewFrom = Math.Min(a, b);
                    _viewTo = Math.Max(a, b);
                    _live = false;
                    UpdateToolbarState();
                    Reload();
                }
            }
            return;
        }

        if (drag == Drag.Pan && !_dragMoved)
        {
            var x = Ms(MainPlot.Plot.GetCoordinates(PixelOf(e)).X);
            var now = Core.Model.TimeUtil.NowMs();
            var session = _sessions.FirstOrDefault(s => x >= s.StartMs && x <= (s.EndMs ?? now));
            if (session != null)
            {
                if (SessionClicked != null)
                    SessionClicked(session.Id);
                else
                    AppServices.Current.ShowSession(session.Id);
            }
        }
        else if (drag == Drag.Pan)
        {
            _debounce.Stop();
            _ = LoadAsync(includeOverview: _overviewDirty);
        }
    }

    private void OnPlotWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        HideTip();
        var factor = e.Delta > 0 ? 0.8 : 1.25;
        var now = Core.Model.TimeUtil.NowMs();
        var span = _viewTo - _viewFrom;
        var newSpan = Math.Max(MinViewMs, (long)(span * factor));
        var maxSpan = Math.Max(now - AppServices.Current.Loader.EarliestMs(), SeriesShaper.HourMs) * 11 / 10;
        newSpan = Math.Min(newSpan, maxSpan);

        if (_live)
        {
            _viewTo = now;
            _viewFrom = now - newSpan;
        }
        else
        {
            var anchor = Ms(MainPlot.Plot.GetCoordinates(PixelOf(e)).X);
            var frac = span > 0 ? (double)(anchor - _viewFrom) / span : 0.5;
            frac = Math.Clamp(frac, 0, 1);
            _viewFrom = anchor - (long)(newSpan * frac);
            _viewTo = _viewFrom + newSpan;
            if (_viewTo > now)
            {
                _viewTo = now;
                _viewFrom = now - newSpan;
            }
        }
        ExpandRangeToView();
        ApplyLimits();
        UpdateOverviewWindow();
        MainPlot.Refresh();
        OverviewPlot.Refresh();
        ScheduleReload();
    }

    private void ExpandRangeToView()
    {
        if (_viewFrom < _rangeFrom) { _rangeFrom = _viewFrom; _overviewDirty = true; }
        if (_viewTo > _rangeTo) { _rangeTo = _viewTo; _overviewDirty = true; }
    }

    // ------------------------------------------------------------------ tooltip

    private void ShowTip(Pixel px, System.Windows.Point wpfPos)
    {
        var rect = MainPlot.Plot.LastRender.DataRect;
        if (px.X < rect.Left || px.X > rect.Right || px.Y < rect.Top || px.Y > rect.Bottom || _data.Count == 0)
        {
            HideTip();
            return;
        }

        var x = MainPlot.Plot.GetCoordinates(px).X;
        var ms = Ms(x);
        TipPanel.Children.Clear();
        var spanMs = _viewTo - _viewFrom;
        var format = spanMs <= 2 * SeriesShaper.DayMs ? "ddd HH:mm:ss" : "MMM d, HH:mm";
        TipPanel.Children.Add(new TextBlock
        {
            Text = Core.Model.TimeUtil.ToLocal(ms).ToString(format, CultureInfo.CurrentCulture),
            Foreground = (Brush)FindResource("RwTextSecondaryBrush"),
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 4),
        });

        var anyRow = false;
        foreach (var item in _series.Where(s => s.IsVisible))
        {
            if (!_data.TryGetValue(item.Key, out var d) || d.Points.Count == 0)
                continue;
            var i = Nearest(d.Points.Times, ms);
            if (i < 0 || double.IsNaN(d.Points.Avg[i]))
                continue;
            var tolerance = Math.Max(spanMs / 50, 5_000);
            if (Math.Abs(d.Points.Times[i] - ms) > tolerance)
                continue;
            anyRow = true;
            var p = d.Points;
            var text = $"{AppServices.Format(p.Avg[i], item.Unit)} {item.Unit}";
            if (p.Max[i] - p.Min[i] > 0.05)
                text += $"   {AppServices.Format(p.Min[i], item.Unit)}–{AppServices.Format(p.Max[i], item.Unit)}";
            TipPanel.Children.Add(Row(item.Brush, item.Name, text));
        }

        var pxPerMs = rect.Width / Math.Max(1.0, spanMs);
        foreach (var e in _events.Where(e => Math.Abs(e.TimestampMs - ms) * pxPerMs <= 6).Take(3))
        {
            anyRow = true;
            TipPanel.Children.Add(new TextBlock
            {
                Text = e.Message,
                Foreground = Palette.Brush(Palette.For(e.Severity)),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            });
        }
        var now = Core.Model.TimeUtil.NowMs();
        var session = _sessions.FirstOrDefault(s => ms >= s.StartMs && ms <= (s.EndMs ?? now));
        if (session != null)
        {
            anyRow = true;
            TipPanel.Children.Add(new TextBlock
            {
                Text = $"LLM session: {Core.Sessions.Harness.Display(session.Process)}{(session.Summary.Model is { } model ? $" · {model}" : "")} (click to open)",
                Foreground = Palette.Brush(Palette.Session),
                FontSize = 11,
                Margin = new Thickness(0, 4, 0, 0),
            });
        }

        if (!anyRow)
        {
            HideTip();
            return;
        }

        if (_crosshair != null)
        {
            _crosshair.X = x;
            _crosshair.IsVisible = true;
            MainPlot.Refresh();
        }
        Tip.Visibility = Visibility.Visible;
        Tip.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        var left = wpfPos.X + 14;
        if (left + Tip.DesiredSize.Width > Overlay.ActualWidth)
            left = wpfPos.X - Tip.DesiredSize.Width - 14;
        var top = Math.Clamp(wpfPos.Y - Tip.DesiredSize.Height / 2, 0, Math.Max(0, Overlay.ActualHeight - Tip.DesiredSize.Height));
        Canvas.SetLeft(Tip, Math.Max(0, left));
        Canvas.SetTop(Tip, top);
    }

    private static FrameworkElement Row(Brush dot, string name, string value)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 110 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var e = new Ellipse { Width = 7, Height = 7, Fill = dot, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = System.Windows.VerticalAlignment.Center };
        var n = new TextBlock { Text = name, FontSize = 12, Foreground = Palette.Brush(Palette.Text), Margin = new Thickness(0, 0, 12, 0) };
        var v = new TextBlock { Text = value, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Palette.Brush(Palette.Text) };
        Grid.SetColumn(n, 1);
        Grid.SetColumn(v, 2);
        grid.Children.Add(e);
        grid.Children.Add(n);
        grid.Children.Add(v);
        return grid;
    }

    private static int Nearest(long[] times, long t)
    {
        if (times.Length == 0)
            return -1;
        var i = Array.BinarySearch(times, t);
        if (i >= 0)
            return i;
        i = ~i;
        if (i == 0) return 0;
        if (i >= times.Length) return times.Length - 1;
        return t - times[i - 1] <= times[i] - t ? i - 1 : i;
    }

    private void HideTip()
    {
        Tip.Visibility = Visibility.Collapsed;
        if (_crosshair is { IsVisible: true })
        {
            _crosshair.IsVisible = false;
            MainPlot.Refresh();
        }
    }

    // ------------------------------------------------------------------ overview interaction

    private void OnOverviewDown(object sender, MouseButtonEventArgs e)
    {
        var px = OverviewPlot.GetPlotPixelPosition(e);
        var plot = OverviewPlot.Plot;
        var leftPx = plot.GetPixel(new Coordinates(X(_viewFrom), 0)).X;
        var rightPx = plot.GetPixel(new Coordinates(X(_viewTo), 0)).X;
        var edge = OverviewEdgePx * OverviewPlot.DisplayScale;

        if (Math.Abs(px.X - leftPx) <= edge)
            _drag = Drag.OverviewLeft;
        else if (Math.Abs(px.X - rightPx) <= edge)
            _drag = Drag.OverviewRight;
        else
        {
            _drag = Drag.OverviewMove;
            if (px.X < leftPx || px.X > rightPx)
            {
                // Jump the window to the click, then keep dragging from there.
                var center = Ms(plot.GetCoordinates(px).X);
                var span = _viewTo - _viewFrom;
                MoveView(center - span / 2, center + span / 2);
            }
        }

        _dragOverviewX = plot.GetCoordinates(px).X;
        _dragViewFrom = _viewFrom;
        _dragViewTo = _viewTo;
        if (_live)
        {
            _live = false;
            UpdateToolbarState();
        }
        OverviewPlot.CaptureMouse();
        e.Handled = true;
    }

    private void OnOverviewMove(object sender, MouseEventArgs e)
    {
        var plot = OverviewPlot.Plot;
        var px = OverviewPlot.GetPlotPixelPosition(e);
        if (_drag is not (Drag.OverviewMove or Drag.OverviewLeft or Drag.OverviewRight))
        {
            var leftPx = plot.GetPixel(new Coordinates(X(_viewFrom), 0)).X;
            var rightPx = plot.GetPixel(new Coordinates(X(_viewTo), 0)).X;
            var edge = OverviewEdgePx * OverviewPlot.DisplayScale;
            OverviewPlot.Cursor = Math.Abs(px.X - leftPx) <= edge || Math.Abs(px.X - rightPx) <= edge
                ? Cursors.SizeWE
                : px.X > leftPx && px.X < rightPx ? Cursors.SizeAll : Cursors.Hand;
            return;
        }

        var x = plot.GetCoordinates(px).X;
        var deltaMs = Ms(x) - Ms(_dragOverviewX);
        switch (_drag)
        {
            case Drag.OverviewMove:
                MoveView(_dragViewFrom + deltaMs, _dragViewTo + deltaMs);
                break;
            case Drag.OverviewLeft:
                MoveView(Math.Min(_dragViewFrom + deltaMs, _dragViewTo - MinViewMs), _dragViewTo);
                break;
            case Drag.OverviewRight:
                MoveView(_dragViewFrom, Math.Max(_dragViewTo + deltaMs, _dragViewFrom + MinViewMs));
                break;
        }
    }

    private void OnOverviewUp(object sender, MouseButtonEventArgs e)
    {
        OverviewPlot.ReleaseMouseCapture();
        _drag = Drag.None;
        _debounce.Stop();
        _ = LoadAsync(includeOverview: false);
    }

    private void MoveView(long from, long to)
    {
        var rangeFrom = Math.Min(_rangeFrom, _viewFrom);
        var rangeTo = Math.Max(_rangeTo, _viewTo);
        var span = to - from;
        if (from < rangeFrom) { from = rangeFrom; to = from + span; }
        if (to > rangeTo) { to = rangeTo; from = Math.Max(rangeFrom, to - span); }
        _viewFrom = from;
        _viewTo = to;
        ApplyLimits();
        UpdateOverviewWindow();
        MainPlot.Refresh();
        OverviewPlot.Refresh();
        ScheduleReload();
    }

    // ------------------------------------------------------------------ toolbar handlers

    private void OnLiveClick(object sender, RoutedEventArgs e)
    {
        if (_live)
        {
            _live = false;
            UpdateToolbarState();
            return;
        }
        var span = _viewTo - _viewFrom;
        _presetSpan ??= TimeSpan.FromMilliseconds(Math.Max(span, _rangeTo - _rangeFrom));
        _isAllPreset = false;
        _live = true;
        var now = Core.Model.TimeUtil.NowMs();
        _viewTo = now;
        _viewFrom = now - span;
        _rangeTo = now;
        _rangeFrom = now - (long)_presetSpan.Value.TotalMilliseconds;
        UpdateToolbarState();
        Reload();
    }

    private void OnDisplayToggle(object sender, RoutedEventArgs e) => Render();

    private void OnLegendToggle(object sender, RoutedEventArgs e)
    {
        Render();
        RenderOverview();
    }

    private void OnCustomClick(object sender, RoutedEventArgs e)
    {
        var from = Core.Model.TimeUtil.ToLocal(_viewFrom);
        var to = Core.Model.TimeUtil.ToLocal(_viewTo);
        FromDate.SelectedDate = from.Date;
        FromTime.Text = from.ToString("HH:mm");
        ToDate.SelectedDate = to.Date;
        ToTime.Text = to.ToString("HH:mm");
        CustomPopup.IsOpen = true;
    }

    private void OnCustomPopupClosed(object? sender, EventArgs e) => UpdateToolbarState();

    private void OnCustomApply(object sender, RoutedEventArgs e)
    {
        if (FromDate.SelectedDate is not { } fd || ToDate.SelectedDate is not { } td)
            return;
        TimeSpan.TryParse(FromTime.Text, CultureInfo.CurrentCulture, out var ft);
        if (!TimeSpan.TryParse(ToTime.Text, CultureInfo.CurrentCulture, out var tt))
            tt = new TimeSpan(23, 59, 0);
        var from = Core.Model.TimeUtil.FromLocal(fd.Date + ft);
        var to = Core.Model.TimeUtil.FromLocal(td.Date + tt);
        if (to <= from)
            return;
        CustomPopup.IsOpen = false;
        SetFixedRange(from, to);
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        ExportMenu.PlacementTarget = (UIElement)sender;
        ExportMenu.IsOpen = true;
    }

    private void OnExportPng(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "PNG image|*.png", FileName = $"vrambo-{DateTime.Now:yyyyMMdd-HHmm}.png" };
        if (dlg.ShowDialog() != true)
            return;
        var scale = MainPlot.DisplayScale;
        MainPlot.Plot.SavePng(dlg.FileName, (int)(MainPlot.ActualWidth * scale), (int)(MainPlot.ActualHeight * scale));
    }

    private void OnExportCsv(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "CSV file|*.csv", FileName = $"vrambo-{DateTime.Now:yyyyMMdd-HHmm}.csv" };
        if (dlg.ShowDialog() != true)
            return;
        var sb = new StringBuilder("time_local,time_utc_ms,sensor,unit,avg,min,max\n");
        foreach (var item in _series.Where(s => s.IsVisible))
        {
            if (!_data.TryGetValue(item.Key, out var d))
                continue;
            var p = d.Points;
            for (var i = 0; i < p.Count; i++)
            {
                if (p.Times[i] < _viewFrom || p.Times[i] > _viewTo || double.IsNaN(p.Avg[i]))
                    continue;
                sb.Append(Core.Model.TimeUtil.ToLocal(p.Times[i]).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                  .Append(p.Times[i]).Append(',')
                  .Append(item.Key).Append(',')
                  .Append(item.Unit).Append(',')
                  .Append(p.Avg[i].ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
                  .Append(p.Min[i].ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
                  .Append(p.Max[i].ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
            }
        }
        File.WriteAllText(dlg.FileName, sb.ToString());
    }
}
