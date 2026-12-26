using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using VRAMbo.App.Controls;
using VRAMbo.App.Theme;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Views;

/// <summary>Everything about how the app looks. It doesn't wait for the page's Save button, so that a choice can be seen.</summary>
public partial class AppearanceSection : UserControl
{
    /// <summary>Each choice with the question whether it is the current one.</summary>
    private readonly List<(ToggleButton Button, Func<AppearanceSettings, bool> IsChosen)> _choices = new();

    public AppearanceSection()
    {
        InitializeComponent();
        foreach (var look in Look.All)
        {
            var preset = AppearanceSettings.Preset(look.Theme);
            Add(Presets, "RwTile", Tile(new LookPreview(preset), look.Name), look.Name, a => a.Use(preset), a => a.Matches(preset));
            Add(Themes, "RwTile", Row(Swatch(look), look.Name), look.Name, a => a.Theme = look.Theme, a => a.Theme == look.Theme);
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
        foreach (RadioButton icon in Icons.Children)
            ((Image)((Panel)icon.Content).Children[0]).Source = AppIcon.Image((AppIconKind)icon.Tag, now.IconTone);
        // The thermometer has its own colors.
        ToneRow.Visibility = now.Icon == AppIconKind.Thermometer ? Visibility.Collapsed : Visibility.Visible;
        foreach (RadioButton tone in Tones.Children)
            ((Image)((Panel)tone.Content).Children[0]).Source = AppIcon.Image(now.Icon, (AppIconTone)tone.Tag);
    }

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
