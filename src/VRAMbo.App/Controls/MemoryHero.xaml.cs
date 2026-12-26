using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VRAMbo.Core.Model;
using VRAMbo.Core.Sessions;

namespace VRAMbo.App.Controls;

public sealed record HeroFact(string Value, string Name, string? Tip = null);

/// <summary>The top of the dashboard: what fills the graphics memory, and how the model in it is doing.</summary>
public partial class MemoryHero : UserControl
{
    /// <summary>Readings that are up here, so they don't need a card as well.</summary>
    public static readonly string[] Keys = { SensorKeys.GpuVramUsed, SensorKeys.GpuVramLlm, SensorKeys.LlmSpeed };

    public MemoryHero() => InitializeComponent();

    /// <summary>False when this PC doesn't report its graphics memory, and there is nothing to show.</summary>
    public bool Update()
    {
        var monitor = AppServices.Current.Monitor;
        if (monitor.Latest is not { } s || monitor.Capacity(SensorKeys.GpuVramUsed) is not { } capacity || s.Get(SensorKeys.GpuVramUsed) is not { } used)
            return false;

        var free = s.Get(SensorKeys.GpuVramFree) ?? Math.Max(0, capacity.Total - used);
        var models = Math.Clamp(s.Get(SensorKeys.GpuVramLlm) ?? 0, 0, used);
        if (models < 0.05)
            models = 0;
        var other = used - models;
        var loaded = monitor.Runtimes.State.Loaded;
        var name = loaded.Count == 1 ? loaded[0].Name : loaded.Count > 1 ? $"{loaded.Count} models" : monitor.Sessions.Current?.Model ?? "Models";

        UsedText.Text = $"{used:0.0}";
        OfText.Text = $"of {capacity.Nominal:0.#} GB graphics memory in use";
        FreeText.Text = $"{free:0.0} GB free";
        ModelText.Text = $"{name}, {models:0.0} GB";
        // Beside the bar only when it doesn't fit in it.
        var inside = models > 0 && Bar.ActualWidth * models / capacity.Total > 210;
        ModelText.Visibility = inside ? Visibility.Visible : Visibility.Collapsed;
        ModelKey.Visibility = !inside && models > 0 ? Visibility.Visible : Visibility.Collapsed;
        ModelLegend.Visibility = inside ? Visibility.Collapsed : Visibility.Visible;
        ModelLegend.Text = models > 0 ? ModelText.Text : "No model loaded";
        OtherLegend.Text = $"Windows and other programs, {other:0.0} GB";
        ModelColumn.Width = new GridLength(models, GridUnitType.Star);
        OtherColumn.Width = new GridLength(other, GridUnitType.Star);
        FreeColumn.Width = new GridLength(Math.Max(0, capacity.Total - used), GridUnitType.Star);
        OtherPart.Margin = new Thickness(models > 0 ? 3 : 0, 0, 0, 0);

        var spill = s.Get(SensorKeys.GpuVramSpill) ?? 0;
        SpillText.Visibility = spill >= 1 ? Visibility.Visible : Visibility.Collapsed;
        SpillText.Text = $"The memory is full, so {spill:0.0} GB of the model runs from system RAM and replies are much slower.";

        var facts = About(monitor, s).ToList();
        Facts.ItemsSource = facts;
        FactsBox.Visibility = facts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        return true;
    }

    /// <summary>Up to four figures about the running session, or about the model that is waiting.</summary>
    private static IEnumerable<HeroFact> About(Core.MonitorService monitor, Sample sample)
    {
        var services = AppServices.Current;
        var reply = monitor.LastReply;
        if (monitor.Sessions.Current is { } session)
        {
            if (reply != null && reply.TimestampMs >= session.StartMs)
                yield return new($"{reply.TokensPerSecond:0.#} tok/s", "Speed of the last reply", session.AvgTokensPerSecond is { } average ? $"{average:0.#} tok/s on average in this session" : null);
            var time = TimeSpan.FromMilliseconds(Math.Max(0, TimeUtil.NowMs() - session.StartMs));
            yield return new(time.TotalHours >= 1 ? $"{(int)time.TotalHours} h {time.Minutes} min" : time.TotalMinutes >= 1 ? $"{time.Minutes} min" : "Just started",
                $"Running in {Harness.Display(session.Process)}", $"Since {TimeUtil.ToLocal(session.StartMs):t}");
            if (session.OutputTokens > 0)
                yield return new($"{session.OutputTokens:N0}", "Tokens this session");
            else if (session.PeakGpuCore is { } peak)
                yield return new($"{peak:0} °C", "Hottest this session");
            var cost = services.Cost(session.EnergyWh);
            var energy = $"{session.EnergyWh:0.#} Wh in this session" + (cost != null ? $", {cost}" : "");
            yield return session.JoulesPerToken is { } joules ? new($"{joules:0.0} J", "Energy per token", energy) : new($"{session.EnergyWh:0.#} Wh", "Energy this session", cost);
            yield break;
        }
        if (monitor.Runtimes.State.Loaded.Count == 0)
            yield break;
        if (reply != null)
            yield return new($"{reply.TokensPerSecond:0.#} tok/s", "Speed of the last reply", $"At {TimeUtil.ToLocal(reply.TimestampMs):t}");
        if (sample.Get(SensorKeys.LlmIdleMinutes) is { } idle)
            yield return new(idle < 1 ? "Ready" : idle < 90 ? $"{idle:0} min" : $"{idle / 60:0.#} h", idle < 1 ? "Waiting for your next message" : "Loaded, but not used");
        if (monitor.Runtimes.State.Loaded[0].Context is > 0 and var context)
            yield return new($"{context:N0}", "Tokens of context");
    }

    /// <summary>Rounds the ends of the bar. Its parts are cut off at the corners instead of each having its own.</summary>
    private void OnBarSize(object sender, SizeChangedEventArgs e)
    {
        var shape = new RectangleGeometry(new Rect(0, 0, Bar.ActualWidth, Bar.ActualHeight), 7, 7);
        shape.Freeze();
        Parts.Clip = shape;
    }

    private void OnHistory(object sender, RoutedEventArgs e)
    {
        var now = TimeUtil.NowMs();
        AppServices.Current.ShowHistory(SensorKeys.GpuVramUsed, now - 24 * 3600_000L, now);
    }
}
