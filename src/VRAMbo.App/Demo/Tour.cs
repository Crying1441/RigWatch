using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VRAMbo.App.Controls;
using VRAMbo.App.Views;
using VRAMbo.Core;
using VRAMbo.Core.Model;

namespace VRAMbo.App.Demo;

/// <summary>The script of the demo video.</summary>
internal sealed class Tour(MainWindow window, MonitorService monitor, string file, string ffmpeg)
{
    private FrameworkElement Root => (FrameworkElement)window.Content;

    private Point At(FrameworkElement what, double x = 0.5, double y = 0.5) => what.TranslatePoint(new Point(what.ActualWidth * x, what.ActualHeight * y), Root);

    private Point Menu(string page) => At((FrameworkElement)window.Nav.ItemContainerGenerator.ContainerFromItem(window.Nav.Items.Cast<NavItem>().First(i => i.Page == page)), 0.42);

    public async Task RunAsync()
    {
        window.Navigate("dashboard");
        await Task.Delay(14_000);
        using var film = new Film(file, ffmpeg);

        film.Scene = Film.Card("VRAMbo", "See what local LLMs do to your PC");
        await film.HoldAsync(2.4);
        await film.CutAsync(() => film.Scene = Root);
        film.ShowMouse = true;

        await DashboardAsync(film);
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

    private async Task DashboardAsync(Film film)
    {
        var page = window.Page<DashboardPage>();
        film.Caption = "Live readings, measured against your card's real limits";
        await film.HoldAsync(1.2);
        await film.MoveAsync(At(page.CardsList, 0.42, 0.2), 0.9);
        await film.HoldAsync(2.6);

        film.Caption = "Show only the cards you care about";
        FrameworkElement list = null!;
        void Draw()
        {
            list = Pictures.CardList(page, 520);
            var picture = new RenderTargetBitmap((int)list.ActualWidth, (int)list.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            picture.Render(list);
            film.OnTop = (picture, new Rect(new Point(At(page.CustomizeButton, 1).X - list.ActualWidth, At(page.CustomizeButton, 0, 1).Y + 6), list.RenderSize));
        }
        await film.ClickAsync(At(page.CustomizeButton), Draw);
        await film.HoldAsync(0.5);
        var box = Pictures.Inside<CheckBox>(list).First(c => c.DataContext is ViewModels.CardToggle { Key: SensorKeys.GpuVramLlm });
        var at = film.OnTop!.Value.At.TopLeft + (Vector)box.TranslatePoint(new Point(16, box.ActualHeight / 2), list);
        await film.ClickAsync(at, () =>
        {
            box.IsChecked = true;
            Pictures.Click(box);
            Draw();
        });
        await film.HoldAsync(0.9);
        await film.ClickAsync(At(page.CardsList, 0.7, 0.35), () => film.OnTop = null, 0.5);
        await film.HoldAsync(1.6);
    }

    private async Task HistoryAsync(Film film)
    {
        await film.ClickAsync(Menu("history"), () => window.Navigate("history"));
        film.Caption = "Up to two years of history";
        var chart = window.Page<HistoryPage>().Chart;
        await film.HoldAsync(0.8);
        await Preset(film, chart, "30d");
        await film.HoldAsync(0.7);
        await Preset(film, chart, "1y");
        await film.HoldAsync(1.0);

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
        await film.HoldAsync(1.8);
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
        await film.MoveAsync(At(library, 0.52, 0.8), 1.8);
        await film.HoldAsync(1.6);
    }

    private async Task SessionsAsync(Film film)
    {
        await film.ClickAsync(Menu("sessions"), () => window.Navigate("sessions"));
        film.Caption = "Every run: speed, tokens, energy, cost and heat";
        var page = window.Page<SessionsPage>();
        await film.HoldAsync(0.9);
        var pair = Pictures.PairToCompare(page.Grid).Select(r => r.Record.Id).ToList();
        await film.ClickAsync(Place(page.Grid, pair[0]), () => page.Grid.SelectedItem = Row(page.Grid, pair[0]));
        await film.HoldAsync(2.0);
        film.Caption = "Ctrl+click a second run to compare them";
        await film.ClickAsync(Place(page.Grid, pair[1]), () => page.Grid.SelectedItems.Add(Row(page.Grid, pair[1])));
        await film.HoldAsync(2.6);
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
        await InsightTab(film, page, "efficiency", "Which model does the most with the least energy");
        await film.HoldAsync(1.9);
        await InsightTab(film, page, "vram", "What is filling your VRAM");
        await OverPlot(film, page, 0.85, 1.0);
        await film.HoldAsync(1.0);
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
