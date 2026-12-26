using System.IO;
using System.Windows;
using System.Windows.Controls;
using VRAMbo.Core;
using VRAMbo.Core.Model;
using VRAMbo.Core.Settings;

namespace VRAMbo.App;

/// <summary>
/// Screenshots, the demo video and the memory measurements. Only compiled with -p:Demo=true.
/// <list type="bullet">
/// <item>--capture &lt;folder&gt; saves a picture of every page; --pages dashboard,models limits it.</item>
/// <item>--hotter 25 makes the made-up graphics card that much warmer.</item>
/// <item>--looks all or --looks JungleNight,Daylight repeats that for each look, in a folder of its own.</item>
/// <item>--own Background=#7A0000,Text=#FFFFFF changes single colors of the current look.</item>
/// <item>--tour &lt;file.mp4&gt; --ffmpeg &lt;ffmpeg.exe&gt; records the demo video.</item>
/// <item>--hover &lt;file.txt&gt; measures how smoothly the Insights graphs follow the mouse. This one is on the screen for a few
/// seconds per graph, because Windows doesn't draw what is off it.</item>
/// <item>--simulate shows a made-up PC instead of this one. Pictures and the video always do, and only start with
/// VRAMBO_DATA_DIR set, so nothing real can end up in them.</item>
/// <item>--real-pc lifts that for --capture. Only for measure-memory.ps1, which throws its pictures away.</item>
/// <item>--size 1280x800 sets the window size, --scale 1.5 the sharpness of the pictures.</item>
/// <item>--hold 60 keeps running that long afterwards, --hide with the window closed to the tray.</item>
/// </list>
/// Otherwise the window stays off the screen, so nothing gets in the way and nothing else can end up in a picture.
/// </summary>
public partial class App
{
    private static string? Option(string name) => Environment.GetCommandLineArgs().SkipWhile(a => a != name).Skip(1).FirstOrDefault();

    partial void PrepareDemo(string[] args, ref bool demo)
    {
        demo = args.Contains("--capture") || args.Contains("--tour") || args.Contains("--hover");
        var pictures = args.Contains("--tour") || args.Contains("--capture") && !args.Contains("--real-pc");
        if (pictures && VRAMboPaths.OtherDir == null)
        {
            Console.Error.WriteLine("Set VRAMBO_DATA_DIR to a folder with made-up data first. Pictures are never taken of your own.");
            Environment.Exit(2);
        }
        if (args.Contains("--simulate") || pictures)
            MonitorService.Simulated = new Demo.DemoPc { Hotter = double.TryParse(Option("--hotter"), out var degrees) ? degrees : 0 };
    }

    partial void RunDemo()
    {
        if (Option("--capture") == null && Option("--tour") == null && Option("--hover") == null)
            return;
        var window = EnsureWindow();
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        (window.Left, window.Top, window.ShowActivated) = (Option("--hover") != null ? 40 : -20000, Option("--hover") != null ? 40 : 0, false);
        var size = (Option("--size") ?? (Option("--tour") != null ? "1440x810" : "1440x900")).Split('x');
        (window.Width, window.Height) = (int.Parse(size[0]), int.Parse(size[1]));
        window.Show();
        _ = RunDemoAsync();
    }

    private async Task RunDemoAsync()
    {
        try
        {
            if (Option("--tour") is { } video)
                await new Demo.Tour(_window!, _monitor!, video, Option("--ffmpeg") ?? "ffmpeg").RunAsync();
            if (Option("--hover") is { } results)
                await HoverAsync(results);
            if (Option("--capture") is { } dir)
            {
                await Task.Delay(5000);
                var looks = Option("--looks") is { } names ? names == "all" ? Enum.GetNames<AppTheme>() : names.Split(',') : null;
                if (Option("--own") is { } own)
                {
                    AppServices.Current.UpdateAppearance(a =>
                    {
                        foreach (var pair in own.Split(','))
                            a.Colors[Enum.Parse<ColorPart>(pair.Split('=')[0])] = pair.Split('=')[1];
                    });
                }
                if (looks == null)
                    await CaptureAsync(dir);
                foreach (var name in looks ?? Array.Empty<string>())
                {
                    AppServices.Current.UpdateAppearance(a => a.Use(AppearanceSettings.Preset(Enum.Parse<AppTheme>(name))));
                    await CaptureAsync(Path.Combine(dir, name));
                }
            }
            if (double.TryParse(Option("--hold"), out var seconds))
            {
                if (Environment.GetCommandLineArgs().Contains("--hide"))
                    _window!.Hide();
                await Task.Delay(TimeSpan.FromSeconds(seconds));
            }
        }
        catch (Exception ex)
        {
            Log(ex);
        }
        ExitApp();
    }

    /// <summary>Circles a pretend mouse over each graph and counts the pictures that reach the screen.</summary>
    private async Task HoverAsync(string file)
    {
        var lines = new List<string>();
        _window!.Navigate("insights");
        var page = _window.Page<Views.InsightsPage>();
        foreach (var tab in new[] { "speed", "efficiency", "vram", "heat" })
        {
            Demo.Pictures.Tab(page, tab).IsChecked = true;
            await Task.Delay(2500);
            var plot = page.Plot;
            var (clock, frames, longest, last) = (System.Diagnostics.Stopwatch.StartNew(), 0, 0.0, 0.0);
            void Next(object? sender, EventArgs e)
            {
                var t = clock.Elapsed.TotalSeconds;
                (longest, last) = (Math.Max(longest, t - last), t);
                frames++;
                var at = new Point(plot.ActualWidth * (0.5 + 0.42 * Math.Sin(t * 2.1)), plot.ActualHeight * (0.45 + 0.33 * Math.Cos(t * 3.3)));
                Demo.Pictures.Call(plot, "Update", (Point?)at, false);
            }
            System.Windows.Media.CompositionTarget.Rendering += Next;
            await Task.Delay(4000);
            System.Windows.Media.CompositionTarget.Rendering -= Next;
            lines.Add($"{tab,-11} {frames / clock.Elapsed.TotalSeconds,5:0} pictures per second, longest wait {longest * 1000,4:0} ms");
        }
        File.WriteAllLines(file, lines);
    }

