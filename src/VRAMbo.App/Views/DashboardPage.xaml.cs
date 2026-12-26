using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VRAMbo.App.Controls;
using VRAMbo.App.Theme;
using VRAMbo.App.ViewModels;
using VRAMbo.Core.Model;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Views;

public partial class DashboardPage : UserControl
{
    private readonly DashboardViewModel _vm = new();
    private int _knownSensorCount;
    private (int, DashboardLayout)? _shown;

    public DashboardPage()
    {
        InitializeComponent();
        DataContext = _vm;
        FollowLook();
        _knownSensorCount = AppServices.Current.Monitor.Sensors.Count;
        CpuNotice.Visibility = AppServices.Current.CpuSensorsUnavailable ? Visibility.Visible : Visibility.Collapsed;

        MetricCard.CardMoved += (key, target) => _vm.MoveCard(key, target);
        MetricCard.CardHidden += key => _vm.SetCardVisible(key, false);
        AppServices.Current.Tick += OnTick;
        AppServices.Current.SettingsChanged += _vm.Rebuild;
        Appearance.Changed += FollowLook;
        AppServices.Current.SessionChanged += _vm.UpdateSession;
    }

    /// <summary>Cards are made again, because their colors and shape are settled when they are made.</summary>
    private void FollowLook()
    {
        // The glow at the bottom of the window needs some room to be seen below the cards.
        var room = new Thickness(0, 0, 0, Appearance.Settings.HeatGlow ? 24 : 0);
        if (Cards.Margin != room)
        {
            Cards.Margin = room;
            FillSheet();
        }
        var shown = (Appearance.Version, Appearance.Settings.Dashboard);
        if (shown == _shown)
            return;
        _shown = shown;
        var joined = MemoryFirst;
        CardsList.ItemsPanel = (ItemsPanelTemplate)FindResource(joined ? "JoinedCards" : "SeparateCards");
        if (joined)
            CardsSheet.SetResourceReference(Border.BackgroundProperty, "RwCardBrush");
        else
            CardsSheet.Background = null;
        _vm.Rebuild();
        UpdateHero();
        if (AppServices.Current.Monitor.Latest is { } latest)
            _vm.Update(latest);
    }

    private static bool MemoryFirst => Appearance.Settings.Dashboard == DashboardLayout.MemoryFirst;

    private void UpdateHero()
    {
        var shows = MemoryFirst && Hero.Update();
        if (shows != Hero.IsVisible)
        {
            Hero.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
            Dispatcher.BeginInvoke(FillSheet, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        // The top of the page says the same as the banner.
        SessionStrip.Visibility = !shows && _vm.SessionActive ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTick(Sample sample)
    {
        // Cards for sensors that appear after startup (e.g. CPU sensors) are added once they report.
        var count = AppServices.Current.Monitor.Sensors.Count;
        if (count != _knownSensorCount)
        {
            _knownSensorCount = count;
            _vm.Rebuild();
        }

        if (!IsVisible)
            return;
        _vm.Update(sample);
        UpdateHero();
        ThrottlePill.Visibility = _vm.ThrottleText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ThrottleDot.Fill = _vm.IsThrottling ? Palette.Brush(Palette.Warn) : Palette.Brush(Palette.Ok);
    }

    private void OnScrollerSizeChanged(object sender, SizeChangedEventArgs e) => FillSheet();

    /// <summary>What is left of the window below the top part, for the joined cards to fill.</summary>
    private void FillSheet() =>
        CardsList.Tag = Math.Max(0, Scroller.ActualHeight - Scroller.Padding.Bottom - Cards.Margin.Bottom - (Hero.IsVisible ? Hero.ActualHeight + Hero.Margin.Bottom : 0) - 1);

    private double ExpandedWidth => Math.Max(MetricCard.CompactWidth, CardsList.ActualWidth - 14);

    private void OnCardsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        foreach (var card in FindCards(CardsList))
            card.ApplyExpandedWidth(ExpandedWidth);
    }

    private void OnCardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is MetricCard card)
            card.ApplyExpandedWidth(ExpandedWidth);
    }

    private static IEnumerable<MetricCard> FindCards(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is MetricCard card)
                yield return card;
            else
                foreach (var nested in FindCards(child))
                    yield return nested;
        }
    }

    private void OnCustomize(object sender, RoutedEventArgs e)
    {
        // Tall enough for the whole list, except on small screens.
        CardListScroller.MaxHeight = Math.Min(700, SystemParameters.WorkArea.Height * 0.6);
        CustomizePopup.IsOpen = true;
    }

    private void OnCardChoiceClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: CardToggle toggle })
            _vm.SetCardVisible(toggle.Key, toggle.IsVisible);
    }

    private async void OnSetUpHelper(object sender, RoutedEventArgs e)
    {
        if (await HelperSetup.InstallAsync())
            ((App)Application.Current).Restart();
    }
}
