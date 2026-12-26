using System.Text.Json;
using System.Text.Json.Serialization;

namespace VRAMbo.Core.Settings;

/// <summary>The sets of colors. Default is how the app looked before there was a choice.</summary>
public enum AppTheme { Default, JungleNight, BlueBoard, QuietGray, Daylight }

/// <summary>What the user can give a color of their own. Shades that belong to one of these are worked out from it.</summary>
public enum ColorPart { Background, Cards, Text, Accent, Models, OtherPrograms, Temperatures, Power, Load, Normal, Warning, Critical }

public enum AppIconKind { Thermometer, HeadbandChip, MemoryStack, TiedV, LevelChip }

/// <summary>The color of the icon. The thermometer only comes in its own.</summary>
public enum AppIconTone { Bone, Jungle, Blue, Graphite, Violet }

public enum MenuStyle { Full, Slim, Hidden, Top }

public enum BackgroundStyle { Plain, Circuit }

public enum DashboardLayout { Cards, MemoryFirst }

/// <summary>How the app looks. Every part can be combined with every other.</summary>
public sealed class AppearanceSettings
{
    public const double MinMenuWidth = 170, MaxMenuWidth = 340, UsualMenuWidth = 216;

    [JsonConverter(typeof(LenientEnumConverter<AppTheme>))] public AppTheme Theme { get; set; }

    /// <summary>Colors the user picked, as #RRGGBB, in place of the theme's.</summary>
    [JsonConverter(typeof(OwnColorsConverter))] public Dictionary<ColorPart, string> Colors { get; set; } = new();

    [JsonConverter(typeof(LenientEnumConverter<AppIconKind>))] public AppIconKind Icon { get; set; }
    [JsonConverter(typeof(LenientEnumConverter<AppIconTone>))] public AppIconTone IconTone { get; set; }
    [JsonConverter(typeof(LenientEnumConverter<MenuStyle>))] public MenuStyle Menu { get; set; }

    /// <summary>What the menu button turns the full menu into, and back from.</summary>
    [JsonConverter(typeof(LenientEnumConverter<MenuStyle>))] public MenuStyle SmallMenu { get; set; } = MenuStyle.Slim;

    /// <summary>Width of the full menu, which can be dragged.</summary>
    public double MenuWidth { get; set; } = UsualMenuWidth;

    [JsonConverter(typeof(LenientEnumConverter<BackgroundStyle>))] public BackgroundStyle Background { get; set; }

    /// <summary>A light at the bottom of the window that follows the temperatures.</summary>
    public bool HeatGlow { get; set; }

    [JsonConverter(typeof(LenientEnumConverter<DashboardLayout>))] public DashboardLayout Dashboard { get; set; }

    /// <summary>The tray shows the app's icon instead of the temperature.</summary>
    public bool TrayShowsIcon { get; set; }

    /// <summary>The ready-made combination that belongs to a theme.</summary>
    public static AppearanceSettings Preset(AppTheme theme) => theme switch
    {
        AppTheme.JungleNight => new() { Theme = theme, Icon = AppIconKind.HeadbandChip, HeatGlow = true, Dashboard = DashboardLayout.MemoryFirst },
        AppTheme.BlueBoard => new()
        {
            Theme = theme, Icon = AppIconKind.HeadbandChip, IconTone = AppIconTone.Blue, Menu = MenuStyle.Top, SmallMenu = MenuStyle.Top,
            Background = BackgroundStyle.Circuit, Dashboard = DashboardLayout.MemoryFirst,
        },
        AppTheme.QuietGray => new()
        {
            Theme = theme, Icon = AppIconKind.HeadbandChip, IconTone = AppIconTone.Graphite, Menu = MenuStyle.Slim, Dashboard = DashboardLayout.MemoryFirst,
        },
        AppTheme.Daylight => new() { Theme = theme, Icon = AppIconKind.HeadbandChip, Dashboard = DashboardLayout.MemoryFirst },
        _ => new(),
    };

    /// <summary>Takes over everything a preset decides. The menu's width and the tray are the user's own.</summary>
    public void Use(AppearanceSettings preset)
    {
        (Theme, Icon, IconTone, Menu, SmallMenu) = (preset.Theme, preset.Icon, preset.IconTone, preset.Menu, preset.SmallMenu);
        (Background, HeatGlow, Dashboard) = (preset.Background, preset.HeatGlow, preset.Dashboard);
        Colors = new(preset.Colors);
    }

    /// <summary>True while nothing a preset decides was changed. The menu button doesn't count: it is meant to be used.</summary>
    public bool Matches(AppearanceSettings preset) =>
        (Theme, Icon, Background, HeatGlow, Dashboard) == (preset.Theme, preset.Icon, preset.Background, preset.HeatGlow, preset.Dashboard)
        && Colors.Count == 0
        && (Icon == AppIconKind.Thermometer || IconTone == preset.IconTone)
        && (Menu == preset.Menu || Menu == MenuStyle.Full || Menu == preset.SmallMenu);

    /// <summary>A theme as it comes, without colors of the user's own.</summary>
    public void ChooseTheme(AppTheme theme)
    {
        Theme = theme;
        Colors.Clear();
    }

    /// <summary>The menu button: full, or back to the smaller menu used last.</summary>
    public void ToggleMenu() => Menu = Menu == MenuStyle.Full ? SmallMenu : MenuStyle.Full;

    public void ChooseMenu(MenuStyle menu)
    {
        Menu = menu;
        if (menu != MenuStyle.Full)
            SmallMenu = menu;
    }

    internal void Normalize()
    {
        Colors ??= new();
        MenuWidth = double.IsFinite(MenuWidth) ? Math.Clamp(MenuWidth, MinMenuWidth, MaxMenuWidth) : UsualMenuWidth;
        if (SmallMenu == MenuStyle.Full)
            SmallMenu = MenuStyle.Slim;
    }
}

/// <summary>
/// Reads a name this version doesn't know, from a newer one or a typo, as the first choice. The usual converter would
/// fail, and with it all other settings would be lost.
/// </summary>
internal sealed class LenientEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return Enum.TryParse<T>(reader.GetString(), true, out var value) && Enum.IsDefined(value) ? value : default;
        reader.Skip();
        return default;
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
