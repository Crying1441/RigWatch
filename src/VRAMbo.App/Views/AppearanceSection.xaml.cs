using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using VRAMbo.App.Controls;
using VRAMbo.App.Theme;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Views;

/// <summary>Everything about how the app looks. It doesn't wait for the page's Save button, so that a choice can be seen.</summary>
public partial class AppearanceSection : UserControl
{
    /// <summary>Each choice with the question whether it is the current one.</summary>
    private readonly List<(ToggleButton Button, Func<AppearanceSettings, bool> IsChosen)> _choices = new();

    private static readonly (ColorPart Part, string Name, string About)[] PartNames =
    {
        (ColorPart.Background, "Background", "The window behind everything."),
        (ColorPart.Cards, "Cards", "The panels, with their lines and tooltips."),
        (ColorPart.Text, "Text", "Titles and numbers. Smaller text gets a softer shade of it."),
        (ColorPart.Accent, "Accent", "Buttons, switches and what is selected."),
        (ColorPart.Models, "Models", "Memory that models use, and LLM sessions."),
        (ColorPart.OtherPrograms, "Other programs", "Memory that everything else uses."),
        (ColorPart.Temperatures, "Temperature graphs", "Every temperature shown on its own."),
        (ColorPart.Power, "Power and fan graphs", "Power, fans and clock speeds."),
        (ColorPart.Load, "Load and memory graphs", "Load, memory and token speed."),
        (ColorPart.Normal, "All normal", "The dot that says all is well."),
        (ColorPart.Warning, "Getting hot", "Warnings."),
        (ColorPart.Critical, "Too hot", "Critical alerts."),
    };

    private readonly Dictionary<ColorPart, (RadioButton Button, Border Swatch)> _parts = new();
    private readonly DispatcherTimer _dragging = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
    private ColorPart _part;
    private Rgb? _picked;

