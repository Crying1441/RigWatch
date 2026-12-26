using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using VRAMbo.App.Controls;
using VRAMbo.App.Theme;
using VRAMbo.App.Views;
using VRAMbo.Core.Insights;
using VRAMbo.Core.Model;
using VRAMbo.Core.Settings;
using Wpf.Ui.Controls;

namespace VRAMbo.App;

public partial class MainWindow : FluentWindow
{
    private const double SlimWidth = 64;

    private static readonly NavItem[] Items =
    {
        new("dashboard", "Dashboard", SymbolRegular.Board24),
        new("history", "History", SymbolRegular.ChartMultiple24),
        new("models", "Models", SymbolRegular.Cube24),
        new("sessions", "LLM sessions", SymbolRegular.BrainCircuit24),
        new("insights", "Insights", SymbolRegular.DataTrending24),
        new("events", "Events", SymbolRegular.Alert24, atEnd: true),
        new("settings", "Settings", SymbolRegular.Settings24, atEnd: true),
    };

    private readonly Dictionary<string, UserControl> _pages = new();
    private (AppIconKind, AppIconTone)? _icon;
    private MenuStyle? _menu;
    private double _dragWidth;

    public MainWindow()
    {
        InitializeComponent();
        Nav.ItemsSource = Items;
        FollowLook();
        Appearance.Changed += FollowLook;
        Nav.SelectedIndex = 0;
        AppServices.Current.Tick += OnTick;
        // Not every tick reaches a hidden window's glow, so it catches up when it is opened.
        IsVisibleChanged += (_, _) => UpdateGlow();
        AppServices.Current.NavigateToHistory += (key, from, to) =>
        {
            Navigate("history");
            ((HistoryPage)_pages["history"]).ShowRange(key, from, to);
        };
        AppServices.Current.NavigateToSession += id =>
        {
            Navigate("sessions");
            ((SessionsPage)_pages["sessions"]).Select(id);
        };
    }

    /// <summary>When false, closing the window hides it to the tray instead.</summary>
    public bool AllowClose { get; set; }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    public void Navigate(string page) => Nav.SelectedItem = Items.First(i => i.Page == page);

