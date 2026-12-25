using Wpf.Ui.Controls;

namespace RigWatch.App.Views;

/// <summary>A resizable pop-out window hosting a live chart, e.g. for a second monitor.</summary>
public partial class ChartWindow : FluentWindow
{
    public ChartWindow(IEnumerable<string> keys, string title)
    {
        InitializeComponent();
        Title = $"{title} · RigWatch";
        TitleBarControl.Title = $"{title}  ·  RigWatch";
        Chart.SetSeries(keys);
        Chart.SetPreset(TimeSpan.FromHours(1));
    }
}
