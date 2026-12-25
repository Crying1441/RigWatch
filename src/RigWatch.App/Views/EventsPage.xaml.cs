using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RigWatch.App.Theme;
using RigWatch.Core.Model;

namespace RigWatch.App.Views;

public sealed record EventRow(EventRecord Record, string? SensorName)
{
    public string Time => TimeUtil.ToLocal(Record.TimestampMs).ToString("ddd MMM d, HH:mm:ss");
    public string Severity => Record.Severity.ToString();
    public Brush SeverityBrush => Record.Severity == Core.Model.Severity.Info ? Palette.Brush(Palette.TextMuted) : Palette.Brush(Palette.For(Record.Severity));
    public string Kind => Record.Kind switch
    {
        EventKinds.Threshold => "Threshold",
        EventKinds.Throttle => "Throttling",
        EventKinds.Trend => "Trend",
        EventKinds.Session => "LLM session",
        EventKinds.SensorLost => "Sensor lost",
        EventKinds.SensorRecovered => "Sensor recovered",
        EventKinds.AppStart => "App started",
        EventKinds.AppStop => "App stopped",
        _ => Record.Kind,
    };
    public string Sensor => SensorName ?? "";
    public string Message => Record.Message;
}

public partial class EventsPage : UserControl
{
    private readonly ObservableCollection<EventRow> _rows = new();
    private bool _ready;

    public EventsPage()
    {
        InitializeComponent();
        Grid.ItemsSource = _rows;
        BuildSensorFilter();
        _ready = true;
        Refresh();
        AppServices.Current.EventRaised += OnEventRaised;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                Refresh();
        };
    }

    private void BuildSensorFilter()
    {
        var items = new List<object> { new { Key = (string?)null, Name = "Any sensor" } };
        items.AddRange(AppServices.Current.Monitor.Sensors.Values
            .Where(s => s.Category is SensorCategory.Temperature or SensorCategory.Flag or SensorCategory.Memory or SensorCategory.Fan)
            .OrderBy(s => s.Name)
            .Select(s => (object)new { Key = (string?)s.Key, s.Name }));
        SensorCombo.ItemsSource = items;
        SensorCombo.SelectedIndex = 0;
    }

    private Severity MinSeverity => (Severity)int.Parse((string)((ComboBoxItem)SeverityCombo.SelectedItem).Tag);

    private int Days => int.Parse((string)((ComboBoxItem)RangeCombo.SelectedItem).Tag);

    private void Refresh()
    {
        if (!_ready)
            return;
        var now = TimeUtil.NowMs();
        var from = Days == 0 ? 0 : now - Days * 24L * 3600_000;
        var key = SensorCombo.SelectedValue as string;
        var services = AppServices.Current;
        _rows.Clear();
        foreach (var e in services.Monitor.Db.QueryEvents(from, now + 60_000, MinSeverity, key, limit: 2000))
            _rows.Add(new EventRow(e, e.SensorKey != null ? services.DisplayName(e.SensorKey) : null));
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnEventRaised(EventRecord e)
    {
        if (!_ready || e.Severity < MinSeverity)
            return;
        var key = SensorCombo.SelectedValue as string;
        if (key != null && e.SensorKey != key)
            return;
        _rows.Insert(0, new EventRow(e, e.SensorKey != null ? AppServices.Current.DisplayName(e.SensorKey) : null));
        EmptyText.Visibility = Visibility.Collapsed;
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => Refresh();

    private void OnRefresh(object sender, RoutedEventArgs e) => Refresh();

    private void OnRowDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Grid.SelectedItem is not EventRow row)
            return;
        var t = row.Record.TimestampMs;
        AppServices.Current.ShowHistory(row.Record.SensorKey, t - 30 * 60_000L, t + 30 * 60_000L);
    }
}
