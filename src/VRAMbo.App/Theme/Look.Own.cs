using System.Windows.Media;
using VRAMbo.Core.Model;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Theme;

/// <summary>A look with colors of the user's own. Each one brings the shades along that only make sense next to it.</summary>
public sealed partial record Look
{
    private static readonly Rgb Black = new(0, 0, 0), White = new(255, 255, 255);

    public static Look Of(AppearanceSettings settings) => Of(settings.Theme).With(settings.Colors);

    /// <summary>The color a part has now, for the color picker.</summary>
    public Color Of(ColorPart part) => part switch
    {
        ColorPart.Background => Color.FromRgb(Ground.R, Ground.G, Ground.B),
        ColorPart.Cards => Card,
        ColorPart.Text => Text,
        ColorPart.Accent => Accent,
        ColorPart.Models => Session,
        ColorPart.OtherPrograms => Second,
        ColorPart.Temperatures => OwnHeat ?? Cards?.Heat ?? Palette.For(SensorKeys.GpuTempCore),
        ColorPart.Power => OwnPower ?? Cards?.Power ?? Palette.For(SensorKeys.GpuPower),
        ColorPart.Load => OwnUse ?? Cards?.Use ?? Palette.For(SensorKeys.GpuLoadCore),
        ColorPart.Normal => Ok,
        ColorPart.Warning => Warn,
        _ => Crit,
    };

    /// <summary>False where the text would get lost on the cards or the background.</summary>
    public bool IsReadable => Math.Min(Raw(Text).Contrast(Raw(Card)), Raw(Text).Contrast(Raw(Ground))) >= 3;

    private Look With(IReadOnlyDictionary<ColorPart, string> own)
    {
        var look = this;
        Rgb? Own(ColorPart part) => own.TryGetValue(part, out var hex) && Rgb.TryParse(hex, out var color) ? color : null;

        if (Own(ColorPart.Background) is { } ground)
        {
            look = look with { Ground = Paint(ground), Trace = Paint(Step(ground, 0.1)) };
            if (Page.A > 0)
                look = look with { Page = Paint(ground), PageEdge = Paint(Step(ground, 0.1)) };
        }
        if (Own(ColorPart.Cards) is { } card)
        {
            var light = card.IsLight;
            var sunk = Paint(card.Mix(Black, light ? 0.12 : 0.35));
            look = look with
            {
                IsLight = light, Card = Paint(card), CardHover = Paint(Step(card, 0.05)), Border = Paint(Step(card, 0.14)), Grid = Paint(Step(card, 0.09)),
                Track = sunk, Well = sunk, Pill = Paint(card), StatusBox = Paint(card), Raised = Paint(Step(card, 0.05)), LineStrong = Paint(Step(card, 0.3)),
            };
        }
        if (Own(ColorPart.Text) is { } text)
        {
            look = look with
            {
                Text = Paint(text), TextSecondary = Paint(text.Mix(Raw(look.Card), 0.27)), TextMuted = Paint(text.Mix(Raw(look.Card), 0.38)),
                SelectedInk = Paint(text), TintsControls = true,
            };
        }
        if (Own(ColorPart.Accent) is { } accent)
            look = look with { Accent = Paint(accent), SegmentInk = Paint(accent), SystemAccent = false };
        // In most looks models have the accent color, and then they keep following it.
        if ((Own(ColorPart.Models) ?? (Session == Accent ? Own(ColorPart.Accent) : null)) is { } models)
            look = look with { Session = Paint(models), OnSession = Paint(models.IsLight ? Black : White) };
        if (Own(ColorPart.OtherPrograms) is { } second)
            look = look with { Second = Paint(second) };
        if (Own(ColorPart.Normal) is { } ok)
            look = look with { Ok = Paint(ok) };
        if (Own(ColorPart.Warning) is { } warn)
            look = look with { Warn = Paint(warn) };
        if (Own(ColorPart.Critical) is { } crit)
            look = look with { Crit = Paint(crit) };
        look = look with
        {
            OwnHeat = Paint(Own(ColorPart.Temperatures)), OwnPower = Paint(Own(ColorPart.Power)), OwnUse = Paint(Own(ColorPart.Load)),
        };

        if (look.Ground != Ground || look.Card != Card)
        {
            // These lie on the background as well as on cards, so they only tint what is below them.
            var ink = look.IsLight ? Colors.Black : Colors.White;
            Color Tint(byte strength) => Color.FromArgb(strength, ink.R, ink.G, ink.B);
            look = look with { Hover = Tint(16), Selected = Tint(36), Segment = Tint(36), SegmentHover = Tint(18) };
        }
        if (look.Card != Card || look.Session != Session)
            look = look with { SessionSoft = Paint(Raw(look.Card).Mix(Raw(look.Session), 0.1)), SessionEdge = Paint(Raw(look.Card).Mix(Raw(look.Session), 0.35)) };
        if (look.Card != Card || look.Warn != Warn)
            look = look with { Notice = Paint(Raw(look.Card).Mix(Raw(look.Warn), 0.12)), NoticeEdge = Paint(Raw(look.Card).Mix(Raw(look.Warn), 0.35)) };
        if (look.Warn != Warn || look.Crit != Crit)
        {
            double Worst(Rgb ink) => Math.Min(ink.Contrast(Raw(look.Warn)), ink.Contrast(Raw(look.Crit)));
            look = look with { OnStatus = Paint(Worst(Black) >= Worst(White) ? Black : White) };
        }
        return look;
    }

    /// <summary>A bit lighter where it is dark, a bit darker where it is light.</summary>
    private static Rgb Step(Rgb color, double share) => color.Mix(color.IsLight ? Black : White, share);

    private static Rgb Raw(Color c) => new(c.R, c.G, c.B);

    private static Color Paint(Rgb c) => Color.FromRgb(c.R, c.G, c.B);

    private static Color? Paint(Rgb? c) => c is { } color ? Paint(color) : null;
}
