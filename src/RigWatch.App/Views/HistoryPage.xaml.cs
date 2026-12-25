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
    private readonly Dictionary<string, CheckBox> _checks = new();
    private bool _suppressViewChange;

    public HistoryPage()
    {
        InitializeComponent();
        var first = AppServices.Current.Settings.SavedViews.FirstOrDefault();
        _selected.AddRange(KnownKeys(first?.Keys ?? new List<string> { SensorKeys.GpuTempCore }));
        BuildSensorList();
        BuildViews(first?.Name);
        Chart.SetSeries(_selected);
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
            _selected.Add(key);
            BuildSensorList();
            Chart.SetSeries(_selected);
        }
        Chart.SetFixedRange(fromMs, toMs);
    }

    /// <summary>Drops sensors this machine has never reported (e.g. GPU hotspot on RTX 50 cards).</summary>
    private static IEnumerable<string> KnownKeys(IEnumerable<string> keys)
    {
        var known = AppServices.Current.Monitor.Sensors;
        return known.Count == 0 ? keys : keys.Where(known.ContainsKey);
    }

    private void BuildSensorList()
    {
        var filter = SearchBox.Text?.Trim() ?? "";
        SensorList.Children.Clear();
        _checks.Clear();

        var sensors = AppServices.Current.Monitor.Sensors.Values
            .Where(s => !SensorKeys.IsInternal(s.Key))
            .Where(s => filter.Length == 0 || s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                                           || s.Key.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .GroupBy(Group)
            .OrderBy(g => GroupOrder(g.Key));

        foreach (var group in sensors)
        {
            SensorList.Children.Add(new TextBlock
            {
                Text = group.Key,
                Style = (Style)FindResource("RwMuted"),
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 10, 0, 4),
            });
            foreach (var s in group.OrderBy(s => s.Name))
            {
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                label.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Palette.Brush(Palette.For(s.Key)), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
                label.Children.Add(new TextBlock { Text = s.Name, VerticalAlignment = VerticalAlignment.Center });
                if (s.Unit.Length > 0)
                    label.Children.Add(new TextBlock { Text = s.Unit, Foreground = (Brush)FindResource("RwTextMutedBrush"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });

                var check = new CheckBox { Content = label, IsChecked = _selected.Contains(s.Key), Tag = s.Key, Margin = new Thickness(0, 1, 0, 1) };
                check.Click += OnSensorToggled;
                _checks[s.Key] = check;
                SensorList.Children.Add(check);
            }
        }
    }

    private static string Group(SensorInfo s) => s.Category switch
    {
        _ when s.Key.StartsWith("gpu") && s.Category == SensorCategory.Temperature => "GPU temperatures",
        _ when s.Key.StartsWith("gpu") && s.Category == SensorCategory.Flag => "GPU throttle flags",
        _ when s.Key.StartsWith("gpu") => "GPU load, power and memory",
        _ when s.Key.StartsWith("llm") => "GPU load, power and memory",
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
        "GPU throttle flags" => 2,
        "CPU" => 3,
        "System memory" => 4,
        "Motherboard" => 5,
        "Storage" => 6,
        _ => 7,
    };

    private void OnSensorToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string key } check)
            return;
        if (check.IsChecked == true && !_selected.Contains(key))
            _selected.Add(key);
        else if (check.IsChecked != true)
            _selected.Remove(key);
        _suppressViewChange = true;
        ViewsCombo.SelectedItem = null;
        _suppressViewChange = false;
        Chart.SetSeries(_selected);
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
        foreach (var (key, check) in _checks)
            check.IsChecked = _selected.Contains(key);
        Chart.SetSeries(_selected);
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
