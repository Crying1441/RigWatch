using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;

namespace VRAMbo.Core.Platform;

public static class SystemIntegration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "VRAMbo";

    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Starts a new elevated copy of this exe. Returns false if the user declined the UAC prompt.</summary>
    public static bool TryRelaunchElevated(string arguments)
    {
        var exe = Environment.ProcessPath;
        if (exe == null)
            return false;
        try
        {
            Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return false;
        }
    }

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

    public static bool IsPawnIoInstalled()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
        return key != null;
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