    private async Task CaptureAsync(string dir)
    {
        var window = _window!;
        void Insights(string tab)
        {
            window.Navigate("insights");
            Demo.Pictures.Tab(window.Page<Views.InsightsPage>(), tab).IsChecked = true;
        }
        void Settings(Func<Views.SettingsPage, FrameworkElement> card, Func<Views.SettingsPage, RadioButton>? tab = null)
        {
            window.Navigate("settings");
            var page = window.Page<Views.SettingsPage>();
            if (tab != null)
                tab(page).IsChecked = true;
            page.UpdateLayout();
            page.Scroller.ScrollToVerticalOffset(card(page).TranslatePoint(new Point(), (UIElement)page.Scroller.Content).Y);
        }
        var now = TimeUtil.NowMs();
        var steps = new (string Name, Action Go)[]
        {
            ("dashboard", () => window.Navigate("dashboard")),
            ("dashboard-expanded", () =>
            {
                if (window.Page<Views.DashboardPage>().DataContext is ViewModels.DashboardViewModel vm && (vm.Cards.FirstOrDefault(c => c.Key == SensorKeys.GpuVramUsed) ?? vm.Cards.FirstOrDefault(c => c.Key == SensorKeys.GpuTempCore)) is { } card)
                    card.IsExpanded = true;
            }),
            ("models", () => window.Navigate("models")),
            ("history-24h", () => window.Navigate("history")),
            ("history-30d", () => window.Page<Views.HistoryPage>().Chart.SetPreset(TimeSpan.FromDays(30))),
            ("history-1y", () => window.Page<Views.HistoryPage>().Chart.SetPreset(null)),
            ("history-zoom-spike", () => window.Page<Views.HistoryPage>().ShowRange(SensorKeys.GpuTempMemory,
                now - 20L * 86_400_000 - 6 * 3_600_000, now - 20L * 86_400_000 + 6 * 3_600_000)),
            ("sessions", () =>
            {
                window.Navigate("sessions");
                var last = _monitor!.Db.QuerySessions(now - 7L * 86_400_000, now).Where(s => s.EndMs != null).MaxBy(s => s.StartMs);
                if (last != null)
                    window.Page<Views.SessionsPage>().Select(last.Id);
            }),
            ("sessions-compare", () =>
            {
                var grid = window.Page<Views.SessionsPage>().Grid;
                grid.SelectedItems.Clear();
                foreach (var row in Demo.Pictures.PairToCompare(grid))
                    grid.SelectedItems.Add(row);
            }),
            ("insights-speed", () => Insights("speed")),
            ("insights-calendar", () => Insights("calendar")),
            ("insights-efficiency", () => Insights("efficiency")),
            ("insights-vram", () => Insights("vram")),
            ("insights-heat", () => Insights("heat")),
            ("events", () => window.Navigate("events")),
            ("settings", () => Settings(p => p.AppearanceCard)),
            ("settings-alerts", () => Settings(p => p.AlertsCard, p => p.RulesTab)),
            ("settings-phone", () => Settings(p => p.AlertsCard, p => p.PhoneTab)),
            ("settings-discord", () => Settings(p => p.AlertsCard, p => p.DiscordTab)),
            ("settings-overlay", () => Settings(p => p.OverlayCard)),
            ("settings-llm", () => Settings(p => p.LlmCard)),
            ("settings-power", () => Settings(p => p.PowerCard)),
            ("settings-about", () =>
            {
                window.Navigate("settings");
                Demo.Pictures.Click(window.Page<Views.SettingsPage>().LicensesButton);
                Settings(p => p.LicensesButton);
            }),
        };
        Directory.CreateDirectory(dir);
        var scale = double.TryParse(Option("--scale"), out var s) ? s : 1;
        // Pages that build on an earlier one need that one listed too.
        var only = Option("--pages")?.Split(',');
        foreach (var (name, go) in steps.Where(s => only == null || only.Contains(s.Name)))
        {
            go();
            await Task.Delay(int.TryParse(Option("--wait"), out var ms) ? ms : 3000);
            Demo.Pictures.Save((FrameworkElement)window.Content, scale, Path.Combine(dir, name + ".png"));
        }
        if (only == null || only.Contains("customize"))
        {
            // A page that isn't shown keeps the colors it had until it is opened.
            window.Navigate("dashboard");
            await Task.Delay(500);
            Demo.Pictures.Save(Demo.Pictures.CardList(window.Page<Views.DashboardPage>()), scale, Path.Combine(dir, "customize.png"));
        }
        if (only == null || only.Contains("picker"))
        {
            window.Navigate("settings");
            await Task.Delay(500);
            Demo.Pictures.Save(Demo.Pictures.ColorPicker(window.Page<Views.SettingsPage>()), scale, Path.Combine(dir, "picker.png"));
        }
        if (only == null || only.Contains("overlay"))
        {
            var overlay = Demo.Pictures.OpenOverlay();
            await Task.Delay(1500);
            Demo.Pictures.Save((FrameworkElement)overlay.Content, scale, Path.Combine(dir, "overlay.png"));
            overlay.Close();
        }
    }
}

public partial class MainWindow
{
    internal T Page<T>() where T : UserControl => _pages.Values.OfType<T>().First();
}
