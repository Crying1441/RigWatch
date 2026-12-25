using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RigWatch.App.Controls;
using RigWatch.App.Theme;
using RigWatch.App.ViewModels;
using RigWatch.Core.Model;

namespace RigWatch.App.Views;

public partial class DashboardPage : UserControl
{
    private readonly DashboardViewModel _vm = new();
    private int _knownSensorCount;

    public DashboardPage()
    {
        InitializeComponent();
        DataContext = _vm;
        _vm.Rebuild();
        _knownSensorCount = AppServices.Current.Monitor.Sensors.Count;
        CpuNotice.Visibility = AppServices.Current.CpuSensorsUnavailable ? Visibility.Visible : Visibility.Collapsed;

        MetricCard.CardMoved += (key, target) => _vm.MoveCard(key, target);
        MetricCard.CardHidden += key => _vm.SetCardVisible(key, false);
        AppServices.Current.Tick += OnTick;
        AppServices.Current.SettingsChanged += _vm.Rebuild;
        AppServices.Current.SessionChanged += _vm.UpdateSession;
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
        ThrottlePill.Visibility = _vm.ThrottleText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ThrottleDot.Fill = _vm.IsThrottling ? Palette.Brush(Palette.Warn) : (Brush)FindResource("RwOkBrush");
    }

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

    private void OnRestartElevated(object sender, RoutedEventArgs e) => ((App)Application.Current).RestartElevated();
}
