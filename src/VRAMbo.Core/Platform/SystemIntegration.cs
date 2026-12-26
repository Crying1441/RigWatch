using System.Diagnostics;
using Microsoft.Win32;

namespace VRAMbo.Core.Platform;

public static class SystemIntegration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "VRAMbo";

    /// <summary>Opens File Explorer with this file or folder selected. Returns false if it doesn't exist any more.</summary>
    public static bool ShowInExplorer(string path)
    {
        path = Path.GetFullPath(path);
        if (!Path.Exists(path))
            return false;
        // The full path: with just a name, Windows would first look for it next to VRAMbo.exe.
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer, $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose();
        return true;
    }

    public static bool GetStartWithWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is string;
    }

    public static void SetStartWithWindows(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled && Environment.ProcessPath is { } exe)
            key.SetValue(RunValue, $"\"{exe}\" --minimized");
        else
            key.DeleteValue(RunValue, throwOnMissingValue: false);
    }
}
