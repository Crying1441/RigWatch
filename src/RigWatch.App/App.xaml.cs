using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using RigWatch.Core;
using RigWatch.Core.Model;
using RigWatch.Core.Platform;
using RigWatch.Core.Settings;
using RigWatch.Core.Storage;

namespace RigWatch.App;

public partial class App : Application
{
    // One instance per data folder, so demo or test data can run next to the real app.
    private static readonly string InstanceSuffix =
        Environment.GetEnvironmentVariable("RIGWATCH_DATA_DIR") is { Length: > 0 } dir
            ? "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dir.ToLowerInvariant())))[..12]
            : "";
    private static readonly string MutexName = "Local\\RigWatch.SingleInstance" + InstanceSuffix;
    private static readonly string ShowEventName = "Local\\RigWatch.Show" + InstanceSuffix;

    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showSignal;
    private MonitorService? _monitor;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private OverlayWindow? _overlay;
    private volatile bool _exiting;

    private static string LogPath => Path.Combine(Path.GetDirectoryName(SettingsStore.DefaultPath)!, "rigwatch.log");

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

        var settings = SettingsStore.Load();
        ApplyRenderMode(settings);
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
            _monitor = new MonitorService(settings, new RigWatchDb(RigWatchDb.DefaultPath), cpuActive);
        }
        catch (Exception ex)
        {
            Log(ex);
            MessageBox.Show($"RigWatch could not start:\n\n{ex.Message}\n\nDetails were written to {LogPath}.", "RigWatch",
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
            var level = _monitor.Alerts.ActiveLevels().Values.Cast<Severity?>().DefaultIfEmpty(null).Max();
            _tray.Update(sample, level, _monitor.Sampler.IsPaused);
        };
        services.EventRaised += ev =>
        {
            if (services.Settings.ToastNotifications && ev.Severity >= Severity.Warning)
                _tray.Notify(ev);
        };
        services.NavigateToHistory += (_, _, _) => ShowMain();
        services.NavigateToSession += _ => ShowMain();

        var captureDir = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();
        if (captureDir != null)
        {
            // Render pages off-screen for automated UI checks without stealing focus.
            var window = EnsureWindow();
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000;
            window.Top = 0;
            window.ShowActivated = false;
            window.Show();
        }
        else if (!args.Contains("--minimized") && !settings.StartMinimized)
        {
            EnsureWindow().Show();
        }

        // Not during a capture run, which must stay off the screen.
        if (captureDir == null)
        {
            services.SettingsChanged += ApplyOverlay;
            ApplyOverlay();
        }
        services.SettingsChanged += () => ApplyRenderMode(services.Settings);

        _monitor.Start();
        StartShowListener();
        StartTrimTimer();
        if (captureDir != null)
            _ = CaptureAsync(captureDir);
    }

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

    private async Task CaptureAsync(string dir)
    {
        void Insights(string tab)
        {
            _window!.Navigate("insights");
            _window.CapturePage<Views.InsightsPage>().ShowTab(tab);
        }
        void Settings(Action<Views.SettingsPage> show) => show(_window!.CapturePage<Views.SettingsPage>());
        Directory.CreateDirectory(dir);
        var now = TimeUtil.NowMs();
        var steps = new (string Name, Action Go)[]
        {
            ("dashboard", () => _window!.Navigate("dashboard")),
            ("dashboard-expanded", () =>
            {
                if (_window!.CapturePage<Views.DashboardPage>().DataContext is ViewModels.DashboardViewModel vm
                    && vm.Cards.FirstOrDefault(c => c.Key == SensorKeys.GpuVramUsed) is { } card)
                    card.IsExpanded = true;
            }),
            ("models", () => _window!.Navigate("models")),
            ("history-24h", () => _window!.Navigate("history")),
            ("history-30d", () => _window!.CapturePage<Views.HistoryPage>().Chart.SetPreset(TimeSpan.FromDays(30))),
            ("history-1y", () => _window!.CapturePage<Views.HistoryPage>().Chart.SetPreset(null)),
            ("history-zoom-spike", () => _window!.CapturePage<Views.HistoryPage>().ShowRange(SensorKeys.GpuTempMemory,
                now - 20L * 86_400_000 - 6 * 3_600_000, now - 20L * 86_400_000 + 6 * 3_600_000)),
            ("sessions", () =>
            {
                _window!.Navigate("sessions");
                var last = _monitor!.Db.QuerySessions(now - 7L * 86_400_000, now).Where(s => s.EndMs != null).MaxBy(s => s.StartMs);
                if (last != null)
                    _window.CapturePage<Views.SessionsPage>().Select(last.Id);
            }),
            ("insights-speed", () => Insights("speed")),
            ("insights-calendar", () => Insights("calendar")),
            ("insights-efficiency", () => Insights("efficiency")),
            ("insights-vram", () => Insights("vram")),
            ("insights-heat", () => Insights("heat")),
            ("events", () => _window!.Navigate("events")),
            ("settings", () => _window!.Navigate("settings")),
            ("settings-alerts", () => Settings(p => p.ShowCard(p.AlertsCard, p.RulesTab))),
            ("settings-phone", () => Settings(p => p.ShowCard(p.AlertsCard, p.PhoneTab))),
            ("settings-discord", () => Settings(p => p.ShowCard(p.AlertsCard, p.DiscordTab))),
            ("settings-overlay", () => Settings(p => p.ShowCard(p.OverlayCard))),
            ("settings-llm", () => Settings(p => p.ShowCard(p.LlmCard))),
            ("settings-power", () => Settings(p => p.ShowCard(p.PowerCard))),
        };
        try
        {
            await Task.Delay(5000);
            // "--pages models,sessions" limits the run; pages that build on an earlier one need that one listed too.
            var only = Environment.GetCommandLineArgs().SkipWhile(a => a != "--pages").Skip(1).FirstOrDefault()?.Split(',');
            foreach (var (name, go) in steps.Where(s => only == null || only.Contains(s.Name)))
            {
                go();
                await Task.Delay(3000);
                _window!.SaveSnapshot(Path.Combine(dir, name + ".png"));
            }
            if (only == null || only.Contains("overlay"))
            {
                var overlay = new OverlayWindow(() => { });
                overlay.Show();
                overlay.Left = -20000;
                await Task.Delay(1500);
                RigWatch.App.MainWindow.SaveSnapshot(overlay, Path.Combine(dir, "overlay.png"));
                overlay.Close();
            }
            // For tools\measure-memory.ps1: "--hold 60" keeps running that long, "--hide" with the window closed to the tray.
            if (Environment.GetCommandLineArgs() is var all && Array.IndexOf(all, "--hold") is > 0 and var at && double.TryParse(all.ElementAtOrDefault(at + 1), out var seconds))
            {
                if (all.Contains("--hide"))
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

    /// <summary>Windows, tooltips and context menus are separate visual roots, so each needs the app font as its default.</summary>
    private void ApplyDefaultFont()
    {
        var font = (System.Windows.Media.FontFamily)Resources["RwFont"];
        foreach (var type in new[] { typeof(Window), typeof(System.Windows.Controls.ToolTip), typeof(System.Windows.Controls.ContextMenu) })
            System.Windows.Controls.Control.FontFamilyProperty.OverrideMetadata(type, new FrameworkPropertyMetadata(font));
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
        }) { IsBackground = true, Name = "RigWatch show listener" };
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
