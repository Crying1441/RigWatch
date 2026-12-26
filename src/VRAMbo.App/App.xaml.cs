using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using VRAMbo.Core;
using VRAMbo.Core.Model;
using VRAMbo.Core.Platform;
using VRAMbo.Core.Settings;
using VRAMbo.Core.Storage;

namespace VRAMbo.App;

public partial class App : Application
{
    // One instance per data folder, so demo or test data can run next to the real app.
    private static readonly string InstanceSuffix =
        VRAMboPaths.OtherDir is { } dir
            ? "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dir.ToLowerInvariant())))[..12]
            : "";
    private static readonly string MutexName = "Local\\VRAMbo.SingleInstance" + InstanceSuffix;
    private static readonly string ShowEventName = "Local\\VRAMbo.Show" + InstanceSuffix;

    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showSignal;
    private MonitorService? _monitor;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private OverlayWindow? _overlay;
    private volatile bool _exiting;

    private static string LogPath => Path.Combine(Path.GetDirectoryName(SettingsStore.DefaultPath)!, "vrambo.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ApplyDefaultFont();
        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log(ev.ExceptionObject as Exception);

        var args = e.Args;
        var restarting = args.Contains("--restart");
        if (!AcquireSingleInstance(restarting ? TimeSpan.FromSeconds(20) : TimeSpan.Zero))
        {
            SignalExistingInstance();
            Shutdown();
            return;
        }

        if (!BringOldDataAlong())
        {
            Shutdown();
            return;
        }

        var demo = false;
        PrepareDemo(args, ref demo);
        var settings = SettingsStore.Load();
        ApplyRenderMode(settings);
        Theme.Appearance.Apply(settings.Appearance);
        var elevated = SystemIntegration.IsElevated();

        if (settings.CpuSensorsEnabled && !elevated && !args.Contains("--no-elevate"))
        {
            ReleaseSingleInstance();
            if (SystemIntegration.TryRelaunchElevated(string.Join(' ', args.Where(a => a != "--restart").Append("--restart"))))
            {
                Shutdown();
                return;
            }
            // UAC declined: continue without CPU sensors.
            AcquireSingleInstance(TimeSpan.FromSeconds(5));
        }

        var cpuActive = settings.CpuSensorsEnabled && elevated;
        try
        {
            _monitor = new MonitorService(settings, new VRAMboDb(VRAMboDb.DefaultPath), cpuActive);
        }
        catch (Exception ex)
        {
            Log(ex);
            MessageBox.Show($"VRAMbo could not start:\n\n{ex.Message}\n\nDetails were written to {LogPath}.", "VRAMbo",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var services = new AppServices(_monitor, settings, settings.CpuSensorsEnabled && !elevated);
        AppServices.Initialize(services);

        _tray = new TrayIcon(ShowMain, paused =>
        {
            _monitor.Sampler.IsPaused = paused;
            _overlay?.SetPaused(paused);
        }, shown => services.UpdateOverlay(o => o.Enabled = shown), through => services.UpdateOverlay(o => o.ClickThrough = through), ExitApp);
        services.Tick += sample =>
        {
            // A reading can still arrive while the app closes, when the icon is gone.
            if (_exiting)
                return;
            var level = _monitor.Alerts.ActiveLevels().Values.Cast<Severity?>().DefaultIfEmpty(null).Max();
            _tray.Update(sample, level, _monitor.Sampler.IsPaused);
        };
        services.EventRaised += ev =>
        {
            if (!_exiting && services.Settings.ToastNotifications && ev.Severity >= Severity.Warning)
                _tray.Notify(ev);
        };
        services.NavigateToHistory += (_, _, _) => ShowMain();
        services.NavigateToSession += _ => ShowMain();

        if (!demo)
        {
            if (!args.Contains("--minimized") && !settings.StartMinimized)
                EnsureWindow().Show();
            services.SettingsChanged += ApplyOverlay;
            ApplyOverlay();
        }
        services.SettingsChanged += () => ApplyRenderMode(services.Settings);

        _monitor.Start();
        StartShowListener();
        StartTrimTimer();
        RunDemo();
    }

    // Both are empty in a normal build. The Demo folder, which makes the screenshots, the video and the memory
    // measurements, is only compiled with -p:Demo=true.
    partial void PrepareDemo(string[] args, ref bool demo);
    partial void RunDemo();

    /// <summary>The window (and its pages) is only built when first opened, so a tray-only session stays small.</summary>
    private MainWindow EnsureWindow()
    {
        if (_window != null)
            return _window;
        _window = new MainWindow();
        MainWindow = _window;
        _window.IsVisibleChanged += (_, _) =>
        {
            if (!_window.IsVisible)
                _ = TrimSoonAsync();
        };
        return _window;
    }

    private void ApplyOverlay()
    {
        var s = AppServices.Current.Settings.Overlay;
        _tray?.ShowOverlayState(s.Enabled, s.ClickThrough);
        if (!s.Enabled)
        {
            _overlay?.Close();
            _overlay = null;
            return;
        }
        if (_overlay != null)
        {
            _overlay.Apply();
            return;
        }
        _overlay = new OverlayWindow(ShowMain);
        _overlay.SetPaused(_monitor?.Sampler.IsPaused == true);
        _overlay.Show();
    }

    private static void ApplyRenderMode(AppSettings settings) =>
        System.Windows.Media.RenderOptions.ProcessRenderMode = settings.DrawWithGpu
            ? System.Windows.Interop.RenderMode.Default
            : System.Windows.Interop.RenderMode.SoftwareOnly;

    private void StartTrimTimer()
    {
        // .NET only cleans up after some 40 MB of leftovers, and doesn't count the chart images that hang on to them.
        // Looking at just the recent ones takes a millisecond or two.
        var tidy = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(20) };
        tidy.Tick += (_, _) => GC.Collect(1);
        tidy.Start();

        _ = TrimSoonAsync();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        timer.Tick += (_, _) =>
        {
            if (_window is not { IsVisible: true })
                TrimMemory();
        };
        timer.Start();
    }

    private async Task TrimSoonAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(15));
        if (_window is not { IsVisible: true } && !_exiting)
            TrimMemory();
    }

    /// <summary>Returns memory the tray-only app is not using to Windows (it pages back in when the window opens).</summary>
    private static void TrimMemory()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, -1, -1);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);

    /// <summary>Windows, tooltips and context menus are separate visual roots, so each needs the app font as its default.</summary>
    private void ApplyDefaultFont()
    {
        var font = (System.Windows.Media.FontFamily)Resources["RwFont"];
        foreach (var type in new[] { typeof(Window), typeof(System.Windows.Controls.ToolTip), typeof(System.Windows.Controls.ContextMenu) })
            System.Windows.Controls.Control.FontFamilyProperty.OverrideMetadata(type, new FrameworkPropertyMetadata(font));
    }

    /// <summary>Moves the data over from when the app was called RigWatch. False to not start, because it couldn't yet.</summary>
    private static bool BringOldDataAlong()
    {
        try
        {
            if (VRAMboPaths.OtherDir != null || !OldName.HasData(VRAMboPaths.LocalAppData))
                return true;
            while (OldName.IsRunning())
            {
                if (MessageBox.Show("RigWatch is now called VRAMbo.\n\nTo bring your history and settings along, quit RigWatch from its icon in the tray, then click OK.",
                        "VRAMbo", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
                    return false;
            }
            OldName.MoveData(VRAMboPaths.LocalAppData);
            OldName.MoveAutostart();
            return true;
        }
        catch (Exception ex)
        {
            // Not starting is the safe choice: a new, empty history would hide the old one for good.
            MessageBox.Show($"VRAMbo could not bring your history along from RigWatch:\n\n{ex.Message}\n\nNothing was deleted. Close RigWatch and start VRAMbo again.",
                "VRAMbo", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private bool AcquireSingleInstance(TimeSpan wait)
    {
        _mutex ??= new Mutex(false, MutexName);
        try
        {
            _ownsMutex = _mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            _ownsMutex = true;
        }
        return _ownsMutex;
    }

    private void ReleaseSingleInstance()
    {
        if (_ownsMutex)
        {
            _mutex?.ReleaseMutex();
            _ownsMutex = false;
        }
    }

    private static void SignalExistingInstance()
    {
        if (EventWaitHandle.TryOpenExisting(ShowEventName, out var handle))
        {
            handle.Set();
            handle.Dispose();
        }
    }

    private void StartShowListener()
    {
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var thread = new Thread(() =>
        {
            while (!_exiting)
            {
                if (_showSignal.WaitOne(1000) && !_exiting)
                    Dispatcher.BeginInvoke(ShowMain);
            }
        }) { IsBackground = true, Name = "VRAMbo show listener" };
        thread.Start();
    }

    public void ShowMain()
    {
        if (_exiting)
            return;
        var window = EnsureWindow();
        if (!window.IsVisible)
            window.Show();
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    public void ExitApp()
    {
        if (_exiting)
            return;
        _exiting = true;
        if (_window != null)
            _window.AllowClose = true;
        foreach (Window w in Windows)
            w.Close();
        try
        {
            _monitor?.Dispose();
        }
        catch (Exception ex)
        {
            Log(ex);
        }
        _tray?.Dispose();
        ReleaseSingleInstance();
        Shutdown();
    }

    /// <summary>Relaunches as administrator (UAC prompt) so CPU and board sensors can be read.</summary>
    public void RestartElevated()
    {
        if (SystemIntegration.TryRelaunchElevated("--restart"))
            ExitApp();
    }

    public void Restart()
    {
        if (Environment.ProcessPath is not { } exe)
            return;
        Process.Start(new ProcessStartInfo(exe, "--restart --no-elevate") { UseShellExecute = false });
        ExitApp();
    }

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log(e.Exception);
        e.Handled = true;
    }

    private static void Log(Exception? ex)
    {
        if (ex == null)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch
        {
            // Logging must never take the app down.
        }
    }
}
