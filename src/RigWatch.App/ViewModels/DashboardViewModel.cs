using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RigWatch.Core.Model;
using RigWatch.Core.Settings;

namespace RigWatch.App.ViewModels;

public sealed partial class CardToggle : ObservableObject
{
    public CardToggle(string key, string name, bool visible)
    {
        Key = key;
        Name = name;
        _isVisible = visible;
    }

    public string Key { get; }
    public string Name { get; }
    [ObservableProperty] private bool _isVisible;
}

public sealed partial class DashboardViewModel : ObservableObject
{
    public ObservableCollection<CardViewModel> Cards { get; } = new();
    public ObservableCollection<CardToggle> CardChoices { get; } = new();

    [ObservableProperty] private bool _sessionActive;
    [ObservableProperty] private string _sessionTitle = "";
    [ObservableProperty] private string _sessionDetails = "";
    [ObservableProperty] private string _throttleText = "";
    [ObservableProperty] private bool _isThrottling;
    [ObservableProperty] private string _subtitle = "";

    public void Rebuild()
    {
        var services = AppServices.Current;
        var expanded = Cards.Where(c => c.IsExpanded).Select(c => c.Key).ToHashSet();
        Cards.Clear();
        foreach (var card in services.Settings.DashboardCards.Where(c => c.Visible))
        {
            // Opt-in CPU cards are skipped until those sensors have reported at least once.
            if (services.Monitor.Sensor(card.Key) == null)
                continue;
            Cards.Add(new CardViewModel(card.Key) { IsExpanded = expanded.Contains(card.Key) });
        }

        CardChoices.Clear();
        var listed = new HashSet<string>();
        foreach (var card in services.Settings.DashboardCards)
        {
            listed.Add(card.Key);
            CardChoices.Add(new CardToggle(card.Key, services.DisplayName(card.Key), card.Visible));
        }
        foreach (var sensor in services.Monitor.Sensors.Values
                     .Where(s => s.Category is not (SensorCategory.Flag or SensorCategory.Info) && !listed.Contains(s.Key))
                     .OrderBy(s => s.Key))
        {
            CardChoices.Add(new CardToggle(sensor.Key, sensor.Name, false));
        }

        var cpu = services.Monitor.CpuSensorsActive ? "CPU and board sensors on" : "CPU temperature sensors off";
        Subtitle = $"{services.Monitor.GpuName}  ·  {cpu}  ·  sampling every {services.Settings.PollSeconds} s";
    }

    public void Update(Sample sample)
    {
        var levels = AppServices.Current.Monitor.Alerts.ActiveLevels();
        foreach (var card in Cards)
            card.Refresh(levels);

        var throttles = new List<string>();
        if (sample.Get(SensorKeys.GpuThrottleThermal) is > 0) throttles.Add("thermal");
        if (sample.Get(SensorKeys.GpuThrottlePower) is > 0) throttles.Add("power limit");
        if (sample.Get(SensorKeys.GpuThrottleHw) is > 0) throttles.Add("hardware slowdown");
        IsThrottling = throttles.Contains("thermal") || throttles.Contains("hardware slowdown");
        ThrottleText = throttles.Count == 0 ? "GPU not throttling" : "GPU limited by " + string.Join(", ", throttles);

        UpdateSession(AppServices.Current.Monitor.Sessions.Current);
    }

    public void UpdateSession(LlmSessionSummary? s)
    {
        SessionActive = s != null;
        if (s == null)
            return;
        var elapsed = TimeSpan.FromMilliseconds(TimeUtil.NowMs() - s.StartMs);
        var model = s.Model != null ? $"  ·  {s.Model}" : "";
        SessionTitle = $"LLM session  ·  {s.Process}{model}  ·  {(int)elapsed.TotalHours:0}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
        var parts = new List<string>();
        if (s.PeakGpuCore is { } core) parts.Add($"peak GPU {core:0} °C");
        if (s.PeakMemoryJunction is { } mem) parts.Add($"peak memory {mem:0} °C");
        if (s.PeakHotspot is { } hot) parts.Add($"peak hotspot {hot:0} °C");
        if (s.PeakVramGb is { } vram) parts.Add($"peak VRAM {vram:0.0} GB");
        if (s.AvgPowerW is { } power) parts.Add($"avg {power:0} W");
        parts.Add($"{s.EnergyWh:0.#} Wh");
        if (s.ThermalThrottleSeconds > 0) parts.Add($"thermal throttled {s.ThermalThrottleSeconds:0} s");
        SessionDetails = string.Join("  ·  ", parts);
    }

    public void MoveCard(string key, string beforeKey)
    {
        var services = AppServices.Current;
        var settings = services.Settings.Clone();
        var list = settings.DashboardCards;
        var item = list.FirstOrDefault(c => c.Key == key);
        var target = list.FindIndex(c => c.Key == beforeKey);
        if (item == null || target < 0)
            return;
        var from = list.IndexOf(item);
        list.RemoveAt(from);
        list.Insert(list.FindIndex(c => c.Key == beforeKey) + (from <= target ? 1 : 0), item);
        services.UpdateSettings(settings);
    }

    public void SetCardVisible(string key, bool visible)
    {
        var services = AppServices.Current;
        var settings = services.Settings.Clone();
        var card = settings.DashboardCards.FirstOrDefault(c => c.Key == key);
        if (card == null)
            settings.DashboardCards.Add(new DashboardCard { Key = key, Visible = visible });
        else
            card.Visible = visible;
        services.UpdateSettings(settings);
    }
}