    public AppearanceSection()
    {
        InitializeComponent();
        foreach (var look in Look.All)
        {
            var preset = AppearanceSettings.Preset(look.Theme);
            Add(Presets, "RwTile", Tile(new LookPreview(preset), look.Name), look.Name, a => a.Use(preset), a => a.Matches(preset));
            Add(Themes, "RwTile", Row(Swatch(look), look.Name), look.Name, a => a.ChooseTheme(look.Theme), a => a.Theme == look.Theme && a.Colors.Count == 0);
        }
        foreach (var kind in Enum.GetValues<AppIconKind>())
            Add(Icons, "RwTile", Tile(new Image { Width = 44, Height = 44, Margin = new Thickness(20, 2, 20, 0) }, AppIcon.Name(kind)), AppIcon.Name(kind), a => a.Icon = kind, a => a.Icon == kind, kind);
        foreach (var tone in Enum.GetValues<AppIconTone>())
            Add(Tones, "RwTile", Row(new Image { Width = 24, Height = 24 }, tone.ToString()), $"{tone} icon", a => a.IconTone = tone, a => a.IconTone == tone, tone);

        Segment(Menus, "Full", a => a.ChooseMenu(MenuStyle.Full), a => a.Menu == MenuStyle.Full);
        Segment(Menus, "Icons only", a => a.ChooseMenu(MenuStyle.Slim), a => a.Menu == MenuStyle.Slim);
        Segment(Menus, "Tabs on top", a => a.ChooseMenu(MenuStyle.Top), a => a.Menu == MenuStyle.Top);
        Segment(Menus, "Hidden", a => a.ChooseMenu(MenuStyle.Hidden), a => a.Menu == MenuStyle.Hidden);
        Segment(Dashboards, "Graphics memory on top", a => a.Dashboard = DashboardLayout.MemoryFirst, a => a.Dashboard == DashboardLayout.MemoryFirst);
        Segment(Dashboards, "Separate cards", a => a.Dashboard = DashboardLayout.Cards, a => a.Dashboard == DashboardLayout.Cards);
        Segment(Backgrounds, "Plain", a => a.Background = BackgroundStyle.Plain, a => a.Background == BackgroundStyle.Plain);
        Segment(Backgrounds, "Circuit lines", a => a.Background = BackgroundStyle.Circuit, a => a.Background == BackgroundStyle.Circuit);
        Segment(TrayChoices, "Temperature", a => a.TrayShowsIcon = false, a => !a.TrayShowsIcon);
        Segment(TrayChoices, "App icon", a => a.TrayShowsIcon = true, a => a.TrayShowsIcon);

        foreach (var (part, name, about) in PartNames)
        {
            var swatch = new Border { Width = 24, Height = 20, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
            swatch.SetResourceReference(Border.BorderBrushProperty, "RwLineStrongBrush");
            var button = new RadioButton { Content = Row(swatch, name), Style = (Style)FindResource("RwTile"), GroupName = "Parts", ToolTip = about };
            AutomationProperties.SetName(button, $"{name} color");
            button.Click += (_, _) => OpenPicker(part, name, about);
            Parts.Children.Add(button);
            _parts[part] = (button, swatch);
        }
        // Every color goes through the whole window, so dragging shows as many as it has time for and not each one.
        _dragging.Tick += (_, _) => ShowPicked(save: false);
        Picker.Picked += color =>
        {
            _picked = color;
            _dragging.Start();
        };
        Picker.Reset += () =>
        {
            _picked = null;
            AppServices.Current.UpdateAppearance(a => a.Colors.Remove(_part));
            PickerPopup.IsOpen = false;
        };

        ShowChosen();
        Appearance.Changed += ShowChosen;
    }

    private void Segment(Panel row, string name, Action<AppearanceSettings> choose, Func<AppearanceSettings, bool> isChosen) =>
        Add(row, "RwSegment", name, name, choose, isChosen);

    private void Add(Panel row, string style, object content, string name, Action<AppearanceSettings> choose, Func<AppearanceSettings, bool> isChosen, object? tag = null)
    {
        var button = new RadioButton { Content = content, Style = (Style)FindResource(style), GroupName = row.Name, Tag = tag };
        if (style == "RwSegment")
            (button.FontSize, button.Padding) = (13, new Thickness(14, 6, 14, 6));
        AutomationProperties.SetName(button, name);
        // Click and not Checked, which also follows from showing what is chosen.
        button.Click += (_, _) => AppServices.Current.UpdateAppearance(choose);
        row.Children.Add(button);
        _choices.Add((button, isChosen));
    }

    private void ShowChosen()
    {
        var now = Appearance.Settings;
        foreach (var (button, isChosen) in _choices)
            button.IsChecked = isChosen(now);
        GlowToggle.IsChecked = now.HeatGlow;
        foreach (var (part, (_, swatch)) in _parts)
            swatch.Background = Palette.Brush(Appearance.Look.Of(part));
        ResetColors.IsEnabled = now.Colors.Count > 0;
        OwnNote.Text = now.Colors.Count > 0
            ? $"Your own colors, based on {Appearance.Look.Name}. Choosing a look or a set of colors above replaces them."
            : "Click a color to change it.";
        Unreadable.Visibility = Appearance.Look.IsReadable ? Visibility.Collapsed : Visibility.Visible;
        var card = Appearance.Look.Card;
        Unreadable.Foreground = new Rgb(card.R, card.G, card.B).IsLight ? Brushes.Black : Brushes.White;
        foreach (RadioButton icon in Icons.Children)
            ((Image)((Panel)icon.Content).Children[0]).Source = AppIcon.Image((AppIconKind)icon.Tag, now.IconTone);
        // The thermometer has its own colors.
        ToneRow.Visibility = now.Icon == AppIconKind.Thermometer ? Visibility.Collapsed : Visibility.Visible;
        foreach (RadioButton tone in Tones.Children)
            ((Image)((Panel)tone.Content).Children[0]).Source = AppIcon.Image(now.Icon, (AppIconTone)tone.Tag);
    }

    private void OpenPicker(ColorPart part, string name, string about)
    {
        _part = part;
        Picker.Show(name, about, Appearance.Look.Of(part), Appearance.Settings.Colors.ContainsKey(part));
        PickerPopup.PlacementTarget = _parts[part].Button;
        PickerPopup.IsOpen = true;
    }

    private void ShowPicked(bool save)
    {
        _dragging.Stop();
        if (_picked == null && !save)
            return;
        var picked = _picked;
        _picked = null;
        AppServices.Current.UpdateAppearance(a =>
        {
            if (picked is { } c)
                a.Colors[_part] = c.ToString();
        }, save);
    }

    private void OnPickerClosed(object? sender, EventArgs e)
    {
        ShowPicked(save: true);
        _parts[_part].Button.IsChecked = false;
    }

    private void OnResetColors(object sender, RoutedEventArgs e) => AppServices.Current.UpdateAppearance(a => a.Colors.Clear());

    private void OnGlow(object sender, RoutedEventArgs e) => AppServices.Current.UpdateAppearance(a => a.HeatGlow = GlowToggle.IsChecked == true);

    private static StackPanel Tile(FrameworkElement picture, string name)
    {
        var tile = new StackPanel();
        tile.Children.Add(picture);
        tile.Children.Add(new TextBlock { Text = name, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 7, 0, 1) });
        return tile;
    }

    private static StackPanel Row(FrameworkElement picture, string name)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 1, 5, 1) };
        row.Children.Add(picture);
        row.Children.Add(new TextBlock { Text = name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0) });
        return row;
    }

    /// <summary>The background, the main color and the second one of a set of colors.</summary>
    private static Border Swatch(Look look)
    {
        var parts = new UniformGrid { Rows = 1 };
        foreach (var color in new[] { look.Card, look.Session, look.Second })
            parts.Children.Add(new Border { Background = Palette.Brush(color) });
        var swatch = new Border { Width = 42, Height = 20, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Child = parts };
        swatch.SetResourceReference(Border.BorderBrushProperty, "RwLineStrongBrush");
        return swatch;
    }
}
