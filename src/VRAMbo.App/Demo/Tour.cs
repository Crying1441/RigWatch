using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using VRAMbo.App.Controls;
using VRAMbo.App.Views;
using VRAMbo.Core;
using VRAMbo.Core.Model;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Demo;

/// <summary>The script of the demo video.</summary>
internal sealed class Tour(MainWindow window, MonitorService monitor, string file, string ffmpeg)
{
    private FrameworkElement Root => (FrameworkElement)window.Content;

    private Point At(FrameworkElement what, double x = 0.5, double y = 0.5) => what.TranslatePoint(new Point(what.ActualWidth * x, what.ActualHeight * y), Root);

    private Point Menu(string page) => At((FrameworkElement)window.Nav.ItemContainerGenerator.ContainerFromItem(window.Nav.Items.Cast<NavItem>().First(i => i.Page == page)), 0.42);

    public async Task RunAsync()
    {
        Use(AppTheme.JungleNight);
        window.Navigate("dashboard");
        await Task.Delay(14_000);
        using var film = new Film(file, ffmpeg);

        film.Scene = Film.Card("VRAMbo", "See what local LLMs do to your PC");
        await film.HoldAsync(2.4);
        await film.CutAsync(() => film.Scene = Root);
        film.ShowMouse = true;

        await DashboardAsync(film);
        await LooksAsync(film);
        await ColorsAsync(film);
        await IconsAndMenuAsync(film);
        await GlowAsync(film);
        await HistoryAsync(film);
        await ModelsAsync(film);
        await SessionsAsync(film);
        await InsightsAsync(film);
        await OverlayAsync(film);
        await AlertsAsync(film);

        film.ShowMouse = false;
        film.Caption = "";
        await film.HoldAsync(0.2);
        await film.CutAsync(() => film.Scene = Film.Card("VRAMbo", "Free and open source for Windows", "github.com/Crying1441/VRAMbo   ·   recorded with demo data"));
        await film.HoldAsync(3.2);
    }

    private static void Use(AppTheme theme) => AppServices.Current.UpdateAppearance(a => a.Use(AppearanceSettings.Preset(theme)));

    private AppearanceSection Section => Pictures.Inside<AppearanceSection>(window.Page<SettingsPage>()).First();

    private static ToggleButton Choice(DependencyObject row, string name) =>
        Pictures.Inside<ToggleButton>(row).First(b => AutomationProperties.GetName(b) == name);

    private Task ChooseAsync(Film film, ToggleButton button, double seconds = 0.6) => film.ClickAsync(At(button), () => Pictures.Click(button), seconds);

    private async Task DashboardAsync(Film film)
    {
        var hero = window.Page<DashboardPage>().Hero;
        film.Caption = "What fills your graphics memory, at a glance";
        await film.HoldAsync(0.9);
        await film.MoveAsync(At(hero, 0.3, 0.5), 0.9);
        await film.HoldAsync(1.3);
        film.Caption = "Live token speed, tokens and energy";
        await film.MoveAsync(At(hero, 0.1, 0.86), 0.6);
        await film.MoveAsync(At(hero, 0.8, 0.86), 1.4);
        await film.HoldAsync(0.8);
    }

    private async Task LooksAsync(Film film)
    {
        await film.ClickAsync(Menu("settings"), () => window.Navigate("settings"));
        film.Caption = "New: pick a look, and it changes right away";
        await film.HoldAsync(0.9);
        await ChooseAsync(film, Choice(Section.Presets, "Blue board"));
        await film.HoldAsync(0.9);
        await film.ClickAsync(Menu("dashboard"), () => window.Navigate("dashboard"), 0.8);
        film.Caption = "Blue board";
        await film.HoldAsync(1.3);
        foreach (var (theme, name) in new[] { (AppTheme.QuietGray, "Quiet gray"), (AppTheme.Daylight, "Daylight"), (AppTheme.Default, "Default") })
        {
            await film.CutAsync(() => Use(theme));
            film.Caption = name;
            await film.HoldAsync(1.4);
        }
    }

