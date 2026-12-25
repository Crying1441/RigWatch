namespace RigWatch.Core;

public static class RigWatchPaths
{
    /// <summary>%LOCALAPPDATA%\RigWatch, or RIGWATCH_DATA_DIR when set (used for test and demo data).</summary>
    public static string DataDir =>
        Environment.GetEnvironmentVariable("RIGWATCH_DATA_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RigWatch");
}
