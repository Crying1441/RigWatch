namespace VRAMbo.Core;

public static class VRAMboPaths
{
    public const string Folder = "VRAMbo", Database = "vrambo.db";

    public static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>VRAMBO_DATA_DIR, which test and demo data use. Null normally.</summary>
    public static string? OtherDir => Environment.GetEnvironmentVariable("VRAMBO_DATA_DIR") is { Length: > 0 } dir ? dir : null;

    /// <summary>%LOCALAPPDATA%\VRAMbo, unless there is an <see cref="OtherDir"/>.</summary>
    public static string DataDir => OtherDir ?? Path.Combine(LocalAppData, Folder);
}
