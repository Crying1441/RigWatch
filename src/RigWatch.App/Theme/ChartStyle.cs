using ScottPlot;

namespace RigWatch.App.Theme;

/// <summary>Applies the app's dark styling to a ScottPlot plot so every chart matches.</summary>
public static class ChartStyle
{
    public const string FontName = "Segoe UI";

    public static void Apply(Plot plot, bool compact = false)
    {
        var card = Palette.Sp(Palette.Card);
        plot.FigureBackground.Color = card;
        plot.DataBackground.Color = card;
        plot.Axes.Color(Palette.Sp(Palette.TextSecondary));
        plot.Axes.FrameColor(Palette.Sp(Palette.Border));
        plot.Grid.MajorLineColor = Palette.Sp(Palette.Grid);
        plot.Grid.MajorLineWidth = 1;
        plot.Font.Set(FontName);
        plot.Legend.IsVisible = false;

        foreach (var axis in plot.Axes.GetAxes())
        {
            axis.TickLabelStyle.FontSize = compact ? 10 : 11;
            axis.TickLabelStyle.ForeColor = Palette.Sp(Palette.TextSecondary);
            axis.Label.FontSize = 11;
            axis.Label.ForeColor = Palette.Sp(Palette.TextMuted);
            axis.Label.Bold = false;
            axis.MajorTickStyle.Color = Palette.Sp(Palette.Border);
            axis.MinorTickStyle.Color = Palette.Sp(Palette.Border);
            axis.FrameLineStyle.Color = Palette.Sp(Palette.Border);
        }
    }

    public static Color Severity(RigWatch.Core.Model.Severity severity) =>
        Palette.Sp(Palette.For(severity));
}
