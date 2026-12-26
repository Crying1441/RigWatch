using System.Text.Json;
using System.Text.Json.Serialization;
using VRAMbo.Core.Model;
using VRAMbo.Core.Rules;
using VRAMbo.Core.Sessions;
using VRAMbo.Core.Storage;

namespace VRAMbo.Core.Settings;

public sealed class DashboardCard
{
    public string Key { get; set; } = "";
    public bool Visible { get; set; } = true;
}

public sealed class SavedView
{
    public string Name { get; set; } = "";
    public List<string> Keys { get; set; } = new();
}

/// <summary>The small always-on-top window with the main readings.</summary>
public sealed class OverlaySettings
{
    /// <summary>The overlay keeps showing the last reply's speed after the session is over.</summary>
    public const string TokenSpeed = SensorKeys.LlmSpeed;

    /// <summary>What the overlay can show, in the order it is shown.</summary>
    public static readonly string[] Choices =
    {
        SensorKeys.GpuVramUsed, SensorKeys.RamUsed, SensorKeys.GpuTempCore, SensorKeys.GpuTempMemory, SensorKeys.GpuPower,
        SensorKeys.GpuLoadCore, SensorKeys.CpuLoadTotal, TokenSpeed,
    };

    public bool Enabled { get; set; }
    public List<string> Keys { get; set; } = DefaultKeys();

    /// <summary>Background opacity in percent; the text always stays solid.</summary>
    public int Opacity { get; set; } = 80;

    /// <summary>Text size in percent.</summary>
    public int Scale { get; set; } = 100;

    /// <summary>Mouse clicks go to whatever is behind the overlay, so it can't get in the way or be moved by accident.</summary>
    public bool ClickThrough { get; set; }

    /// <summary>Position on the desktop; null until it has been moved.</summary>
    public double? Left { get; set; }
    public double? Top { get; set; }

    public static List<string> DefaultKeys() =>
        new() { SensorKeys.GpuVramUsed, SensorKeys.RamUsed, SensorKeys.GpuTempCore, SensorKeys.GpuPower };

    internal void Normalize()
    {
        Keys = Choices.Where((Keys ??= new()).Contains).ToList();
        if (Keys.Count == 0)
            Keys = DefaultKeys();
        Opacity = Math.Clamp(Opacity, 0, 100);
        Scale = Math.Clamp(Scale, 75, 250);
        if (Left is { } l && !double.IsFinite(l) || Top is { } t && !double.IsFinite(t))
            Left = Top = null;
    }
}

public sealed class AppSettings
{
    public static readonly int[] HistoryIntervalPresets = { 1, 2, 5, 8, 10, 15, 30 };

    /// <summary>Fast poll rate, 1 to 5 seconds.</summary>
    public int PollSeconds { get; set; } = 1;

    /// <summary>History-tier bucket size in minutes. Any positive value is allowed; presets are offered in the UI.</summary>
    public int HistoryIntervalMinutes { get; set; } = 5;

    public int FineRetentionDays { get; set; } = 7;
    public int HistoryRetentionDays { get; set; } = 90;
    public int LongRetentionDays { get; set; } = 730;

