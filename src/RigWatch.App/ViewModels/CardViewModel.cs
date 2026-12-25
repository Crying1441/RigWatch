using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using RigWatch.App.Theme;
using RigWatch.Core.Model;
using RigWatch.Core.Sampling;

namespace RigWatch.App.ViewModels;

public sealed partial class CardViewModel : ObservableObject
{
    public const int SparkMinutes = 15;
    private const int SparkPoints = 90;

    public CardViewModel(string key)
    {
        Key = key;
        AccentBrush = Palette.Brush(Palette.For(key));
        Refresh(null);
    }

    public string Key { get; }
    public Brush AccentBrush { get; }

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _hardware = "";
    [ObservableProperty] private string _unit = "";
    [ObservableProperty] private string _valueText = "n/a";
    [ObservableProperty] private string _rangeText = "";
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
        Title = info?.Name ?? Key;
        Hardware = info?.Hardware ?? "";
        Unit = info?.Unit ?? "";

        var ring = services.Monitor.Ring;
        var latest = ring.Latest(Key);
        IsAvailable = latest != null;
        ValueText = AppServices.Format(latest, Unit);

        var now = TimeUtil.NowMs();
        var from = now - SparkMinutes * 60_000L;
        var (times, values) = ring.Snapshot(Key, from, now);
        UpdateSpark(times, values, from, now);

        var level = levels != null && levels.TryGetValue(Key, out var l) ? l : (Severity?)null;
        HasStatus = level is Severity.Warning or Severity.Critical;
        StatusText = level switch { Severity.Critical => "CRITICAL", Severity.Warning => "WARNING", _ => "" };
        StatusBrush = Palette.Brush(Palette.For(level));
        ValueBrush = HasStatus ? StatusBrush : Palette.Brush(Palette.Text);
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
        RangeText = $"{SparkMinutes}m  {AppServices.Format(lo, Unit)} – {AppServices.Format(hi, Unit)} {Unit}".TrimEnd();

        // Keep a sensible minimum vertical range so flat signals don't look noisy.
        var minRange = Unit switch { "°C" => 6, "%" => 10, "W" => 20, "GB" => 1, _ => 1e-6 };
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
