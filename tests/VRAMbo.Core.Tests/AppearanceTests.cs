using VRAMbo.Core.Insights;
using VRAMbo.Core.Model;
using VRAMbo.Core.Settings;

namespace VRAMbo.Core.Tests;

public sealed class AppearanceTests
{
    private static AppSettings FromFile(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"vrambo-look-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, json);
            return SettingsStore.Load(path);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".bad");
        }
    }

    [Fact]
    public void An_update_keeps_the_look_people_had()
    {
        var a = FromFile("""{ "PollSeconds": 3 }""").Appearance;
        Assert.True(a.Matches(AppearanceSettings.Preset(AppTheme.Default)));
        Assert.Equal((AppTheme.Default, AppIconKind.Thermometer, MenuStyle.Full, BackgroundStyle.Plain, DashboardLayout.Cards), (a.Theme, a.Icon, a.Menu, a.Background, a.Dashboard));
        Assert.False(a.HeatGlow || a.TrayShowsIcon);
    }

    [Fact]
    public void Everything_chosen_is_still_there_after_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vrambo-look-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new AppSettings
            {
                Appearance = new()
                {
                    Theme = AppTheme.Daylight, Icon = AppIconKind.TiedV, IconTone = AppIconTone.Violet, Menu = MenuStyle.Hidden, SmallMenu = MenuStyle.Hidden,
                    Colors = new() { [ColorPart.Background] = "#FF0000", [ColorPart.Load] = "#00FF7F" }, MenuWidth = 250, Background = BackgroundStyle.Circuit, HeatGlow = true, Dashboard = DashboardLayout.MemoryFirst, TrayShowsIcon = true,
                },
            };
            SettingsStore.Save(settings, path);
            Assert.Equivalent(settings.Appearance, SettingsStore.Load(path).Appearance, strict: true);
            Assert.Contains("\"Daylight\"", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("""{ "PollSeconds": 3, "Appearance": { "Theme": "FromTheFuture", "Icon": 99, "Menu": null, "SmallMenu": "Full", "MenuWidth": 5000, "HeatGlow": true } }""")]
    [InlineData("""{ "PollSeconds": 3, "Appearance": { "Theme": "17", "Icon": { "a": 1 }, "Menu": [], "MenuWidth": 341, "HeatGlow": true } }""")]
    public void A_look_this_version_does_not_know_does_not_cost_the_other_settings(string json)
    {
        var s = FromFile(json);
        Assert.Equal(3, s.PollSeconds);
        Assert.True(s.Appearance.HeatGlow);
        Assert.Equal((AppTheme.Default, AppIconKind.Thermometer, MenuStyle.Full), (s.Appearance.Theme, s.Appearance.Icon, s.Appearance.Menu));
        Assert.Equal(MenuStyle.Slim, s.Appearance.SmallMenu);
        Assert.Equal(AppearanceSettings.MaxMenuWidth, s.Appearance.MenuWidth);
    }

    [Theory]
    [InlineData("""{ "Background": "f00", "text": "#12ab9F", "Sky": "#000000", "7": 5, "Cards": "red", "Accent": null, "Load": { "a": 1 } }""", "Background=#FF0000,Text=#12AB9F")]
    [InlineData("null", "")]
    [InlineData("[1, 2]", "")]
    [InlineData("\"red\"", "")]
    public void Colors_that_cannot_be_read_are_left_out(string colors, string kept)
    {
        var s = FromFile("{ \"PollSeconds\": 3, \"Appearance\": { \"Colors\": " + colors + ", \"HeatGlow\": true } }");
        Assert.Equal((3, true), (s.PollSeconds, s.Appearance.HeatGlow));
        Assert.Equal(kept, string.Join(',', s.Appearance.Colors.OrderBy(c => c.Key).Select(c => $"{c.Key}={c.Value}")));
    }

    [Fact]
    public void Own_colors_are_a_change_until_a_set_of_colors_is_chosen()
    {
        var a = new AppearanceSettings { Colors = { [ColorPart.Text] = "#FFFFFF" } };
        Assert.False(a.Matches(AppearanceSettings.Preset(AppTheme.Default)));
        a.ChooseTheme(AppTheme.Default);
        Assert.True(a.Matches(AppearanceSettings.Preset(AppTheme.Default)));
        a.Colors[ColorPart.Text] = "#FFFFFF";
        a.Use(AppearanceSettings.Preset(AppTheme.QuietGray));
        Assert.Empty(a.Colors);
    }

    [Fact]
    public void The_color_wheel_finds_the_way_back_to_every_color()
    {
        Assert.Equal(new Rgb(255, 0, 0), Rgb.FromHsv(0, 1, 1));
        Assert.Equal(new Rgb(0, 255, 0), Rgb.FromHsv(120, 1, 1));
        Assert.Equal(new Rgb(0, 0, 255), Rgb.FromHsv(-120, 1, 1));
        for (var i = 0; i < 1 << 24; i += 4099)
        {
            var color = new Rgb((byte)(i >> 16), (byte)(i >> 8), (byte)i);
            var (h, s, v) = color.ToHsv();
            Assert.Equal(color, Rgb.FromHsv(h, s, v));
        }
        Assert.Equal(21, new Rgb(0, 0, 0).Contrast(new Rgb(255, 255, 255)), 3);
    }

    [Fact]
    public void An_empty_look_is_the_default() => Assert.Equal(AppTheme.Default, FromFile("""{ "Appearance": null }""").Appearance.Theme);

    [Fact]
    public void Each_preset_is_recognized_and_changing_a_part_is_noticed()
    {
        foreach (var theme in Enum.GetValues<AppTheme>())
        {
            var mine = new AppearanceSettings { MenuWidth = 300, TrayShowsIcon = true };
            mine.Use(AppearanceSettings.Preset(theme));
            Assert.Equal(new[] { theme }, Enum.GetValues<AppTheme>().Where(t => mine.Matches(AppearanceSettings.Preset(t))));
            Assert.True(mine is { MenuWidth: 300, TrayShowsIcon: true });

            // Pressing the menu button is not a change to the look.
            mine.ToggleMenu();
            Assert.True(mine.Matches(AppearanceSettings.Preset(theme)));
            mine.HeatGlow = !mine.HeatGlow;
            Assert.False(mine.Matches(AppearanceSettings.Preset(theme)));
        }
    }

    [Fact]
    public void The_menu_button_goes_back_to_the_small_menu_that_was_chosen()
    {
        var a = new AppearanceSettings();
        a.ToggleMenu();
        Assert.Equal(MenuStyle.Slim, a.Menu);
        a.ChooseMenu(MenuStyle.Hidden);
        a.ToggleMenu();
        Assert.Equal(MenuStyle.Full, a.Menu);
        a.ToggleMenu();
        Assert.Equal(MenuStyle.Hidden, a.Menu);
        a.ChooseMenu(MenuStyle.Full);
        a.ToggleMenu();
        Assert.Equal(MenuStyle.Hidden, a.Menu);
    }

    private static double? Heat(IReadOnlyDictionary<string, Severity>? alerts, params (string Key, double Value)[] values) =>
        HeatLevel.Of(new Sample(0, values.ToDictionary(v => v.Key, v => v.Value), null), alerts);

    [Fact]
    public void Heat_follows_the_hottest_sensor()
    {
        Assert.True(Heat(null, (SensorKeys.GpuTempCore, 41), (SensorKeys.GpuTempMemory, 52)) < HeatLevel.Warm);
        Assert.InRange(Heat(null, (SensorKeys.GpuTempCore, 66), (SensorKeys.GpuTempMemory, 78))!.Value, HeatLevel.Warm, 0.7);
        Assert.Equal(1, Heat(null, (SensorKeys.GpuTempCore, 60), (SensorKeys.GpuTempMemory, 104)));
        Assert.Equal(1, Heat(null, ("gpu0.temp.core", 40), ("gpu1.temp.core", 95)));
        Assert.Equal(0, Heat(null, (SensorKeys.GpuTempCore, 20)));
    }

    [Fact]
    public void Heat_ignores_what_is_not_a_graphics_card_temperature()
    {
        Assert.Null(Heat(null, (SensorKeys.CpuTempPackage, 99), (SensorKeys.GpuPower, 300), (SensorKeys.GpuTempDelta, 90), (SensorKeys.GpuTempCore, double.NaN)));
        Assert.Null(Heat(null));
    }

    [Fact]
    public void An_alert_the_user_set_low_still_turns_the_glow_hot()
    {
        var reading = (SensorKeys.GpuTempCore, 62.0);
        var calm = Heat(new Dictionary<string, Severity> { [SensorKeys.GpuTempCore] = Severity.Info }, reading);
        Assert.Equal(Heat(null, reading), calm);
        Assert.True(Heat(new Dictionary<string, Severity> { [SensorKeys.GpuTempCore] = Severity.Warning }, reading) > calm);
        Assert.Equal(1, Heat(new Dictionary<string, Severity> { [SensorKeys.GpuTempCore] = Severity.Critical }, reading));
        Assert.Equal(calm, Heat(new Dictionary<string, Severity> { [SensorKeys.GpuVramPct] = Severity.Critical }, reading));
    }
}
