using VRAMbo.App.Theme;
using Wpf.Ui.Controls;

namespace VRAMbo.App.Views;

/// <summary>A resizable pop-out window hosting a live chart, e.g. for a second monitor.</summary>
public partial class ChartWindow : FluentWindow
{
    public ChartWindow(IEnumerable<string> keys, string title)
    {
        InitializeComponent();
        Title = $"{title} · VRAMbo";
        FollowLook();
        Appearance.Changed += FollowLook;
        Closed += (_, _) => Appearance.Changed -= FollowLook;
        TitleBarControl.Title = $"{title}  ·  VRAMbo";
        Chart.SetSeries(keys);
        Chart.SetPreset(TimeSpan.FromHours(1));
    }

    private void FollowLook() => Icon = AppIcon.ForWindow(Appearance.Settings.Icon, Appearance.Settings.IconTone);
}
