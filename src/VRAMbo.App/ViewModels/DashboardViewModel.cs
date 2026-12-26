using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using VRAMbo.Core.Model;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.ViewModels;

public sealed partial class CardToggle : ObservableObject
{
    public CardToggle(string key, string name, string unit, string? why, bool visible)
    {
        Key = key;
        Name = name;
        Unit = unit;
        Why = why;
        _isVisible = visible;
    }

    public string Key { get; }
    public string Name { get; }
    public string Unit { get; }
    public string? Why { get; }
    public bool HasWhy => Why != null;
    [ObservableProperty] private bool _isVisible;
}

public sealed record CardGroup(string Name, IReadOnlyList<CardToggle> Cards);

public sealed partial class DashboardViewModel : ObservableObject
{
    public ObservableCollection<CardViewModel> Cards { get; } = new();
    public ObservableCollection<CardGroup> CardGroups { get; } = new();
    private bool _listedMemoryFirst;

    /// <summary>A session is running or a model is loaded, so the LLM strip has something to say.</summary>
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
        var offered = CardCatalog.Offer(services.Monitor.Sensors.Values.ToList(), services.Settings.ReadTokenSpeed);
        // Not a second time below the part that already shows them, unless this PC can't fill that part.
        var memoryFirst = Theme.Appearance.Settings.Dashboard == DashboardLayout.MemoryFirst;
        if (memoryFirst && offered.Any(o => o.Key == SensorKeys.GpuVramUsed))
            offered = offered.Where(o => !Controls.MemoryHero.Keys.Contains(o.Key)).ToList();
        var keys = offered.Select(o => o.Key).ToHashSet();
        foreach (var card in services.Settings.DashboardCards.Where(c => c.Visible && keys.Contains(c.Key)))
        {
            // Token speed is offered before the first reply has given it a value.
            if (services.Monitor.Sensor(card.Key) == null)
                continue;
            Cards.Add(new CardViewModel(card.Key) { IsExpanded = expanded.Contains(card.Key) });
        }

        var visible = services.Settings.DashboardCards.Where(c => c.Visible).Select(c => c.Key).ToHashSet();
        var toggles = CardGroups.SelectMany(g => g.Cards).ToList();
        if (memoryFirst == _listedMemoryFirst && toggles.Select(t => t.Key).SequenceEqual(offered.Select(o => o.Key)))
        {
            // Same list as before: only the ticks can have changed, and the open menu keeps its place.
            foreach (var t in toggles)
                t.IsVisible = visible.Contains(t.Key);
        }
        else
        {
            _listedMemoryFirst = memoryFirst;
            CardGroups.Clear();
            foreach (var group in offered.GroupBy(o => o.Group))
                CardGroups.Add(new CardGroup(group.Key, group.Select(o => services.Monitor.Sensor(o.Key) is { } s
                    ? new CardToggle(o.Key, (memoryFirst ? CardCatalog.PlainName(o.Key) : null) ?? s.Name, s.Unit, o.Why, visible.Contains(o.Key))
                    : new CardToggle(o.Key, "Token speed", "tok/s", o.Why, visible.Contains(o.Key))).ToList()));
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
        // AMD and Intel drivers don't say whether the GPU is throttling, and silence isn't a "no".
        ThrottleText = sample.Get(SensorKeys.GpuThrottleThermal) == null ? ""
            : throttles.Count == 0 ? "GPU not throttling" : "GPU limited by " + string.Join(", ", throttles);

        UpdateSession(AppServices.Current.Monitor.Sessions.Current);
    }

    public void UpdateSession(LlmSessionSummary? s)
    {
        var monitor = AppServices.Current.Monitor;
        var loaded = monitor.Runtimes.State.Loaded;
        SessionActive = s != null || loaded.Count > 0;
        if (s == null)
        {
            if (loaded.Count > 0)
                ShowIdleModel(monitor, loaded);
            return;
        }
        var elapsed = TimeSpan.FromMilliseconds(TimeUtil.NowMs() - s.StartMs);
        var model = s.Model != null ? $"  ·  {s.Model}" : "";
        SessionTitle = $"LLM session  ·  {Core.Sessions.Harness.Display(s.Process)}{model}  ·  {(int)elapsed.TotalHours:0}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
        var parts = new List<string>();
        if (s.AvgTokensPerSecond is { } tps)
        {
            parts.Add($"{tps:0.#} tok/s");
            parts.Add($"{s.OutputTokens:N0} tokens");
            if (s.JoulesPerToken is { } joules) parts.Add($"{joules:0.0} J per token");
        }
        if (s.PeakGpuCore is { } core) parts.Add($"peak GPU {core:0} °C");
        if (s.PeakMemoryJunction is { } mem) parts.Add($"peak memory {mem:0} °C");
        if (s.PeakHotspot is { } hot) parts.Add($"peak hotspot {hot:0} °C");
        if (s.PeakVramGb is { } vram) parts.Add($"peak VRAM {vram:0.0} GB");
        if (s.AvgPowerW is { } power) parts.Add($"avg {power:0} W");
        parts.Add($"{s.EnergyWh:0.#} Wh" + (AppServices.Current.Cost(s.EnergyWh) is { } cost ? $" ({cost})" : ""));
        if (s.ThermalThrottleSeconds > 0) parts.Add($"thermal throttled {s.ThermalThrottleSeconds:0} s");
        SessionDetails = string.Join("  ·  ", parts);
    }

    private void ShowIdleModel(Core.MonitorService monitor, IReadOnlyList<Core.Sessions.LoadedModel> loaded)
    {
        SessionTitle = $"Model loaded  ·  {string.Join(", ", loaded.Select(m => m.Description))}";
        var parts = new List<string>();
        if (monitor.Latest?.Get(SensorKeys.GpuVramLlm) is > 0.05 and var vram)
            parts.Add($"holding {vram:0.0} GB of VRAM");
        if (monitor.Latest?.Get(SensorKeys.LlmIdleMinutes) is { } idle)
            parts.Add(idle < 1 ? "ready" : idle < 90 ? $"idle for {idle:0} min" : $"idle for {idle / 60:0.#} h");
        if (monitor.LastReply is { } reply)
            parts.Add($"last reply {reply.TokensPerSecond:0.#} tok/s");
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
