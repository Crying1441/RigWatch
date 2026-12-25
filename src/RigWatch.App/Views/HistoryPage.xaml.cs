using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RigWatch.App.Theme;
using RigWatch.Core.Model;
using RigWatch.Core.Settings;

namespace RigWatch.App.Views;

public partial class HistoryPage : UserControl
{
    private readonly List<string> _selected = new();
    private bool _suppressViewChange;
    private bool _detailOpen;

    public HistoryPage()
    {
        InitializeComponent();
        var first = AppServices.Current.Settings.SavedViews.FirstOrDefault();
        _selected.AddRange(KnownKeys(first?.Keys ?? new List<string> { SensorKeys.GpuTempCore }));
        BuildSensorList();
        BuildViews(first?.Name);
        Draw();
        Chart.SetPreset(TimeSpan.FromHours(24));
        AppServices.Current.SettingsChanged += () => BuildViews((ViewsCombo.SelectedItem as SavedView)?.Name);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                BuildSensorList();
        };
    }

    /// <summary>Focuses the chart on a sensor and time range, e.g. from an event or a dashboard card.</summary>
    public void ShowRange(string? key, long fromMs, long toMs)
    {
        if (key != null && !_selected.Contains(key))
        {
            // In place of the same reading in another unit: an alert set in % should be seen in %.
            var known = Known;
            _selected.RemoveAll(k => HistoryCatalog.ListedAs(k, known) == HistoryCatalog.ListedAs(key, known));
            _selected.Add(key);
            BuildSensorList();
            Draw();
        }
        Chart.SetFixedRange(fromMs, toMs);
    }

    /// <summary>Drops sensors this machine has never reported (e.g. GPU hotspot on RTX 50 cards).</summary>
    private static IEnumerable<string> KnownKeys(IEnumerable<string> keys)
    {
        var known = AppServices.Current.Monitor.Sensors;
        return known.Count == 0 ? keys : keys.Where(known.ContainsKey);
    }

    private static HashSet<string> Known => AppServices.Current.Monitor.Sensors.Keys.ToHashSet();

    private void Draw() => Chart.SetSeries(HistoryCatalog.Draw(_selected, AppServices.Current.Monitor.Sensors));

    private void BuildSensorList()
    {
        var filter = SearchBox.Text?.Trim() ?? "";
        SensorList.Children.Clear();

        var known = Known;
        var ticked = _selected.Select(k => HistoryCatalog.ListedAs(k, known)).ToHashSet();
        var sensors = AppServices.Current.Monitor.Sensors.Values
            .Where(s => filter.Length == 0 || s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                                           || s.Key.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => GroupOrder(Group(s))).ThenBy(s => s.Name)
            .ToLookup(s => HistoryCatalog.PlaceOf(s.Key, known));

        foreach (var group in sensors[HistoryPlace.Listed].GroupBy(Group))
        {
            SensorList.Children.Add(new TextBlock
            {
                Text = group.Key,
                Style = (Style)FindResource("RwMuted"),
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 10, 0, 4),
            });
            foreach (var s in group)
                SensorList.Children.Add(SensorCheck(s, ticked.Contains(s.Key)));
        }

        // A saved view can still use a reading that is no longer offered; it stays here until it is unticked.
        var detail = sensors[HistoryPlace.Detail].Concat(sensors[HistoryPlace.Unlisted].Where(s => ticked.Contains(s.Key))).ToList();
        if (detail.Count == 0)
            return;
        var rows = new StackPanel();
        foreach (var s in detail)
            rows.Children.Add(SensorCheck(s, ticked.Contains(s.Key)));
        AddDetail(rows, detail.Count, _detailOpen || filter.Length > 0 || detail.Any(s => ticked.Contains(s.Key)));
    }

    private void AddDetail(StackPanel rows, int count, bool open)
    {
        var arrow = new Wpf.Ui.Controls.SymbolIcon { FontSize = 14, Margin = new Thickness(0, 0, 6, 0) };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(arrow);
        header.Children.Add(new TextBlock { Text = $"More detail ({count})", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button
        {
            Content = header,
            Style = (Style)FindResource("RwIconButton"),
            Foreground = (Brush)FindResource("RwTextMutedBrush"),
            Margin = new Thickness(-4, 10, 0, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        System.Windows.Automation.AutomationProperties.SetName(button, "More detail");

        void Show(bool show)
        {
            rows.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            arrow.Symbol = show ? Wpf.Ui.Controls.SymbolRegular.ChevronDown20 : Wpf.Ui.Controls.SymbolRegular.ChevronRight20;
        }
        Show(open);
        button.Click += (_, _) =>
        {
            _detailOpen = rows.Visibility != Visibility.Visible;
            Show(_detailOpen);
        };
        SensorList.Children.Add(button);
        SensorList.Children.Add(rows);
    }

    private CheckBox SensorCheck(SensorInfo s, bool ticked)
    {
        var either = HistoryCatalog.PercentOf(s.Key) is { } percent && AppServices.Current.Monitor.Sensor(percent) != null;
        var unit = either ? $"{s.Unit} or %" : s.Unit == "flag" ? "on/off" : s.Unit;
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Palette.Brush(Palette.For(s.Key)), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
        label.Children.Add(new TextBlock { Text = s.Name, VerticalAlignment = VerticalAlignment.Center });
        if (unit.Length > 0)
            label.Children.Add(new TextBlock { Text = unit, Foreground = (Brush)FindResource("RwTextMutedBrush"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });

        var check = new CheckBox
        {
            Content = label,
            IsChecked = ticked,
            Tag = s.Key,
            Margin = new Thickness(0, 1, 0, 1),
            ToolTip = either ? "Drawn in GB on its own or with other memory, and in % next to other readings so the lines share a scale." : null,
        };
        check.Click += OnSensorToggled;
        return check;
    }

    private static string Group(SensorInfo s) => s.Category switch
    {
        _ when s.Key.StartsWith("llm") || s.Key.EndsWith(".vram.llm") || s.Key.EndsWith(".vram.spill") => "Models",
        _ when s.Key.StartsWith("gpu") && s.Category == SensorCategory.Temperature => "GPU temperatures",
        _ when s.Key.StartsWith("gpu") && s.Category == SensorCategory.Flag => "GPU throttling",
        _ when s.Key.StartsWith("gpu") => "GPU load, power and memory",
        _ when s.Key.StartsWith("cpu") => "CPU",
        _ when s.Key.StartsWith("ram") => "System memory",
        _ when s.Key.StartsWith("board") => "Motherboard",
        _ when s.Key.StartsWith("storage") => "Storage",
        _ => "Other",
    };

    private static int GroupOrder(string g) => g switch
    {
        "GPU temperatures" => 0,
        "GPU load, power and memory" => 1,
        "Models" => 2,
        "GPU throttling" => 3,
        "CPU" => 4,
        "System memory" => 5,
        "Motherboard" => 6,
        "Storage" => 7,
        _ => 8,
    };

    private void OnSensorToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string key } check)
            return;
        var known = Known;
        _selected.RemoveAll(k => HistoryCatalog.ListedAs(k, known) == key);
        if (check.IsChecked == true)
            _selected.Add(key);
        _suppressViewChange = true;
        ViewsCombo.SelectedItem = null;
        _suppressViewChange = false;
        Draw();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => BuildSensorList();

    private void BuildViews(string? select)
    {
        _suppressViewChange = true;
        var views = AppServices.Current.Settings.SavedViews;
        ViewsCombo.ItemsSource = views.ToList();
        ViewsCombo.SelectedItem = views.FirstOrDefault(v => v.Name == select);
        _suppressViewChange = false;
    }

    private void OnViewSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressViewChange || ViewsCombo.SelectedItem is not SavedView view)
            return;
        _selected.Clear();
        _selected.AddRange(KnownKeys(view.Keys));
        BuildSensorList();
        Draw();
    }

    private void OnSaveView(object sender, RoutedEventArgs e)
    {
        ViewNameBox.Text = (ViewsCombo.SelectedItem as SavedView)?.Name ?? "";
        SavePopup.IsOpen = true;
        ViewNameBox.Focus();
    }

    private void OnConfirmSaveView(object sender, RoutedEventArgs e)
    {
        var name = ViewNameBox.Text.Trim();
        if (name.Length == 0 || _selected.Count == 0)
            return;
        var settings = AppServices.Current.Settings.Clone();
        settings.SavedViews.RemoveAll(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        settings.SavedViews.Add(new SavedView { Name = name, Keys = _selected.ToList() });
        SavePopup.IsOpen = false;
        AppServices.Current.UpdateSettings(settings);
        BuildViews(name);
    }

    private void OnDeleteView(object sender, RoutedEventArgs e)
    {
        if (ViewsCombo.SelectedItem is not SavedView view)
            return;
        var settings = AppServices.Current.Settings.Clone();
        settings.SavedViews.RemoveAll(v => v.Name == view.Name);
        AppServices.Current.UpdateSettings(settings);
        BuildViews(null);
    }
}
