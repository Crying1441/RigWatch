using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VRAMbo.App.Theme;
using VRAMbo.App.ViewModels;
using VRAMbo.App.Views;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Controls;

public partial class MetricCard : UserControl
{
    public const string DragFormat = "VRAMbo.Card";
    public const double CompactWidth = 252;
    public const double CompactHeight = 176;
    public const double ExpandedHeight = 470;

    private Point? _pressPoint;
    private CardViewModel? _vm;
    private readonly bool _joined = Appearance.Settings.Dashboard == DashboardLayout.MemoryFirst;

    public MetricCard()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        CompactView.MouseLeftButtonDown += (_, e) => _pressPoint = e.GetPosition(this);
        CompactView.MouseLeftButtonUp += OnCompactClick;
        CompactView.MouseMove += OnCompactMouseMove;
        CardBorder.MouseEnter += (_, _) => Lift(true);
        CardBorder.MouseLeave += (_, _) => Lift(false);
        DragOver += OnDragOver;
        Drop += OnDrop;
        if (_joined)
            BecomeCell();
        else
            Margin = new Thickness(0, 0, 12, 12);
        SetCompactSize();
    }

    /// <summary>A cell of one sheet: the reading and its graph, without a box of its own or anything said twice.</summary>
    private void BecomeCell()
    {
        CardBorder.BorderThickness = new Thickness(0);
        CardBorder.Margin = new Thickness(4);
        CardBorder.Padding = new Thickness(16, 11, 16, 10);
        CardBorder.CornerRadius = new CornerRadius(9);
        Dot.Visibility = PctText.Visibility = Bar.Visibility = RangeLabel.Visibility = Visibility.Collapsed;
        PopOutButton.Opacity = 0;
        SparkCanvas.Margin = new Thickness(0, 10, 0, 0);
        SparkCanvas.MinHeight = 24;
        CompactView.SetBinding(ToolTipProperty, nameof(CardViewModel.RangeText));
        ToolTipService.SetInitialShowDelay(CompactView, 900);
        Lift(false);
    }

    private void Lift(bool up)
    {
        CardBorder.SetResourceReference(Border.BackgroundProperty, up ? "RwCardHoverBrush" : "RwCardBrush");
        if (_joined)
            PopOutButton.Opacity = up ? 1 : 0;
    }

    private void SetCompactSize()
    {
        Width = _joined ? double.NaN : CompactWidth;
        Height = _joined ? double.NaN : CompactHeight;
    }

    /// <summary>Raised when a card is dropped onto this one: (dragged key, target key).</summary>
    public static event Action<string, string>? CardMoved;

    public static event Action<string>? CardHidden;

    /// <summary>Width the card takes when expanded (full row). Set by the dashboard on resize.</summary>
    public double ExpandedWidth { get; set; } = 800;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm != null)
            _vm.PropertyChanged -= OnVmChanged;
        _vm = e.NewValue as CardViewModel;
        if (_vm != null)
        {
            _vm.PropertyChanged += OnVmChanged;
            ApplyExpanded();
            DrawSpark();
        }
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CardViewModel.Spark))
            DrawSpark();
        else if (e.PropertyName == nameof(CardViewModel.IsExpanded))
            ApplyExpanded();
    }

    public void ApplyExpandedWidth(double width)
    {
        ExpandedWidth = width;
        if (_vm?.IsExpanded == true && !_joined)
            Width = ExpandedWidth;
    }

    private void ApplyExpanded()
    {
        if (_vm == null)
            return;
        if (_vm.IsExpanded)
        {
            CompactView.Visibility = Visibility.Collapsed;
            ExpandedView.Visibility = Visibility.Visible;
            Width = _joined ? double.NaN : ExpandedWidth;
            Height = _joined ? double.NaN : ExpandedHeight;
            if (ChartHost.Content == null)
            {
                var chart = new TimeSeriesChart();
                chart.SetSeries(new[] { _vm.Key });
                chart.SetPreset(TimeSpan.FromHours(1));
                ChartHost.Content = chart;
            }
            BringIntoView();
        }
        else
        {
            ChartHost.Content = null;
            ExpandedView.Visibility = Visibility.Collapsed;
            CompactView.Visibility = Visibility.Visible;
            SetCompactSize();
        }
        // The sheet gives an expanded card a row to itself.
        if (_joined)
            (VisualTreeHelper.GetParent(this) is ContentPresenter { } cell ? VisualTreeHelper.GetParent(cell) as JoinedPanel : null)?.InvalidateMeasure();
    }

    private void OnSparkSizeChanged(object sender, SizeChangedEventArgs e) => DrawSpark();

    private void DrawSpark()
    {
        if (_vm == null)
            return;
        var w = SparkCanvas.ActualWidth;
        var h = SparkCanvas.ActualHeight;
        var pts = _vm.Spark;
        if (w <= 0 || h <= 0 || pts.Count == 0)
        {
            SparkLine.Data = null;
            SparkFill.Data = null;
            return;
        }

        var color = _vm.HasStatus && _joined ? ((SolidColorBrush)_vm.StatusBrush).Color : Palette.ForCard(_vm.Key);
        var line = new StreamGeometry();
        var fill = new StreamGeometry();
        using (var lc = line.Open())
        using (var fc = fill.Open())
        {
            var segment = new List<Point>();
            void Flush()
            {
                if (segment.Count == 0)
                    return;
                lc.BeginFigure(segment[0], false, false);
                lc.PolyLineTo(segment.Skip(1).ToList(), true, true);
                fc.BeginFigure(new Point(segment[0].X, h), true, true);
                fc.PolyLineTo(segment.Append(new Point(segment[^1].X, h)).ToList(), false, true);
                segment.Clear();
            }

            foreach (var (x, y) in pts)
            {
                if (double.IsNaN(y))
                {
                    Flush();
                    continue;
                }
                segment.Add(new Point(x * w, h - 2 - Math.Clamp(y, 0, 1) * (h - 4)));
            }
            Flush();
        }
        line.Freeze();
        fill.Freeze();

        SparkLine.Stroke = Palette.Brush(color);
        SparkLine.Data = line;
        var gradient = new LinearGradientBrush(Color.FromArgb(70, color.R, color.G, color.B), Color.FromArgb(0, color.R, color.G, color.B), 90);
        gradient.Freeze();
        SparkFill.Fill = gradient;
        SparkFill.Data = fill;
    }

    private void OnCompactClick(object sender, MouseButtonEventArgs e)
    {
        if (_pressPoint == null || _vm == null)
            return;
        _pressPoint = null;
        if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null)
            return;
        _vm.IsExpanded = true;
    }

    private void OnCompactMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressPoint is not { } start || e.LeftButton != MouseButtonState.Pressed || _vm == null)
            return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - start.X) < 8 && Math.Abs(p.Y - start.Y) < 8)
            return;
        _pressPoint = null;
        Opacity = 0.55;
        DragDrop.DoDragDrop(this, new DataObject(DragFormat, _vm.Key), DragDropEffects.Move);
        Opacity = 1;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (_vm != null && e.Data.GetData(DragFormat) is string key && key != _vm.Key)
            CardMoved?.Invoke(key, _vm.Key);
    }

    private void OnExpandMenu(object sender, RoutedEventArgs e)
    {
        if (_vm != null)
            _vm.IsExpanded = true;
    }

    private void OnCollapse(object sender, RoutedEventArgs e)
    {
        if (_vm != null)
            _vm.IsExpanded = false;
    }

    private void OnPopOut(object sender, RoutedEventArgs e)
    {
        if (_vm == null)
            return;
        new ChartWindow(new[] { _vm.Key }, _vm.Title) { Owner = null }.Show();
        e.Handled = true;
    }

    private void OnOpenHistory(object sender, RoutedEventArgs e)
    {
        if (_vm == null)
            return;
        var now = Core.Model.TimeUtil.NowMs();
        AppServices.Current.ShowHistory(_vm.Key, now - 24 * 3600_000L, now);
    }

    private void OnHide(object sender, RoutedEventArgs e)
    {
        if (_vm != null)
            CardHidden?.Invoke(_vm.Key);
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        var current = child;
        while (current != null)
        {
            if (current is T t)
                return t;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }
}
