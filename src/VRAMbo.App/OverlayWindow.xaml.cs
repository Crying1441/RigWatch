using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using VRAMbo.App.Theme;
using VRAMbo.Core.Model;
using VRAMbo.Core.Settings;

namespace VRAMbo.App;

public sealed record OverlayRow(string Label, string Value, Brush Brush);

/// <summary>
/// A small always-on-top panel with the main readings. It never takes focus, and with "let clicks pass through" the
/// mouse ignores it completely. Drag it anywhere; the position is remembered.
/// </summary>
public partial class OverlayWindow : Window
{
    private const double ScreenMargin = 16;
    private readonly Action _open;
    private int _ticks;
    private bool _paused;

    public OverlayWindow(Action open)
    {
        InitializeComponent();
        _open = open;
        AppServices.Current.Tick += OnTick;
        Appearance.Changed += Apply;
        Closed += (_, _) =>
        {
            AppServices.Current.Tick -= OnTick;
            Appearance.Changed -= Apply;
        };
        Loaded += (_, _) => Place();
        Apply();
        if (AppServices.Current.Monitor.Latest is { } latest)
            Show(latest);
    }

    /// <summary>Applies the current overlay settings.</summary>
    public void Apply()
    {
        var s = AppServices.Current.Settings.Overlay;
        // Fully transparent pixels don't receive the mouse, so keep a trace of color while the overlay can be dragged.
        var alpha = (byte)Math.Max(s.ClickThrough ? 0 : 1, s.Opacity * 255 / 100);
        var ground = Palette.Overlay;
        Panel.Background = Palette.Brush(Color.FromArgb(alpha, ground.R, ground.G, ground.B));
        Panel.LayoutTransform = new ScaleTransform(s.Scale / 100.0, s.Scale / 100.0);
        Cursor = s.ClickThrough ? Cursors.Arrow : Cursors.SizeAll;
        SetStyles();
        if (AppServices.Current.Monitor.Latest is { } latest)
            Show(latest);
        if (IsLoaded)
            Dispatcher.BeginInvoke(Place, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        Rows.Opacity = _paused ? 0.45 : 1;
    }

    /// <summary>The rows for one sample, in the order of <see cref="OverlaySettings.Choices"/>. Sensors this PC lacks are left out.</summary>
    public static List<OverlayRow> Build(Sample sample, IEnumerable<string> keys, double? tokensPerSecond, IReadOnlyDictionary<string, Severity>? levels)
    {
        var rows = new List<OverlayRow>();
        foreach (var key in keys)
        {
            if (key == OverlaySettings.TokenSpeed)
            {
                rows.Add(new OverlayRow(Label(key), tokensPerSecond is { } tps ? $"{tps:0.#} tok/s" : "—", Palette.Brush(Palette.Text)));
                continue;
            }
            if (sample.Get(key) is not { } value)
                continue;
            var text = key switch
            {
                SensorKeys.GpuVramUsed or SensorKeys.RamUsed => SensorCapacity.For(key, sample.Values) is { } cap ? $"{value:0.0} / {cap.Nominal:0.#} GB" : $"{value:0.0} GB",
                SensorKeys.GpuPower => $"{value:0} W",
                SensorKeys.GpuLoadCore or SensorKeys.CpuLoadTotal => $"{value:0} %",
                _ => $"{value:0} °C",
            };
            var level = levels != null && levels.TryGetValue(key, out var l) && l >= Severity.Warning ? l : (Severity?)null;
            rows.Add(new OverlayRow(Label(key), text, Palette.Brush(level == null ? Palette.Text : Palette.For(level))));
        }
        return rows;
    }

    public static string Label(string key) => key switch
    {
        SensorKeys.GpuVramUsed => "VRAM",
        SensorKeys.RamUsed => "RAM",
        SensorKeys.GpuTempCore => "GPU temp",
        SensorKeys.GpuTempMemory => "Memory temp",
        SensorKeys.GpuPower => "GPU power",
        SensorKeys.GpuLoadCore => "GPU load",
        SensorKeys.CpuLoadTotal => "CPU load",
        OverlaySettings.TokenSpeed => "Last reply",
        _ => key,
    };

    private void Show(Sample sample)
    {
        var services = AppServices.Current;
        Rows.ItemsSource = Build(sample, services.Settings.Overlay.Keys, services.Monitor.LastReply?.TokensPerSecond, services.Monitor.Alerts.ActiveLevels());
    }

    private void OnTick(Sample sample)
    {
        Show(sample);
        // Other always-on-top windows can end up above this one; step back in front now and then.
        if (++_ticks % 5 == 0 && new WindowInteropHelper(this).Handle is var handle && handle != IntPtr.Zero)
            SetWindowPos(handle, TopmostHandle, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
    }

    /// <summary>Restores the saved position, or the top right corner if there is none or its monitor is gone.</summary>
    private void Place()
    {
        var s = AppServices.Current.Settings.Overlay;
        var desktop = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (s.Left is { } left && s.Top is { } top && desktop.Contains(new Point(left + ActualWidth / 2, top + ActualHeight / 2)))
        {
            (Left, Top) = (left, top);
            return;
        }
        Left = SystemParameters.WorkArea.Right - ActualWidth - ScreenMargin;
        Top = SystemParameters.WorkArea.Top + ScreenMargin;
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        var (left, top) = (Left, Top);
        DragMove();
        if (Left != left || Top != top)
            AppServices.Current.SaveOverlayPosition(Left, Top);
    }

    private void OnOpen(object sender, RoutedEventArgs e) => _open();

    private void OnClickThrough(object sender, RoutedEventArgs e) => AppServices.Current.UpdateOverlay(o => o.ClickThrough = true);

    private void OnHide(object sender, RoutedEventArgs e) => AppServices.Current.UpdateOverlay(o => o.Enabled = false);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        SetStyles();
    }

    private void SetStyles()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;
        var style = GetWindowLongPtrW(handle, ExStyle).ToInt64() | ToolWindow | NoActivateStyle;
        style = AppServices.Current.Settings.Overlay.ClickThrough ? style | TransparentStyle : style & ~TransparentStyle;
        SetWindowLongPtrW(handle, ExStyle, new IntPtr(style));
    }

    private const int ExStyle = -20;
    private const long TransparentStyle = 0x20, ToolWindow = 0x80, NoActivateStyle = 0x08000000;
    private const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10;
    private static readonly IntPtr TopmostHandle = new(-1);

    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