    public bool CpuSensorsEnabled { get; set; }
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }

    /// <summary>Off, the window takes no VRAM and less RAM, which are better spent on models.</summary>
    public bool DrawWithGpu { get; set; }
    public bool ToastNotifications { get; set; } = true;

    public List<string> LlmProcesses { get; set; } = LlmProcessWatcher.DefaultNames.ToList();

    /// <summary>
    /// Which default process names this file has been offered (0 in files from before 2.1). New ones are added once,
    /// so a name the user removes stays removed.
    /// </summary>
    public int LlmProcessesVersion { get; set; }
    public string OllamaUrl { get; set; } = LlmModelProbe.DefaultOllamaUrl;
    public string LmStudioUrl { get; set; } = LlmModelProbe.DefaultLmStudioUrl;

    /// <summary>Read token speeds from the logs and local servers of LLM apps.</summary>
    public bool ReadTokenSpeed { get; set; } = true;

    /// <summary>Electricity price per kWh; 0 hides costs. Follows <see cref="ElectricityState"/> when one is chosen.</summary>
    public double ElectricityPrice { get; set; } = DefaultPrice;

    /// <summary>A code from <see cref="ElectricityPrices"/>, or empty for a price typed in by hand. Null in files from before 2.2.</summary>
    public string? ElectricityState { get; set; }

    /// <summary>What every copy started with before there was a list of states.</summary>
    private const double DefaultPrice = 0.17;

    public string CurrencySymbol { get; set; } = "$";
    public RemoteAlertSettings RemoteAlerts { get; set; } = new();
    public OverlaySettings Overlay { get; set; } = new();
    public AppearanceSettings Appearance { get; set; } = new();
    public List<AlertRule> AlertRules { get; set; } = AlertRule.Defaults();
    public List<DashboardCard> DashboardCards { get; set; } = DefaultCards();
    public List<SavedView> SavedViews { get; set; } = DefaultViews();

    public RetentionPolicy Retention => new(
        Math.Max(1, FineRetentionDays), Math.Max(1, HistoryRetentionDays), Math.Max(1, LongRetentionDays));

    public void Normalize()
    {
        PollSeconds = Math.Clamp(PollSeconds, 1, 5);
        HistoryIntervalMinutes = Math.Clamp(HistoryIntervalMinutes, 1, 24 * 60);
        ElectricityPrice = double.IsFinite(ElectricityPrice) ? Math.Clamp(ElectricityPrice, 0, 1000) : 0;
        CurrencySymbol = string.IsNullOrWhiteSpace(CurrencySymbol) ? "$" : CurrencySymbol.Trim();
        // Someone who never touched the price gets the current average; a price of their own stays as it is.
        ElectricityState ??= ElectricityPrice == DefaultPrice && CurrencySymbol == "$" ? ElectricityPrices.Average : "";
        if (ElectricityPrices.Find(ElectricityState) is { } state)
            (ElectricityState, ElectricityPrice, CurrencySymbol) = (state.Code, state.PerKwh, "$");
        else
            ElectricityState = "";
        LlmProcesses ??= new();
        if (LlmProcessesVersion < 1)
        {
            foreach (var name in LlmProcessWatcher.AddedIn21.Where(n => !LlmProcesses.Contains(n, StringComparer.OrdinalIgnoreCase)))
                LlmProcesses.Add(name);
            LlmProcessesVersion = 1;
        }
        Overlay ??= new();
        Overlay.Normalize();
        Appearance ??= new();
        Appearance.Normalize();
        RemoteAlerts ??= new();
        RemoteAlerts.Normalize();
        if (string.IsNullOrWhiteSpace(OllamaUrl)) OllamaUrl = LlmModelProbe.DefaultOllamaUrl;
        if (string.IsNullOrWhiteSpace(LmStudioUrl)) LmStudioUrl = LlmModelProbe.DefaultLmStudioUrl;
        AlertRules ??= AlertRule.Defaults();
        DashboardCards ??= DefaultCards();
        SavedViews ??= DefaultViews();

        foreach (var def in AlertRule.Defaults().Where(d => AlertRules.All(r => r.Id != d.Id)))
            AlertRules.Add(def);
        CardCatalog.Retire(DashboardCards);
        foreach (var card in DefaultCards().Where(d => DashboardCards.All(c => c.Key != d.Key)))
            DashboardCards.Add(card);
    }

    public static List<DashboardCard> DefaultCards() => new[]
    {
        SensorKeys.GpuTempCore, SensorKeys.GpuTempHotspot, SensorKeys.GpuTempMemory, SensorKeys.GpuPower,
        SensorKeys.GpuVramUsed, SensorKeys.GpuLoadCore, SensorKeys.GpuFanPct, SensorKeys.CpuLoadTotal,
        SensorKeys.RamUsed, SensorKeys.CpuTempPackage, SensorKeys.LlmSpeed,
    }.Select(k => new DashboardCard { Key = k }).ToList();

    public static List<SavedView> DefaultViews() => new()
    {
        new() { Name = "GPU thermals", Keys = { SensorKeys.GpuTempCore, SensorKeys.GpuTempHotspot, SensorKeys.GpuTempMemory, SensorKeys.GpuFanPct } },
        new() { Name = "LLM load", Keys = { SensorKeys.GpuTempCore, SensorKeys.GpuLoadCore, SensorKeys.GpuPower, SensorKeys.GpuVramPct } },
        new() { Name = "CPU and memory", Keys = { SensorKeys.CpuTempPackage, SensorKeys.CpuLoadTotal, SensorKeys.RamPct, SensorKeys.RamCommitPct } },
    };

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, SettingsStore.JsonOptions), SettingsStore.JsonOptions)!;
}

public static class SettingsStore
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(VRAMboPaths.DataDir, "settings.json");

    public static AppSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        AppSettings settings;
        try
        {
            settings = File.Exists(path)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions) ?? new AppSettings()
                : new AppSettings();
        }
        catch (JsonException)
        {
            File.Copy(path, path + ".bad", overwrite: true);
            settings = new AppSettings();
        }
        settings.Normalize();
        return settings;
    }

    public static void Save(AppSettings settings, string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }
}
