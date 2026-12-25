using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using RigWatch.App.Theme;
using RigWatch.Core.Model;
using Orientation = System.Windows.Controls.Orientation;
using Palette = RigWatch.App.Theme.Palette;

namespace RigWatch.App.Views;

public sealed record SessionRow(LlmSessionRecord Record)
{
    private LlmSessionSummary S => Record.Summary;
    public string Started => TimeUtil.ToLocal(Record.StartMs).ToString("MMM d, HH:mm");
    public string Duration => Format(TimeSpan.FromSeconds(S.DurationSeconds)) + (Record.EndMs == null ? " (live)" : "");
    public string App => Core.Sessions.Harness.Display(Record.Process);
    public string Label => S.Model ?? "Unknown model";
    public string Speed => S.AvgTokensPerSecond is { } v ? $"{v:0.#}" : "—";
    public string Tokens => S.OutputTokens > 0 ? $"{S.OutputTokens:N0}" : "—";
    public string PerToken => S.JoulesPerToken is { } v ? $"{v:0.0}" : "—";
    public string PeakTemperatures => S.PeakGpuCore is not { } core ? "n/a" : S.PeakMemoryJunction is { } memory ? $"{core:0} / {memory:0} °C" : $"{core:0} °C";
    public string PeakVram => S.PeakVramGb is { } v ? $"{v:0.0} GB" : "n/a";
    public string AvgPower => S.AvgPowerW is { } v ? $"{v:0} W" : "n/a";
    public string Throttled => S.ThermalThrottleSeconds > 0 ? $"{S.ThermalThrottleSeconds:0} s thermal"
        : S.PowerThrottleSeconds > 0 ? $"{S.PowerThrottleSeconds:0} s power" : "—";
    public string Energy => (S.EnergyWh >= 100 ? $"{S.EnergyWh:0} Wh" : $"{S.EnergyWh:0.#} Wh")
                            + (AppServices.Current.Cost(S.EnergyWh) is { } cost ? $" · {cost}" : "");

    private static string Format(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{t.Minutes}m {t.Seconds:00}s";
}

public partial class SessionsPage : UserControl
{
    private static readonly (string Key, string Name)[] CompareMetrics =
    {
        (SensorKeys.GpuTempCore, "GPU core temperature"),
        (SensorKeys.GpuTempMemory, "GPU memory junction"),
        (SensorKeys.GpuPower, "GPU power"),
        (SensorKeys.GpuVramUsed, "VRAM used"),
        (SensorKeys.GpuLoadCore, "GPU utilization"),
        (SensorKeys.GpuVramLlm, "VRAM held by the model"),
        (SensorKeys.GpuFanPct, "GPU fan"),
    };

    private static readonly string[] SessionKeys =
    {
        SensorKeys.GpuTempCore, SensorKeys.GpuTempMemory, SensorKeys.GpuPower, SensorKeys.GpuVramPct, SensorKeys.GpuLoadCore,
    };

    private const string AllApps = "All apps";
    private bool _filling;

    public SessionsPage()
    {
        InitializeComponent();
        AppFilter.Items.Add(AllApps);
        AppFilter.SelectedIndex = 0;
        MetricCombo.ItemsSource = CompareMetrics.Select(m => new { m.Key, m.Name }).ToList();
        MetricCombo.SelectedIndex = 0;
        ChartStyle.Apply(ComparePlot.Plot);
        ComparePlot.Plot.Axes.Bottom.Label.Text = "Minutes since session start";
        SessionChart.SessionClicked += _ => { };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                Refresh();
        };
        AppServices.Current.SessionChanged += s =>
        {
            if (IsVisible && s == null)
                Refresh();
        };
        // The tracker counts a finished reply with the next sample.
        AppServices.Current.ModelsChanged += async () =>
        {
            await Task.Delay(1500);
            if (IsVisible)
                Refresh();
        };
    }

    public void Select(long sessionId)
    {
        AppFilter.SelectedIndex = 0;
        Refresh();
        var row = Grid.Items.OfType<SessionRow>().FirstOrDefault(r => r.Record.Id == sessionId);
        if (row != null)
        {
            Grid.SelectedItems.Clear();
            Grid.SelectedItem = row;
            Grid.ScrollIntoView(row);
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => Refresh();

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && IsVisible)
            Refresh();
    }

    /// <summary>Offers the apps that have sessions, keeping the current choice.</summary>
    private void FillFilter(IEnumerable<string> apps)
    {
        var items = apps.Distinct().Order().Prepend(AllApps).ToList();
        if (items.SequenceEqual(AppFilter.Items.Cast<string>()))
            return;
        var chosen = AppFilter.SelectedItem as string;
        _filling = true;
        AppFilter.Items.Clear();
        foreach (var item in items)
            AppFilter.Items.Add(item);
        AppFilter.SelectedItem = chosen != null && items.Contains(chosen) ? chosen : AllApps;
        _filling = false;
    }

