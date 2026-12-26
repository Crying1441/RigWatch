using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VRAMbo.App.Theme;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Controls;

/// <summary>A color wheel, a brightness bar and a box for the color code, all showing the same color.</summary>
public partial class ColorPicker : UserControl
{
    private bool _filling;

    /// <summary>
    /// Backgrounds are nearly black, and on the wheel every color would stay nearly black too. So the first pick is made
    /// bright enough to be seen, until the user has a say in the brightness.
    /// </summary>
    private bool _brightnessIsMeant;

    public ColorPicker()
    {
        InitializeComponent();
        Wheel.Picked += () =>
        {
            var brightness = _brightnessIsMeant ? Bar.Value : Math.Max(Bar.Value, 0.8);
            _brightnessIsMeant = true;
            Use(brightness);
        };
        Bar.Picked += () =>
        {
            _brightnessIsMeant = true;
            Use(Bar.Value);
        };
    }

    public event Action<Rgb>? Picked;
    public event Action? Reset;

    public void Show(string name, string about, Color color, bool isOwn)
    {
        (Heading.Text, About.Text, _brightnessIsMeant, ResetButton.IsEnabled) = (name, about, false, isOwn);
        Fill(new Rgb(color.R, color.G, color.B), code: true);
    }

    private void Use(double brightness)
    {
        var color = Rgb.FromHsv(Wheel.Hue, Wheel.Saturation, brightness);
        ShowParts(color, Wheel.Hue, Wheel.Saturation, brightness, code: true);
        Tell(color);
    }

    private void Fill(Rgb color, bool code)
    {
        var (hue, saturation, brightness) = color.ToHsv();
        ShowParts(color, hue, saturation, brightness, code);
    }

    private void ShowParts(Rgb color, double hue, double saturation, double brightness, bool code)
    {
        Wheel.Show(hue, saturation);
        var full = Rgb.FromHsv(hue, saturation, 1);
        Bar.Show(Color.FromRgb(full.R, full.G, full.B), brightness);
        Sample.Background = Palette.Brush(Color.FromRgb(color.R, color.G, color.B));
        if (!code)
            return;
        _filling = true;
        Code.Text = color.ToString();
        _filling = false;
    }

    private void Tell(Rgb color)
    {
        ResetButton.IsEnabled = true;
        Picked?.Invoke(color);
    }

    private void OnCodeTyped(object sender, TextChangedEventArgs e)
    {
        // Three digits are a color too, but here they are most likely half of six.
        if (_filling || Code.Text.Trim().TrimStart('#').Length != 6 || !Rgb.TryParse(Code.Text, out var color))
            return;
        _brightnessIsMeant = true;
        Fill(color, code: false);
        Tell(color);
    }

    private void OnReset(object sender, RoutedEventArgs e) => Reset?.Invoke();
}
