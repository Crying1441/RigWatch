using System.Runtime.InteropServices;
using System.Text;

namespace VRAMbo.Core.Platform;

/// <summary>
/// The icon of the shortcuts to the app. The taskbar button of a pinned app shows the icon of its shortcut and not the one
/// of the window, so the icon chosen in Settings has to go there too.
/// </summary>
public static class Shortcuts
{
    /// <summary>Windows puts a shortcut here for everything that is pinned to the taskbar.</summary>
    public static string TaskbarFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

    /// <summary>Where shortcuts of this user can be: pinned to the taskbar, in the Start menu and on the desktop.</summary>
    public static IEnumerable<string> Folders()
    {
        yield return TaskbarFolder;
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    }

    /// <summary>
    /// Gives every shortcut to <paramref name="exe"/> in these folders this icon, or the one of the exe itself for null.
    /// Leaves shortcuts alone that got an icon from somewhere outside <paramref name="ownIcons"/>, because the user chose it.
    /// Returns how many changed.
    /// </summary>
    public static int SetIcon(IEnumerable<string> folders, string exe, string? icon, string ownIcons)
    {
        var changed = 0;
        foreach (var file in folders.Where(Directory.Exists).SelectMany(f => Directory.EnumerateFiles(f, "*.lnk")))
        {
            try
            {
                if (!SetIcon(file, exe, icon ?? exe, ownIcons))
                    continue;
                changed++;
                Notify(file);
            }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException)
            {
                // A shortcut that can't be read or changed keeps the icon it has.
            }
        }
        return changed;
    }

    private static bool SetIcon(string file, string exe, string icon, string ownIcons)
    {
        var link = (IShellLink)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(file, 2); // STGM_READWRITE
            var text = new StringBuilder(1024);
            link.GetPath(text, text.Capacity, IntPtr.Zero, 0);
            if (!Same(text.ToString(), exe))
                return false;

            text.Clear();
            link.GetIconLocation(text, text.Capacity, out var index);
            var now = text.Length == 0 ? exe : Environment.ExpandEnvironmentVariables(text.ToString());
            if (Same(now, icon) && index == 0)
                return false;
            if (!Same(now, exe) && !Same(Path.GetDirectoryName(now) ?? "", ownIcons))
                return false;

            link.SetIconLocation(icon, 0);
            ((IPersistFile)link).Save(file, true);
            return true;
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Makes Explorer draw the shortcut again right away.</summary>
    private static void Notify(string file)
    {
        const int updateItem = 0x2000, path = 0x0005;
        SHChangeNotify(updateItem, path, file, IntPtr.Zero);
    }

    /// <summary>
    /// Makes Windows draw all its icons again. The taskbar doesn't notice that one shortcut changed, and this briefly
    /// redraws the desktop too, so only for after a change.
    /// </summary>
    public static void RedrawIcons()
    {
        const int associationsChanged = 0x08000000;
        SHChangeNotify(associationsChanged, 0, null, IntPtr.Zero);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int what, uint flags, [MarshalAs(UnmanagedType.LPWStr)] string? item, IntPtr other);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    // Every method up to the last one used has to be here, in this order.
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr findData, uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder folder, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
    }

    /// <summary>For the tests.</summary>
    internal static void Create(string file, string exe, string? icon = null)
    {
        var link = (IShellLink)new ShellLink();
        link.SetPath(exe);
        link.SetArguments("--minimized");
        if (icon != null)
            link.SetIconLocation(icon, 0);
        ((IPersistFile)link).Save(file, true);
        Marshal.FinalReleaseComObject(link);
    }

    /// <summary>For the tests.</summary>
    internal static (string Icon, string Arguments) Read(string file)
    {
        var link = (IShellLink)new ShellLink();
        ((IPersistFile)link).Load(file, 0);
        var (icon, arguments) = (new StringBuilder(1024), new StringBuilder(1024));
        link.GetIconLocation(icon, icon.Capacity, out _);
        link.GetArguments(arguments, arguments.Capacity);
        Marshal.FinalReleaseComObject(link);
        return (icon.ToString(), arguments.ToString());
    }
}
