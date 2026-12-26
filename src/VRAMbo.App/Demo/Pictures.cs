using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VRAMbo.App.Views;

namespace VRAMbo.App.Demo;

/// <summary>What screenshots and the video have in common.</summary>
internal static class Pictures
{
    public static void Save(FrameworkElement what, double scale, string path)
    {
        var picture = new RenderTargetBitmap((int)(what.ActualWidth * scale), (int)(what.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(what);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    public static RadioButton Tab(InsightsPage page, string tag) => page.Tabs.Children.Cast<RadioButton>().First(t => (string)t.Tag == tag);

    /// <summary>The Customize list without opening it: Windows would move an open one onto the screen.</summary>
    public static FrameworkElement CardList(DashboardPage page, double maxHeight = 700)
    {
        var list = (FrameworkElement)page.CustomizePopup.Child;
        page.CardListScroller.MaxHeight = maxHeight;
        list.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        list.Arrange(new Rect(list.DesiredSize));
        list.UpdateLayout();
        return list;
    }

    /// <summary>The color picker without opening it, for the same reason.</summary>
    public static FrameworkElement ColorPicker(SettingsPage page)
    {
        var picker = Inside<AppearanceSection>(page).First().Picker;
        var color = Theme.Appearance.Look.Of(Core.Settings.ColorPart.Accent);
        picker.Show("Accent", "Buttons, switches and what is selected.", color, true);
        picker.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        picker.Arrange(new Rect(picker.DesiredSize));
        picker.UpdateLayout();
        return picker;
    }

    public static OverlayWindow OpenOverlay()
    {
        var overlay = new OverlayWindow(() => { });
        overlay.Show();
        overlay.Left = -20000;
        return overlay;
    }

    /// <summary>The two newest long sessions that are over.</summary>
    public static IReadOnlyList<SessionRow> PairToCompare(DataGrid grid) =>
        grid.Items.OfType<SessionRow>().Where(r => r.Record.EndMs != null && r.Record.Summary.DurationSeconds > 2400).Take(2).ToList();

    /// <summary>Calls a private method, to move the pretend mouse over a chart.</summary>
    public static object? Call(object target, string method, params object?[] arguments) =>
        target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, arguments);

    /// <summary>The closest dot on a line, so that the pretend mouse ends on something with a tooltip.</summary>
    public static Point? NearestDot(Controls.InsightPlot plot, Point to)
    {
        var dots = (IReadOnlyList<Controls.PlotDot>)typeof(Controls.InsightPlot).GetField("_targets", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(plot)!;
        var places = dots.Where(d => d.Opacity >= 1).Select(d => (Point)Call(plot, "At", d.At.X, d.At.Y)!).ToList();
        return places.Count == 0 ? null : places.MinBy(p => (p - to).LengthSquared);
    }

    public static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

    public static IEnumerable<T> Inside<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found)
                yield return found;
            foreach (var deeper in Inside<T>(child))
                yield return deeper;
        }
    }
}
