using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using VRAMbo.App.Theme;
using VRAMbo.Core.Model;
using VRAMbo.Core.Sampling;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.ViewModels;

public sealed partial class CardViewModel : ObservableObject
{
    public const int SparkMinutes = 15;
    private const int SparkPoints = 90;
    private readonly bool _joined = Appearance.Settings.Dashboard == DashboardLayout.MemoryFirst;

    public CardViewModel(string key)
    {
        Key = key;
        AccentBrush = Palette.Brush(Palette.ForCard(key));
        Refresh(null);
    }

    public string Key { get; }
    public Brush AccentBrush { get; }

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _hardware = "";
    [ObservableProperty] private string _unit = "";
    [ObservableProperty] private string _valueText = "n/a";
    [ObservableProperty] private string _rangeText = "";

    // The hardware maximum, for readings that have one (VRAM, RAM, power).
    [ObservableProperty] private bool _hasCapacity;
    [ObservableProperty] private bool _hasBar;
    [ObservableProperty] private string _unitText = "";
    [ObservableProperty] private double _capacityPct;
    [ObservableProperty] private string _capacityPctText = "";
    [ObservableProperty] private string? _capacityTip;
    [ObservableProperty] private Brush _valueBrush = Palette.Brush(Palette.Text);
    [ObservableProperty] private Brush _statusBrush = Palette.Brush(Palette.Ok);
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _hasStatus;
    [ObservableProperty] private bool _isAvailable;
    [ObservableProperty] private bool _isExpanded;

    /// <summary>Sparkline points as (x 0..1, y 0..1); NaN y marks a gap.</summary>
    [ObservableProperty] private IReadOnlyList<(double X, double Y)> _spark = Array.Empty<(double, double)>();

    public void Refresh(IReadOnlyDictionary<string, Severity>? levels)
    {
        var services = AppServices.Current;
        var info = services.Monitor.Sensor(Key);
        Title = _joined ? CardCatalog.PlainName(Key) ?? info?.Name ?? Key : info?.Name ?? Key;
        Hardware = info?.Hardware ?? "";
        Unit = info?.Unit ?? "";

        var ring = services.Monitor.Ring;
        // The last speed stays on the card after the chat is over.
        var latest = ring.Latest(Key) ?? (Key == SensorKeys.LlmSpeed ? services.Monitor.LastReply?.TokensPerSecond : null);
        IsAvailable = latest != null;
        ValueText = AppServices.Format(latest, Unit);
        UpdateCapacity(latest, services.Monitor.Capacity(Key));

        var level = levels != null && levels.TryGetValue(Key, out var l) ? l : (Severity?)null;
        HasStatus = level is Severity.Warning or Severity.Critical;
        StatusText = level switch { Severity.Critical => "CRITICAL", Severity.Warning => "WARNING", _ => "" };
        StatusBrush = Palette.Brush(Palette.For(level));
        ValueBrush = HasStatus ? StatusBrush : Palette.Brush(Palette.Text);

        var now = TimeUtil.NowMs();
        var from = now - SparkMinutes * 60_000L;
        var (times, values) = ring.Snapshot(Key, from, now);
        UpdateSpark(times, values, from, now);
        if (Key == SensorKeys.LlmSpeed && RangeText.Length == 0)
            RangeText = services.Monitor.LastReply is { } reply ? $"Last reply {TimeUtil.ToLocal(reply.TimestampMs):t}" : "Waiting for the next reply";
    }

    private void UpdateCapacity(double? latest, SensorCapacity? capacity)
    {
        HasCapacity = latest != null && capacity != null;
        HasBar = HasCapacity || (latest != null && Unit == "%");
        if (latest is not { } value || capacity is not { } cap)
        {
            UnitText = Unit;
            CapacityTip = null;
            CapacityPct = HasBar ? Math.Clamp(latest!.Value, 0, 100) : 0;
            return;
        }
        CapacityPct = Math.Clamp(value / cap.Total * 100, 0, 100);
        CapacityPctText = $"{CapacityPct:0}%";
        UnitText = $"{(_joined ? "of" : "/")} {cap.Nominal:0.#} {Unit}";
        CapacityTip = Unit != "GB" ? $"{value:0} of {cap.Total:0} {Unit} limit"
            : $"{value:0.00} GB used of {cap.Total:0.00} GB usable"
              + (cap.Nominal - cap.Total > 0.01 ? $"\n{cap.Nominal:0.#} GB fitted; the rest is reserved by the system" : "");
    }

    private void UpdateSpark(long[] times, double[] values, long from, long to)
    {
        var valid = values.Where(v => !double.IsNaN(v)).ToArray();
        if (valid.Length == 0)
        {
            RangeText = "";
            Spark = Array.Empty<(double, double)>();
            return;
        }

        var lo = valid.Min();
        var hi = valid.Max();
        RangeText = $"Last {SparkMinutes} min: {AppServices.Format(lo, Unit)} – {AppServices.Format(hi, Unit)} {Unit}".TrimEnd();

        // Keep a sensible minimum vertical range so flat signals don't look noisy.
        var minRange = Unit switch { "°C" => 6, "%" => 10, "W" => 20, "GB" => 1, "tok/s" => 10, "MHz" => 100, _ => 1e-6 };
        var mid = (lo + hi) / 2;
        var range = Math.Max(hi - lo, minRange);
        lo = mid - range / 2;

        var bins = new double[SparkPoints];
        var counts = new int[SparkPoints];
        var span = Math.Max(1, to - from);
        for (var i = 0; i < times.Length; i++)
        {
            if (double.IsNaN(values[i]))
                continue;
            var b = (int)Math.Clamp((times[i] - from) * SparkPoints / span, 0, SparkPoints - 1);
            bins[b] += values[i];
            counts[b]++;
        }

        var pts = new List<(double, double)>(SparkPoints);
        for (var b = 0; b < SparkPoints; b++)
        {
            var x = (b + 0.5) / SparkPoints;
            pts.Add(counts[b] == 0 ? (x, double.NaN) : (x, (bins[b] / counts[b] - lo) / range));
        }
        Spark = pts;
    }

    /// <summary>Current value for tooltips and sorting.</summary>
    public double? Latest => AppServices.Current.Monitor.Ring.Latest(Key);
}
