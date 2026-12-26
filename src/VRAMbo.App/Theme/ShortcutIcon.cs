using System.IO;
using System.Windows;
using System.Windows.Threading;
using VRAMbo.Core;
using VRAMbo.Core.Platform;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Theme;

/// <summary>Keeps the icon of the app's shortcuts, and with it a pinned taskbar button, the same as the one chosen in Settings.</summary>
public static class ShortcutIcon
{
    private static (AppIconKind, AppIconTone)? _shown;
    private static FileSystemWatcher? _pins;

    public static void Follow(Action<Exception> log)
    {
        // Test and demo data must not change the shortcuts of the real app.
        if (VRAMboPaths.OtherDir != null)
            return;
        void Later() => Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Update(log));
        Appearance.Changed += Later;
        Later();
        WatchPins(log);
    }

    /// <summary>Pinning the app makes a new shortcut, with the icon of the exe.</summary>
    private static void WatchPins(Action<Exception> log)
    {
        if (!Directory.Exists(Shortcuts.TaskbarFolder))
            return;
        // Windows writes the shortcut in several steps, so wait until it is done.
        var settled = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        settled.Tick += (_, _) =>
        {
            settled.Stop();
            _shown = null;
            Update(log);
        };
        void Wait(object sender, FileSystemEventArgs e) => settled.Dispatcher.BeginInvoke(() =>
        {
            settled.Stop();
            settled.Start();
        });
        try
        {
            _pins = new FileSystemWatcher(Shortcuts.TaskbarFolder, "*.lnk");
            _pins.Created += Wait;
            _pins.Changed += Wait;
            _pins.Renamed += Wait;
            _pins.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            log(ex); // A new pin then gets its icon at the next start.
        }
    }

    private static void Update(Action<Exception> log)
    {
        var (kind, tone) = (Appearance.Settings.Icon, Appearance.Settings.IconTone);
        if (_shown == (kind, tone) || Environment.ProcessPath is not { } exe)
            return;
        _shown = (kind, tone);
        try
        {
            var folder = Path.Combine(VRAMboPaths.DataDir, "icons");
            // The thermometer is the icon in the exe. A file for each of the others, because Windows remembers icons by file name.
            string? icon = null;
            if (kind != AppIconKind.Thermometer)
            {
                icon = Path.Combine(folder, $"{kind}-{tone}.ico");
                var bytes = AppIcon.File(kind, tone);
                if (!File.Exists(icon) || !File.ReadAllBytes(icon).AsSpan().SequenceEqual(bytes))
                {
                    Directory.CreateDirectory(folder);
                    File.WriteAllBytes(icon, bytes);
                }
            }
            if (Shortcuts.SetIcon(Shortcuts.Folders(), exe, icon, folder) > 0)
                Shortcuts.RedrawIcons();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log(ex);
        }
    }
}
