using System.Windows;
using VRAMbo.App.Charts;
using VRAMbo.Core;
using VRAMbo.Core.Model;
using VRAMbo.Core.Settings;

namespace VRAMbo.App;

/// <summary>
/// App-wide services. Sampler-thread events from <see cref="MonitorService"/> are re-raised here on the
/// UI thread so views can subscribe without marshalling.
/// </summary>
public sealed class AppServices
{
    private static AppServices? _current;
    private int _tickPending;

    public AppServices(MonitorService monitor, AppSettings settings, bool cpuSensorsRequestedButUnavailable)
    {
        Monitor = monitor;
        Settings = settings;
        CpuSensorsUnavailable = cpuSensorsRequestedButUnavailable;
        Loader = new SeriesLoader(monitor, () => Settings);

        var dispatcher = Application.Current.Dispatcher;
        monitor.SampleProcessed += sample =>
        {
            // Coalesce so a busy UI thread never builds up a backlog of ticks.
            if (Interlocked.Exchange(ref _tickPending, 1) == 1)
                return;
            dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _tickPending, 0);
                Tick?.Invoke(sample);
            });
        };
        monitor.Runtimes.Changed += () => dispatcher.BeginInvoke(() => ModelsChanged?.Invoke());
        monitor.Runtimes.ReplyFinished += _ => dispatcher.BeginInvoke(() => ModelsChanged?.Invoke());
        monitor.EventRaised += e => dispatcher.BeginInvoke(() => EventRaised?.Invoke(e));
        monitor.SessionChanged += s => dispatcher.BeginInvoke(() => SessionChanged?.Invoke(s));
    }

    public static AppServices Current => _current ?? throw new InvalidOperationException("App services not initialized");

    public static void Initialize(AppServices services) => _current = services;

    public MonitorService Monitor { get; }
    public SeriesLoader Loader { get; }
    public AppSettings Settings { get; private set; }

    /// <summary>True when CPU sensors are enabled in settings but the sensor helper is not installed.</summary>
    public bool CpuSensorsUnavailable { get; }

    public event Action<Sample>? Tick;
    public event Action<EventRecord>? EventRaised;
    public event Action<LlmSessionSummary?>? SessionChanged;
    public event Action? SettingsChanged;

    /// <summary>Loaded or downloaded models changed, or a reply finished.</summary>
    public event Action? ModelsChanged;

    /// <summary>Requests that the main window show History focused on a sensor and time.</summary>
    public event Action<string?, long, long>? NavigateToHistory;

    public event Action<long>? NavigateToSession;

    public void UpdateSettings(AppSettings settings)
    {
        Settings = settings.Clone();
        SettingsStore.Save(Settings);
        Monitor.ApplySettings(Settings);
        SettingsChanged?.Invoke();
    }

    /// <summary>Changes only the overlay's settings, e.g. from the tray menu.</summary>
    public void UpdateOverlay(Action<OverlaySettings> change)
    {
        var settings = Settings.Clone();
        change(settings.Overlay);
        UpdateSettings(settings);
    }

    /// <summary>Changes only how the app looks, right away. Nothing that is measured depends on it.</summary>
    /// <param name="save">False while a color is being dragged, to not write the file many times a second.</param>
    public void UpdateAppearance(Action<AppearanceSettings> change, bool save = true)
    {
        change(Settings.Appearance);
        if (save)
            SettingsStore.Save(Settings);
        Theme.Appearance.Apply(Settings.Appearance);
    }

    /// <summary>Remembers where the overlay was dropped. Nothing else depends on it, so nobody is notified.</summary>
    public void SaveOverlayPosition(double left, double top)
    {
        (Settings.Overlay.Left, Settings.Overlay.Top) = (left, top);
        SettingsStore.Save(Settings);
    }

    public void ShowHistory(string? key, long fromMs, long toMs) => NavigateToHistory?.Invoke(key, fromMs, toMs);

    public void ShowSession(long id) => NavigateToSession?.Invoke(id);

    public string DisplayName(string key) => Monitor.Sensor(key)?.Name ?? key;

    public string Unit(string key) => Monitor.Sensor(key)?.Unit ?? "";

    /// <summary>Electricity cost, or null when no price is set.</summary>
    public string? Cost(double wattHours)
    {
        if (Settings.ElectricityPrice <= 0)
            return null;
        var cost = wattHours / 1000 * Settings.ElectricityPrice;
        return cost < 0.001 ? $"<{Settings.CurrencySymbol}0.001" : Settings.CurrencySymbol + cost.ToString(cost >= 1 ? "0.00" : "0.000");
    }

    public static string Format(double? value, string unit) => value is not { } v
        ? "n/a"
        : unit switch
        {
            "°C" => $"{v:0}",
            "W" => $"{v:0}",
            "%" => $"{v:0}",
            "GB" => $"{v:0.0}",
            "MHz" or "RPM" => $"{v:0}",
            "flag" => v > 0 ? "yes" : "no",
            _ => $"{v:0.#}",
        };
}
