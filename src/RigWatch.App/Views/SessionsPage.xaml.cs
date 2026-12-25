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
    public string Started => TimeUtil.ToLocal(Record.StartMs).ToString("ddd MMM d, HH:mm");
    public string Duration => Format(TimeSpan.FromSeconds(S.DurationSeconds)) + (Record.EndMs == null ? " (live)" : "");
    public string Process => Record.Process;
    public string Model => S.Model ?? "—";
    public string Label => S.Model != null ? $"{Record.Process} · {S.Model}" : Record.Process;
    public string PeakCore => S.PeakGpuCore is { } v ? $"{v:0} °C" : "n/a";
    public string PeakMemory => S.PeakMemoryJunction is { } v ? $"{v:0} °C" : "n/a";
    public string PeakVram => S.PeakVramGb is { } v ? $"{v:0.0} GB" : "n/a";
    public string AvgPower => S.AvgPowerW is { } v ? $"{v:0} W" : "n/a";
    public string Throttled => S.ThermalThrottleSeconds > 0 ? $"{S.ThermalThrottleSeconds:0} s thermal"
        : S.PowerThrottleSeconds > 0 ? $"{S.PowerThrottleSeconds:0} s power" : "none";
    public string Energy => $"{S.EnergyWh:0.#} Wh";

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
        (SensorKeys.GpuFanPct, "GPU fan"),
    };

    private static readonly string[] SessionKeys =
    {
        SensorKeys.GpuTempCore, SensorKeys.GpuTempMemory, SensorKeys.GpuPower, SensorKeys.GpuVramPct, SensorKeys.GpuLoadCore,
    };

    public SessionsPage()
    {
        InitializeComponent();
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
    }

    public void Select(long sessionId)
    {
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

    private void Refresh()
    {
        var selected = Grid.SelectedItems.OfType<SessionRow>().Select(r => r.Record.Id).ToHashSet();
        var rows = AppServices.Current.Monitor.Db.QuerySessions(0, long.MaxValue).Select(r => new SessionRow(r)).ToList();
        Grid.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var row in rows.Where(r => selected.Contains(r.Record.Id)))
            Grid.SelectedItems.Add(row);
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
            SingleTitle.Text = $"{rows[0].Label}  ·  {rows[0].Started}  ·  {rows[0].Duration}";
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
