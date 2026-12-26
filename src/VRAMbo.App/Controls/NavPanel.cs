using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Wpf.Ui.Controls;

namespace VRAMbo.App.Controls;

/// <param name="atEnd">At the bottom of the side menu, and only an icon among the tabs.</param>
public sealed partial class NavItem(string page, string name, SymbolRegular symbol, bool atEnd = false) : ObservableObject
{
    public string Page { get; } = page;
    public string Name { get; } = name;
    public SymbolRegular Symbol { get; } = symbol;
    public bool AtEnd { get; } = atEnd;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tip))]
    private bool _showsName = true;

    [ObservableProperty] private bool _showsSymbol = true;

    /// <summary>The name, where only the icon is shown.</summary>
    public string? Tip => ShowsName ? null : Name;

    // What a screen reader says for the item.
    public override string ToString() => Name;
}

/// <summary>Lines up the pages from the top or the left. In the side menu, the ones that belong at the end go to the bottom.</summary>
public sealed class NavPanel : Panel
{
    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(nameof(Orientation), typeof(Orientation), typeof(NavPanel),
        new FrameworkPropertyMetadata(Orientation.Vertical, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    private static bool AtEnd(UIElement child) => child is FrameworkElement { DataContext: NavItem { AtEnd: true } };

    protected override Size MeasureOverride(Size available)
    {
        var (along, across) = (0.0, 0.0);
        var down = Orientation == Orientation.Vertical;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(down ? new Size(available.Width, double.PositiveInfinity) : new Size(double.PositiveInfinity, available.Height));
            along += down ? child.DesiredSize.Height : child.DesiredSize.Width;
            across = Math.Max(across, down ? child.DesiredSize.Width : child.DesiredSize.Height);
        }
        return !down ? new Size(along, across) : new Size(across, double.IsFinite(available.Height) ? Math.Max(along, available.Height) : along);
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (Orientation == Orientation.Horizontal)
        {
            var x = 0.0;
            foreach (UIElement child in InternalChildren)
            {
                child.Arrange(new Rect(x, 0, child.DesiredSize.Width, final.Height));
                x += child.DesiredSize.Width;
            }
            return final;
        }
        var y = 0.0;
        var end = final.Height - InternalChildren.Cast<UIElement>().Where(AtEnd).Sum(c => c.DesiredSize.Height);
        foreach (UIElement child in InternalChildren)
        {
            if (AtEnd(child))
                y = Math.Max(y, end);
            child.Arrange(new Rect(0, y, final.Width, child.DesiredSize.Height));
            y += child.DesiredSize.Height;
            end += AtEnd(child) ? child.DesiredSize.Height : 0;
        }
        return final;
    }
}