    private async Task ColorsAsync(Film film)
    {
        await film.CutAsync(() =>
        {
            Use(AppTheme.JungleNight);
            window.Navigate("settings");
        });
        film.Caption = "Or use a color wheel to make your own";
        var section = Section;
        var picker = section.Picker;
        var chip = Choice(section.Parts, "Accent color");
        var place = new Point(At(chip, 1).X + 14, 236);
        void Draw()
        {
            picker.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            picker.Arrange(new Rect(picker.DesiredSize));
            picker.UpdateLayout();
            var picture = new RenderTargetBitmap((int)picker.ActualWidth, (int)picker.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            picture.Render(picker);
            film.OnTop = (picture, new Rect(place, picker.RenderSize));
        }
        // Not opened for real: Windows would move it onto the screen.
        await film.ClickAsync(At(chip), () =>
        {
            typeof(AppearanceSection).GetField("_part", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(section, ColorPart.Accent);
            chip.IsChecked = true;
            picker.Show("Accent", "Buttons, switches and what is selected.", Theme.Appearance.Look.Of(ColorPart.Accent), false);
            Draw();
        });
        var wheel = picker.Wheel;
        Point On(double hue, double share)
        {
            var radius = wheel.ActualWidth / 2 * share;
            var angle = hue * Math.PI / 180;
            return place + (Vector)wheel.TranslatePoint(new Point(wheel.ActualWidth / 2 + radius * Math.Cos(angle), wheel.ActualHeight / 2 - radius * Math.Sin(angle)), picker);
        }
        void Pick(double hue, double share)
        {
            wheel.Show(hue, share);
            Pictures.Call(picker, "Use", 0.96);
            Draw();
        }
        await film.ClickAsync(On(72, 0.62), () => Pick(72, 0.62), 0.6);
        for (var i = 1; i <= 84; i++)
        {
            var hue = 72 + 243.0 * i / 84;
            await film.MoveAsync(On(hue, 0.62), 1.0 / Film.Fps, _ => Pick(hue, 0.62));
        }
        await film.HoldAsync(1.1);
        await film.ClickAsync(At(section.Presets, 0.95, 0.5), () =>
        {
            film.OnTop = null;
            Pictures.Call(section, "ShowPicked", true);
            chip.IsChecked = false;
        }, 0.5);
        await film.HoldAsync(0.5);
    }

    private async Task IconsAndMenuAsync(Film film)
    {
        var section = Section;
        await film.CutAsync(() =>
        {
            Use(AppTheme.JungleNight);
            window.Page<SettingsPage>().Scroller.ScrollToVerticalOffset(section.Icons.TranslatePoint(new Point(0, -90), (UIElement)window.Page<SettingsPage>().Scroller.Content).Y);
        });
        film.Caption = "Five icons to choose from";
        await film.HoldAsync(0.5);
        foreach (var name in new[] { "Memory stack", "Tied V", "Level chip", "Headband chip" })
        {
            await ChooseAsync(film, Choice(section.Icons, name), 0.4);
            await film.HoldAsync(0.35);
        }
        film.Caption = "The menu: icons only, tabs on top, or hidden";
        foreach (var name in new[] { "Icons only", "Tabs on top", "Hidden", "Full" })
        {
            await ChooseAsync(film, Choice(section.Menus, name), 0.45);
            await film.HoldAsync(0.75);
        }
    }

    private async Task GlowAsync(Film film)
    {
        var pc = (DemoPc)MonitorService.Simulated!;
        pc.Hotter = -22;
        await film.ClickAsync(Menu("dashboard"), () =>
        {
            window.Navigate("dashboard");
            film.Caption = "";
        });
        await film.HoldAsync(0.3);
        film.CaptionOnTop = true;
        film.Caption = "Heat glow: barely there while your card is cool";
        film.ShowMouse = false;
        await film.HoldAsync(1.9);
        for (var degrees = -20; degrees <= 28; degrees += 2)
        {
            pc.Hotter = degrees;
            if (degrees == 2)
                film.Caption = "Amber as it warms up";
            if (degrees == 20)
                film.Caption = "Red when it is too hot";
            await film.HoldAsync(0.2);
        }
        await film.HoldAsync(2.0);
        film.ShowMouse = true;
        film.Caption = "";
        await film.HoldAsync(0.3);
        film.CaptionOnTop = false;
    }

    private async Task HistoryAsync(Film film)
    {
        await film.ClickAsync(Menu("history"), () =>
        {
            window.Navigate("history");
            ((DemoPc)MonitorService.Simulated!).Hotter = 0;
        });
        film.Caption = "Up to two years of history";
        var chart = window.Page<HistoryPage>().Chart;
        await film.HoldAsync(0.8);
        await Preset(film, chart, "30d");
        await film.HoldAsync(0.4);
        await Preset(film, chart, "1y");
        await film.HoldAsync(0.7);

        film.Caption = "Zoom from a whole year down to one spike";
        var spike = monitor.Db.QueryEvents(0, TimeUtil.NowMs()).Where(e => e.Severity == Severity.Critical).MaxBy(e => e.TimestampMs)!.TimestampMs;
        var to = At(chart.MainPlot, 0.88, 0.45);
        await film.MoveAsync(to, 0.6);
        foreach (var hours in new[] { 1400.0, 400, 96, 24, 8 })
        {
            // Never past now.
            var end = Math.Min(TimeUtil.NowMs(), spike + (long)(hours * 1_800_000));
            await film.CutAsync(() => chart.SetFixedRange(end - (long)(hours * 3_600_000), end), 450);
            await film.HoldAsync(0.32);
        }
        var over = chart.MainPlot;
        await film.MoveAsync(At(over, 0.5, 0.35), 0.8, p =>
        {
            var on = Root.TranslatePoint(p, over);
            Pictures.Call(chart, "ShowTip", new ScottPlot.Pixel(on.X, on.Y), Root.TranslatePoint(p, chart.Overlay));
        });
        await film.HoldAsync(1.2);
    }

    private async Task Preset(Film film, TimeSeriesChart chart, string name)
    {
        var button = chart.PresetPanel.Children.Cast<ToggleButton>().First(b => TextOf(b) == name);
        await film.ClickAsync(At(button), () => Pictures.Click(button), 0.45);
    }

    private static string? TextOf(ContentControl c) => c.Content as string ?? (c.Content as TextBlock)?.Text;

    private async Task ModelsAsync(Film film)
    {
        await film.ClickAsync(Menu("models"), () => window.Navigate("models"));
        film.Caption = "Will it fit? Know before you load it";
        var library = window.Page<ModelsPage>().Library;
        await film.HoldAsync(0.8);
        await film.MoveAsync(At(library, 0.5, 0.28), 0.8);
        await film.MoveAsync(At(library, 0.52, 0.8), 1.5);
        await film.HoldAsync(0.9);
    }

    private async Task SessionsAsync(Film film)
    {
        await film.ClickAsync(Menu("sessions"), () => window.Navigate("sessions"));
        film.Caption = "Every run: speed, tokens, energy, cost and heat";
        var page = window.Page<SessionsPage>();
        await film.HoldAsync(0.9);
        var pair = Pictures.PairToCompare(page.Grid).Select(r => r.Record.Id).ToList();
        await film.ClickAsync(Place(page.Grid, pair[0]), () => page.Grid.SelectedItem = Row(page.Grid, pair[0]));
        await film.HoldAsync(1.5);
        film.Caption = "Ctrl+click a second run to compare them";
        await film.ClickAsync(Place(page.Grid, pair[1]), () => page.Grid.SelectedItems.Add(Row(page.Grid, pair[1])));
        await film.HoldAsync(1.9);
    }

    // The list is read again after every reply, so remember the session and not its row.
    private static SessionRow Row(DataGrid grid, long id) => grid.Items.OfType<SessionRow>().First(r => r.Record.Id == id);

    private Point Place(DataGrid grid, long id)
    {
        var row = Row(grid, id);
        grid.ScrollIntoView(row);
        grid.UpdateLayout();
        return At((FrameworkElement)grid.ItemContainerGenerator.ContainerFromItem(row), 0.3);
    }

    private async Task InsightsAsync(Film film)
    {
        await film.ClickAsync(Menu("insights"), () => window.Navigate("insights"));
        var page = window.Page<InsightsPage>();
        film.Caption = "How long chats slow each model down";
        await film.HoldAsync(0.6);
        await OverPlot(film, page, 0.62, 1.3);
        await film.HoldAsync(1.0);
        await InsightTab(film, page, "calendar", "When you run them, and what it costs");
        await film.HoldAsync(1.9);
        await InsightTab(film, page, "heat", "Spot a dusty cooler: the same load, month by month");
        await film.HoldAsync(2.4);
    }

    private async Task InsightTab(Film film, InsightsPage page, string tag, string caption)
    {
        var tab = Pictures.Tab(page, tag);
        await film.ClickAsync(At(tab), () => tab.IsChecked = true, 0.55);
        film.Caption = caption;
    }

    private Task OverPlot(Film film, InsightsPage page, double toX, double seconds)
    {
        var to = At(page.Plot, toX, 0.45);
        if (Pictures.NearestDot(page.Plot, Root.TranslatePoint(to, page.Plot)) is { } dot)
            to = page.Plot.TranslatePoint(dot, Root);
        return film.MoveAsync(to, seconds, p => Pictures.Call(page.Plot, "Update", (Point?)Root.TranslatePoint(p, page.Plot), false));
    }

    private async Task OverlayAsync(Film film)
    {
        var overlay = Pictures.OpenOverlay();
        BitmapSource Picture()
        {
            var content = (FrameworkElement)overlay.Content;
            var picture = new RenderTargetBitmap(Math.Max(1, (int)(content.ActualWidth * 2)), Math.Max(1, (int)(content.ActualHeight * 2)), 192, 192, PixelFormats.Pbgra32);
            picture.Render(content);
            return picture;
        }
        await Task.Delay(1300);
        film.ShowMouse = false;
        void Place()
        {
            var picture = Picture();
            // Twice its size, to be readable in a small video.
            film.OnTop = (picture, new Rect(Film.Width - picture.PixelWidth - 34, 30, picture.PixelWidth, picture.PixelHeight));
        }
        await film.CutAsync(() =>
        {
            film.Scene = Film.OtherProgram();
            Place();
        });
        film.Caption = "A small overlay that stays on top of any app";
        for (var i = 0; i < 12; i++)
        {
            Place();
            await film.HoldAsync(0.27);
        }
        overlay.Close();
        film.OnTop = null;
    }

    private async Task AlertsAsync(Film film)
    {
        await film.CutAsync(() =>
        {
            film.Scene = Root;
            window.Navigate("settings");
            var page = window.Page<SettingsPage>();
            page.UpdateLayout();
            page.Scroller.ScrollToVerticalOffset(page.AlertsCard.TranslatePoint(new Point(), (UIElement)page.Scroller.Content).Y);
        });
        film.ShowMouse = true;
        film.Caption = "Alerts on your PC, your phone or Discord";
        var settings = window.Page<SettingsPage>();
        await film.HoldAsync(1.0);
        foreach (var tab in new[] { settings.PhoneTab, settings.DiscordTab })
        {
            await film.ClickAsync(At(tab), () => tab.IsChecked = true, 0.6);
            await film.HoldAsync(1.3);
        }
    }
}
