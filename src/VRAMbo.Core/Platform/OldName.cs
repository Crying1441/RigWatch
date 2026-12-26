using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace VRAMbo.Core.Platform;

/// <summary>Up to version 2.7 the app was called RigWatch. Brings the history, settings and autostart from then along.</summary>
public static class OldName
{
    private const string Name = "RigWatch", Database = "rigwatch.db", RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Whether <paramref name="local"/> (%LOCALAPPDATA%) has a history from RigWatch and none from VRAMbo.</summary>
    public static bool HasData(string local) =>
        File.Exists(Path.Combine(local, Name, Database)) && !File.Exists(Path.Combine(local, VRAMboPaths.Folder, VRAMboPaths.Database));

    /// <summary>RigWatch keeps its history open, so it has to be closed first.</summary>
    public static bool IsRunning()
    {
        try
        {
            if (!Mutex.TryOpenExisting(@"Local\RigWatch.SingleInstance", out var mutex))
                return false;
            mutex.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // Running as administrator.
        }
    }

    /// <summary>
    /// Moves the files to the new folder. The database goes last: until it has moved, <see cref="HasData"/> stays true, so
    /// a move that was cut short continues at the next start. Throws when a file can't be moved, with nothing lost.
    /// </summary>
    public static void MoveData(string local)
    {
        var (from, to) = (Path.Combine(local, Name), Path.Combine(local, VRAMboPaths.Folder));
        MergeChanges(Path.Combine(from, Database));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from).OrderBy(f => Path.GetFileName(f).Equals(Database, StringComparison.OrdinalIgnoreCase)))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith(Name, StringComparison.OrdinalIgnoreCase))
                name = Path.GetFileNameWithoutExtension(VRAMboPaths.Database) + name[Name.Length..];
            File.Move(file, Path.Combine(to, name), overwrite: true);
        }
        if (!Directory.EnumerateFileSystemEntries(from).Any())
            Directory.Delete(from);
    }

    /// <summary>
    /// SQLite keeps the latest changes in a second file. With those merged in, the history is a single file, which moves
    /// completely or not at all.
    /// </summary>
    private static void MergeChanges(string database)
    {
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            cmd.ExecuteNonQuery();
        }
        if (new FileInfo(database + "-wal") is { Exists: true, Length: > 0 })
            throw new IOException("Another program is using the history.");
    }

    /// <summary>"Start when I sign in" would otherwise keep starting RigWatch.</summary>
    public static void MoveAutostart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue(Name) == null)
            return;
        SystemIntegration.SetStartWithWindows(true);
        key.DeleteValue(Name, throwOnMissingValue: false);
    }
}
