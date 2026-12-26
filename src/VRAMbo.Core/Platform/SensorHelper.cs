using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;
using VRAMbo.Core.Sensors;

namespace VRAMbo.Core.Platform;

public enum SensorHelperState
{
    NotInstalled,
    Installed,
    /// <summary>Works, but this VRAMbo comes with a different version.</summary>
    Outdated,
}

/// <summary>
/// Sets up the sensor helper in Program Files, with one admin prompt from Windows. VRAMbo itself never needs admin
/// rights: the helper is the only part that has them, and only administrators can change its file.
/// </summary>
public static class SensorHelper
{
    public static SensorHelperState State
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{HelperProtocol.ServiceName}");
            if (key == null || !File.Exists(HelperProtocol.InstalledExe))
                return SensorHelperState.NotInstalled;
            return StateFor(FileVersionInfo.GetVersionInfo(HelperProtocol.InstalledExe).FileVersion);
        }
    }

    internal static SensorHelperState StateFor(string? installedVersion) =>
        Version.TryParse(installedVersion, out var v) && v.ToString(3) == HelperProtocol.HelperVersion ? SensorHelperState.Installed : SensorHelperState.Outdated;

    /// <param name="helper">The helper's exe as it comes with VRAMbo.</param>
    /// <returns>Null when it worked, or what went wrong.</returns>
    public static Task<string?> InstallAsync(Stream helper) => RunElevatedAsync(helper, "--install");

    /// <inheritdoc cref="InstallAsync"/>
    public static Task<string?> RemoveAsync(Stream helper) => RunElevatedAsync(helper, "--uninstall");

    private static async Task<string?> RunElevatedAsync(Stream helper, string argument)
    {
        var folder = Directory.CreateTempSubdirectory("vrambo-helper-").FullName;
        var exe = Path.Combine(folder, HelperProtocol.ExeName);
        try
        {
            using var expected = new MemoryStream();
            await helper.CopyToAsync(expected).ConfigureAwait(false);
            await File.WriteAllBytesAsync(exe, expected.ToArray()).ConfigureAwait(false);
            // While this is open nobody can change, rename or replace the file, so what was checked is what gets admin rights.
            using var held = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
            var written = new byte[held.Length];
            await held.ReadExactlyAsync(written).ConfigureAwait(false);
            if (!written.AsSpan().SequenceEqual(expected.GetBuffer().AsSpan(0, (int)expected.Length)))
                return "The helper's file was changed by another program.";
            using var process = Process.Start(new ProcessStartInfo(exe, argument)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Environment.SystemDirectory,
            });
            if (process == null)
                return "Windows didn't start the helper's setup.";
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode == 0 ? null : $"The helper's setup failed: {new Win32Exception(process.ExitCode).Message}";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return "The admin prompt was declined.";
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left in the temp folder.
            }
        }
    }
}
