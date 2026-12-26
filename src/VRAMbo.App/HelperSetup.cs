using System.IO;
using System.Windows;
using System.Windows.Controls;
using VRAMbo.Core.Platform;

namespace VRAMbo.App;

/// <summary>Asks before setting up or removing the sensor helper, for every page that offers it.</summary>
internal static class HelperSetup
{
    private const string Resource = "SensorHelper.exe";

    /// <summary>False in a build made without the C++ tools the helper needs.</summary>
    public static bool IsIncluded => typeof(HelperSetup).Assembly.GetManifestResourceInfo(Resource) != null;

    /// <summary>Returns true if the helper is installed afterwards.</summary>
    public static async Task<bool> InstallAsync()
    {
        if (!IsIncluded)
        {
            await ShowAsync("Sensor helper not included", "This copy of VRAMbo was built without the sensor helper. The exe on the releases page has it.");
            return false;
        }
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Set up the sensor helper",
            Content = Text("Windows only lets programs with admin rights read these sensors. VRAMbo leaves that to a small helper, so it doesn't need those rights "
                           + "itself. The helper is installed in Program Files as a Windows service, only runs while VRAMbo uses it, and can be removed in Settings.\n\n"
                           + "Windows will ask for permission once."),
            PrimaryButtonText = "Set it up",
            CloseButtonText = "Not now",
        };
        return await box.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary && await RunAsync(SensorHelper.InstallAsync);
    }

    /// <summary>Returns true if the helper is gone afterwards.</summary>
    public static async Task<bool> RemoveAsync()
    {
        if (IsIncluded)
            return await RunAsync(SensorHelper.RemoveAsync);
        await ShowAsync("Sensor helper not included", "This copy of VRAMbo can't remove the helper. The README has the commands for it.");
        return false;
    }

    private static async Task<bool> RunAsync(Func<Stream, Task<string?>> action)
    {
        await using var helper = typeof(HelperSetup).Assembly.GetManifestResourceStream(Resource)!;
        if (await action(helper) is not { } error)
            return true;
        await ShowAsync("Sensor helper", error);
        return false;
    }

    private static Task ShowAsync(string title, string text) =>
        new Wpf.Ui.Controls.MessageBox { Title = title, Content = Text(text), CloseButtonText = "OK" }.ShowDialogAsync();

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
}