    private void Refresh()
    {
        var selected = Grid.SelectedItems.OfType<SessionRow>().Select(r => r.Record.Id).ToHashSet();
        // The running session is only saved once a minute; show its current numbers instead.
        var live = AppServices.Current.Monitor.Sessions.Current;
        var rows = AppServices.Current.Monitor.Db.QuerySessions(0, long.MaxValue)
            .Select(r => new SessionRow(r.EndMs == null && live != null && live.StartMs == r.StartMs ? r with { Summary = live } : r)).ToList();
        FillFilter(rows.Select(r => r.App));
        if (AppFilter.SelectedItem is string app && app != AllApps)
            rows = rows.Where(r => r.App == app).ToList();
        Grid.ItemsSource = rows;
        ShowTotals(rows.Where(r => r.Record.StartMs >= TimeUtil.NowMs() - 30L * 86_400_000).Select(r => r.Record.Summary).ToList());
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var row in rows.Where(r => selected.Contains(r.Record.Id)))
            Grid.SelectedItems.Add(row);
    }

    private void ShowTotals(IReadOnlyList<LlmSessionSummary> recent)
    {
        var time = TimeSpan.FromSeconds(recent.Sum(s => s.DurationSeconds));
        var tokens = recent.Sum(s => s.OutputTokens);
        var energy = recent.Sum(s => s.EnergyWh);
        TotalSessions.Text = $"{recent.Count:N0}";
        TotalTime.Text = time.TotalHours >= 1 ? $"{(int)time.TotalHours} h {time.Minutes} min" : $"{time.TotalMinutes:0} min";
        TotalTokens.Text = tokens > 0 ? $"{tokens:N0}" : "—";
        TotalEnergy.Text = (energy >= 1000 ? $"{energy / 1000:0.00} kWh" : $"{energy:0.#} Wh")
                           + (AppServices.Current.Cost(energy) is { } cost ? $"  ·  {cost}" : "");
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => ShowSelection();

    private void OnMetricChanged(object sender, SelectionChangedEventArgs e) => ShowSelection();

    private void ShowSelection()
    {
        var rows = Grid.SelectedItems.OfType<SessionRow>().OrderBy(r => r.Record.StartMs).ToList();
        PickText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SingleView.Visibility = rows.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        CompareView.Visibility = rows.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;

        if (rows.Count == 1)
        {
            var r = rows[0].Record;
            var end = r.EndMs ?? TimeUtil.NowMs();
            var pad = Math.Max(60_000, (end - r.StartMs) / 20);
            SingleTitle.Text = $"{rows[0].App}  ·  {rows[0].Label}  ·  {rows[0].Started}  ·  {rows[0].Duration}";
            SessionChart.SetSeries(SessionKeys);
            SessionChart.SetFixedRange(r.StartMs - pad, end + pad);
        }
        else if (rows.Count >= 2)
        {
            RenderCompare(rows.Take(4).ToList());
        }
    }

    private void RenderCompare(List<SessionRow> rows)
    {
        var key = MetricCombo.SelectedValue as string ?? SensorKeys.GpuTempCore;
        var unit = AppServices.Current.Unit(key);
        var colors = new[] { Palette.Cyan, Palette.Orange, Palette.Magenta, Palette.Green };
        var plot = ComparePlot.Plot;
        plot.Clear();
        CompareLegend.Children.Clear();

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i].Record;
            var end = r.EndMs ?? TimeUtil.NowMs();
            var data = AppServices.Current.Loader.Load(key, r.StartMs, end, 1500).Points;
            var xs = new List<double>();
            var ys = new List<double>();
            for (var j = 0; j < data.Count; j++)
            {
                if (double.IsNaN(data.Avg[j]))
                    continue;
                xs.Add((data.Times[j] - r.StartMs) / 60_000.0);
                ys.Add(data.Avg[j]);
            }
            if (xs.Count > 0)
            {
                var line = plot.Add.ScatterLine(xs.ToArray(), ys.ToArray(), Palette.Sp(colors[i]));
                line.LineWidth = 2;
            }

            var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 0) };
            legend.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Palette.Brush(colors[i]), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            legend.Children.Add(new TextBlock { Text = $"{rows[i].Started}  ·  {rows[i].Label}  ·  {rows[i].Duration}", Foreground = Palette.Brush(Palette.Text) });
            CompareLegend.Children.Add(legend);
        }

        plot.Axes.Left.Label.Text = unit;
        plot.Axes.AutoScale();
        ComparePlot.Refresh();
    }
}
