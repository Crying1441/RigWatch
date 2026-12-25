using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using RigWatch.App.Theme;
using RigWatch.App.Views;
using RigWatch.Core.Model;
using Wpf.Ui.Controls;

namespace RigWatch.App;

public partial class MainWindow : FluentWindow
{
    private readonly Dictionary<string, UserControl> _pages = new();

    public MainWindow()
    {
        InitializeComponent();
        Nav.SelectedIndex = 0;
        AppServices.Current.Tick += OnTick;
        AppServices.Current.NavigateToHistory += (key, from, to) =>
        {
            Navigate("history");
            ((HistoryPage)_pages["history"]).ShowRange(key, from, to);
        };
        AppServices.Current.NavigateToSession += id =>
        {
            Navigate("sessions");
            ((SessionsPage)_pages["sessions"]).Select(id);
        };
    }

    /// <summary>When false, closing the window hides it to the tray instead.</summary>
    public bool AllowClose { get; set; }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    public void Navigate(string page)
    {
        foreach (ListBoxItem item in Nav.Items)
        {
            if ((string)item.Tag == page)
            {
                Nav.SelectedItem = item;
                break;
            }
        }
    }

    internal T CapturePage<T>() where T : UserControl => _pages.Values.OfType<T>().First();

    internal void SaveSnapshot(string path) => SaveSnapshot(this, path);

    internal static void SaveSnapshot(Window window, string path)
    {
        if (window.Content is not FrameworkElement root)
            return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(root);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var stream = System.IO.File.Create(path);
        encoder.Save(stream);
    }

    private void OnNavChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is not ListBoxItem { Tag: string tag })
            return;
        if (!_pages.TryGetValue(tag, out var page))
        {
            page = tag switch
            {
                "history" => new HistoryPage(),
                "models" => new ModelsPage(),
                "sessions" => new SessionsPage(),
                "insights" => new InsightsPage(),
                "events" => new EventsPage(),
                "settings" => new SettingsPage(),
                _ => new DashboardPage(),
            };
            _pages[tag] = page;
        }
        PageHost.Content = page;
    }

    private void OnTick(Sample sample)
    {
        var services = AppServices.Current;
        var paused = services.Monitor.Sampler.IsPaused;
        var level = services.Monitor.Alerts.ActiveLevels().Values.DefaultIfEmpty(Severity.Info).Max();
        StatusDot.Fill = paused ? Palette.Brush(Palette.TextMuted) : Palette.Brush(Palette.For(level));
        StatusText.Text = paused ? "Paused" : level switch
        {
            Severity.Critical => "Critical alert",
            Severity.Warning => "Warning",
            _ => "All normal",
        };
        var gpu = sample.Get(SensorKeys.GpuTempCore);
        var power = sample.Get(SensorKeys.GpuPower);
        StatusDetail.Text = $"GPU {AppServices.Format(gpu, "°C")} °C  ·  {AppServices.Format(power, "W")} W";
    }
}
