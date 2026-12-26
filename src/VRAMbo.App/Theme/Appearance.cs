using System.Reflection;
using System.Windows;
using System.Windows.Media;
using VRAMbo.Core.Settings;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace VRAMbo.App.Theme;

/// <summary>Puts the chosen look into the app's resources and tells everything that draws by itself.</summary>
public static class Appearance
{
    private static readonly PropertyInfo[] Brushes = typeof(Look).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.PropertyType == typeof(Color)).ToArray();

    private static ResourceDictionary? _colors;

    public static Look Look { get; private set; } = Look.Default;

    public static AppearanceSettings Settings { get; private set; } = new();

    /// <summary>Goes up when the colors change, so that something shown again later knows whether to redraw.</summary>
    public static int Version { get; private set; }

    /// <summary>Anything about the look changed: colors, icon, menu, background or layout.</summary>
    public static event Action? Changed;

    public static void Apply(AppearanceSettings settings)
    {
        Settings = settings;
        var look = Look.Of(settings.Theme);
        if (_colors == null || look != Look)
            Use(look);
        Changed?.Invoke();
    }

    private static void Use(Look look)
    {
        Look = look;
        Version++;
        var resources = Application.Current.Resources;

        // One dictionary put in place of another: setting the brushes one by one would go through every window each time.
        var colors = new ResourceDictionary { ["RwDisplayFont"] = new FontFamily(look.DisplayFont) };
        foreach (var color in Brushes)
            colors[$"Rw{color.Name}Brush"] = Palette.Brush((Color)color.GetValue(look)!);

        // Buttons, lists and switches come from a library with a dark and a light set of its own. It copies the accent color
        // when the set is loaded, so the accent goes first and the set is loaded again after it.
        if (_colors != null || look != Look.Default)
        {
            if (look == Look.Default)
                ApplicationAccentColorManager.ApplySystemAccent();
            else
                ApplicationAccentColorManager.Apply(look.Accent, look.Accent, look.Accent, look.Accent);
            var library = resources.MergedDictionaries.OfType<ThemesDictionary>().First();
            resources.MergedDictionaries[resources.MergedDictionaries.IndexOf(library)] =
                new ThemesDictionary { Theme = look.IsLight ? ApplicationTheme.Light : ApplicationTheme.Dark };
        }

        if (_colors != null)
            resources.MergedDictionaries[resources.MergedDictionaries.IndexOf(_colors)] = colors;
        else
            resources.MergedDictionaries.Add(colors);
        _colors = colors;
    }
}