    private void OnNavChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is not NavItem { Page: var tag })
            return;
        if (!_pages.TryGetValue(tag, out var page))
        {
            page = tag switch
            {
                "history" => new HistoryPage(),
                "models" => new ModelsPage(),
                "sessions" => new SessionsPage(),
                "insights" => new InsightsPage(),
                "events" => new EventsPage(),
                "settings" => new SettingsPage(),
                _ => new DashboardPage(),
            };
            _pages[tag] = page;
        }
        PageHost.Content = page;
    }

    // ---------------------------------------------------------------- look

    private void FollowLook()
    {
        var look = Appearance.Settings;
        if (_icon != (look.Icon, look.IconTone))
        {
            _icon = (look.Icon, look.IconTone);
            Icon = AppIcon.ForWindow(look.Icon, look.IconTone);
            Logo.Source = AppIcon.Image(look.Icon, look.IconTone);
        }
        ShowMenu(look.Menu, look.MenuWidth);
        Backdrop.InvalidateVisual();
        UpdateGlow();
        UpdateStatus();
    }

    private void UpdateGlow()
    {
        if (!IsVisible)
            return;
        var monitor = AppServices.Current.Monitor;
        Backdrop.Show(Appearance.Settings.HeatGlow && !monitor.Sampler.IsPaused && monitor.Latest is { } latest
            ? HeatLevel.Of(latest, monitor.Alerts.ActiveLevels())
            : null);
    }

    private void ShowMenu(MenuStyle menu, double width)
    {
        MenuColumn.Width = new GridLength(menu switch { MenuStyle.Full => width, MenuStyle.Slim => SlimWidth, _ => 0 });
        if (_menu == menu)
            return;
        _menu = menu;

        var tabs = menu == MenuStyle.Top;
        var side = menu is MenuStyle.Full or MenuStyle.Slim;
        if (tabs != ReferenceEquals(TabsHost.Child, Nav))
        {
            (RailHost.Child, TabsHost.Child) = (null, null);
            Nav.Tag = tabs ? Orientation.Horizontal : Orientation.Vertical;
            Nav.ItemContainerStyle = (Style)FindResource(tabs ? "RwNavTab" : "RwNavItem");
            (tabs ? TabsHost : RailHost).Child = Nav;
        }
        foreach (var item in Items)
        {
            item.ShowsName = tabs ? !item.AtEnd : menu != MenuStyle.Slim;
            item.ShowsSymbol = !tabs || item.AtEnd;
        }

        Rail.Visibility = MenuEdge.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        Rail.Margin = menu == MenuStyle.Slim ? new Thickness(10, 8, 8, 14) : new Thickness(12, 8, 8, 14);
        TopStatus.Visibility = side ? Visibility.Collapsed : Visibility.Visible;
        StatusText.Visibility = StatusDetail.Visibility = menu == MenuStyle.Full ? Visibility.Visible : Visibility.Collapsed;
        StatusBox.Padding = menu == MenuStyle.Slim ? new Thickness(0, 12, 4, 12) : new Thickness(12, 10, 12, 10);
        StatusDot.HorizontalAlignment = HorizontalAlignment.Center;
        ((StackPanel)StatusDot.Parent).HorizontalAlignment = menu == MenuStyle.Slim ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        // Without a menu the page reaches the edge of the window, where a round corner would look broken.
        PageSurface.CornerRadius = side ? new CornerRadius(12, 0, 0, 0) : new CornerRadius(0);
        MenuButton.ToolTip = (menu == MenuStyle.Full ? "Smaller menu" : "Full menu") + "\nRight-click for more choices";
    }

    private void OnMenuButton(object sender, RoutedEventArgs e) => AppServices.Current.UpdateAppearance(a => a.ToggleMenu());

    private void OnMenuChoicesOpened(object sender, RoutedEventArgs e)
    {
        foreach (System.Windows.Controls.MenuItem item in MenuChoices.Items)
            item.IsChecked = (string)item.Tag == Appearance.Settings.Menu.ToString();
    }

    private void OnMenuChoice(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name })
            AppServices.Current.UpdateAppearance(a => a.ChooseMenu(Enum.Parse<MenuStyle>(name)));
    }

    /// <summary>What dropping the edge of the menu at this width means.</summary>
    internal static (MenuStyle Menu, double Width) MenuAt(double width) =>
        width < SlimWidth / 2 ? (MenuStyle.Hidden, 0)
        : width < (SlimWidth + AppearanceSettings.MinMenuWidth) / 2 ? (MenuStyle.Slim, SlimWidth)
        : (MenuStyle.Full, Math.Clamp(width, AppearanceSettings.MinMenuWidth, AppearanceSettings.MaxMenuWidth));

    private void OnMenuDragStarted(object sender, DragStartedEventArgs e) => _dragWidth = MenuColumn.ActualWidth;

    // Where the mouse is and not how far it moved: the edge moves along with it, except where the menu snaps to a width.
    private void OnMenuDragged(object sender, DragDeltaEventArgs e) => DragMenuTo(Mouse.GetPosition(this).X);

    private void DragMenuTo(double x)
    {
        _dragWidth = Math.Clamp(x, 0, AppearanceSettings.MaxMenuWidth);
        var (menu, width) = MenuAt(_dragWidth);
        // Hiding it now would take away what is being dragged. That waits until the mouse is released.
        ShowMenu(menu == MenuStyle.Hidden ? MenuStyle.Slim : menu, width);
        MenuEdge.Opacity = Rail.Opacity = menu == MenuStyle.Hidden ? 0.35 : 1;
    }

    private void OnMenuDropped(object sender, DragCompletedEventArgs e)
    {
        MenuEdge.Opacity = Rail.Opacity = 1;
        var (menu, width) = MenuAt(_dragWidth);
        if (e.Canceled)
            FollowLook();
        else
            AppServices.Current.UpdateAppearance(a =>
            {
                a.ChooseMenu(menu);
                if (menu == MenuStyle.Full)
                    a.MenuWidth = Math.Round(width);
            });
    }

    private void OnBrandMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    // ---------------------------------------------------------------- readings

    private void OnTick(Sample sample)
    {
        UpdateStatus();
        UpdateGlow();
    }

    private void UpdateStatus()
    {
        var services = AppServices.Current;
        if (services.Monitor.Latest is not { } sample)
            return;
        var paused = services.Monitor.Sampler.IsPaused;
        var level = services.Monitor.Alerts.ActiveLevels().Values.DefaultIfEmpty(Severity.Info).Max();
        StatusDot.Fill = TopStatusDot.Fill = paused ? Palette.Brush(Palette.TextMuted) : Palette.Brush(Palette.For(level));
        StatusText.Text = TopStatusText.Text = paused ? "Paused" : level switch
        {
            Severity.Critical => "Critical alert",
            Severity.Warning => "Warning",
            _ => "All normal",
        };
        var gpu = sample.Get(SensorKeys.GpuTempCore);
        var power = sample.Get(SensorKeys.GpuPower);
        StatusDetail.Text = $"GPU {AppServices.Format(gpu, "°C")} °C  ·  {AppServices.Format(power, "W")} W";
        StatusBox.ToolTip = Appearance.Settings.Menu == MenuStyle.Full ? null : $"{StatusText.Text}\n{StatusDetail.Text}";
        TopStatus.ToolTip = StatusDetail.Text;
    }
}
