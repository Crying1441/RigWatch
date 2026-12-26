using System.Windows.Media;
using VRAMbo.Core.Settings;

namespace VRAMbo.App.Theme;

/// <summary>
/// One set of colors. Every color is also a brush in the app's resources, as "Rw" + name + "Brush", which XAML uses with
/// DynamicResource so that it follows a change.
/// </summary>
public sealed partial record Look
{
    public required AppTheme Theme { get; init; }
    public required string Name { get; init; }
    public bool IsLight { get; init; }

    /// <summary>The font of titles and big numbers.</summary>
    public string DisplayFont { get; init; } = "Bahnschrift, Segoe UI Variable Display, Segoe UI";

    /// <summary>The window, under the menu and the title bar.</summary>
    public required Color Ground { get; init; }

    /// <summary>What pages lie on, and the line around that. See-through where it is all one surface.</summary>
    public Color Page { get; init; } = Colors.Transparent;
    public Color PageEdge { get; init; } = Colors.Transparent;

    public required Color Card { get; init; }
    public required Color CardHover { get; init; }
    public required Color Border { get; init; }
    public required Color Grid { get; init; }

    /// <summary>The empty part of a bar.</summary>
    public required Color Track { get; init; }

    public required Color Text { get; init; }
    public required Color TextSecondary { get; init; }
    public required Color TextMuted { get; init; }
    public required Color Accent { get; init; }
    public required Color Ok { get; init; }
    public required Color Warn { get; init; }
    public required Color Crit { get; init; }

    /// <summary>Text on a warning or critical color.</summary>
    public required Color OnStatus { get; init; }

    /// <summary>Everything about models: their memory, the session banner and the shaded sessions in charts.</summary>
    public required Color Session { get; init; }
    public required Color OnSession { get; init; }
    public required Color SessionSoft { get; init; }
    public required Color SessionEdge { get; init; }

    /// <summary>Memory of programs that aren't models.</summary>
    public required Color Second { get; init; }

    /// <summary>Tooltips and small windows on top of a page.</summary>
    public required Color Raised { get; init; }

    /// <summary>The groove that a row of choices sits in.</summary>
    public required Color Well { get; init; }

    public required Color Hover { get; init; }
    public required Color Selected { get; init; }
    public required Color SelectedInk { get; init; }
    public required Color Pill { get; init; }
    public required Color Segment { get; init; }
    public required Color SegmentHover { get; init; }
    public required Color SegmentInk { get; init; }

    /// <summary>Lines that have to stand out more than a border.</summary>
    public required Color LineStrong { get; init; }
    public required Color Notice { get; init; }
    public required Color NoticeEdge { get; init; }
    public required Color StatusBox { get; init; }

    /// <summary>The circuit lines of the background.</summary>
    public required Color Trace { get; init; }

    /// <summary>How strong the heat glow may get.</summary>
    public double Glow { get; init; } = 0.42;

    /// <summary>
    /// The three colors of dashboard cards: temperatures; power, fan and clock; load, memory and speed. Null where every
    /// reading has the color it also has in charts.
    /// </summary>
    public (Color Heat, Color Power, Color Use)? Cards { get; init; }

    /// <summary>Colors the user picked for the same three groups. They go before <see cref="Cards"/>.</summary>
    public Color? OwnHeat { get; init; }
    public Color? OwnPower { get; init; }
    public Color? OwnUse { get; init; }

    /// <summary>Buttons and switches have the accent color chosen in Windows.</summary>
    public bool SystemAccent { get; init; }

    /// <summary>The text of buttons, lists and boxes has the look's text color too, not the library's black or white.</summary>
    public bool TintsControls { get; init; }

    private static Color C(string hex) => Palette.Hex(hex);

    public static readonly Look Default = new()
    {
        Theme = AppTheme.Default, Name = "Default", SystemAccent = true, DisplayFont = "Segoe UI Variable Display, Segoe UI",
        Ground = C("#F20F1115"), Page = C("#0F1115"), PageEdge = C("#1B1F28"),
        Card = C("#171A21"), CardHover = C("#1D212A"), Border = C("#262B36"), Grid = C("#222733"), Track = C("#262B36"),
        Text = C("#E6E8EE"), TextSecondary = C("#9AA3B2"), TextMuted = C("#6B7280"), Accent = C("#22D3EE"),
        Ok = C("#4ADE80"), Warn = C("#FBBF24"), Crit = C("#F87171"), OnStatus = C("#0F1115"),
        Session = C("#A78BFA"), OnSession = C("#160F2B"), SessionSoft = C("#1D1830"), SessionEdge = C("#3B2F66"), Second = C("#22D3EE"),
        Raised = C("#1B1F27"), Well = C("#12151B"), Hover = C("#1A1E26"), Selected = C("#1F2430"), SelectedInk = C("#E6E8EE"),
        Pill = C("#1C2029"), Segment = C("#26314A"), SegmentHover = C("#202533"), SegmentInk = C("#22D3EE"), LineStrong = C("#3A4152"),
        Notice = C("#2A2412"), NoticeEdge = C("#5C4A14"), StatusBox = C("#151820"), Trace = C("#1D222D"),
    };

    public static readonly Look JungleNight = new()
    {
        Theme = AppTheme.JungleNight, Name = "Jungle night",
        Ground = C("#151C16"), Card = C("#1E2820"), CardHover = C("#243026"), Border = C("#303C32"), Grid = C("#2A352C"), Track = C("#121813"),
        Text = C("#EFECDD"), TextSecondary = C("#A9B4A4"), TextMuted = C("#8C9888"), Accent = C("#B8C978"),
        Ok = C("#7FC98A"), Warn = C("#F2A33D"), Crit = C("#FF6B5E"), OnStatus = C("#1A130A"),
        Session = C("#B8C978"), OnSession = C("#1A210F"), SessionSoft = C("#262F20"), SessionEdge = C("#46553A"), Second = C("#6E8A76"),
        Raised = C("#242F26"), Well = C("#121813"), Hover = C("#222D24"), Selected = C("#33422F"), SelectedInk = C("#F4F1E2"),
        Pill = C("#1E2820"), Segment = C("#33422F"), SegmentHover = C("#222D24"), SegmentInk = C("#DDE8B4"), LineStrong = C("#4A584C"),
        Notice = C("#33290F"), NoticeEdge = C("#5F4D1C"), StatusBox = C("#1E2820"), Trace = C("#263328"),
        Cards = (C("#DEC58C"), C("#86B3AE"), C("#B8C978")),
    };

    public static readonly Look BlueBoard = new()
    {
        Theme = AppTheme.BlueBoard, Name = "Blue board",
        Ground = C("#0B1A2B"), Card = C("#112740"), CardHover = C("#16304E"), Border = C("#213C5A"), Grid = C("#1C3550"), Track = C("#091524"),
        Text = C("#EAF2FA"), TextSecondary = C("#9FB6CC"), TextMuted = C("#829AB2"), Accent = C("#E6C07B"),
        Ok = C("#79D3A8"), Warn = C("#FF9F45"), Crit = C("#FF7A70"), OnStatus = C("#1C1006"),
        Session = C("#E6C07B"), OnSession = C("#231906"), SessionSoft = C("#1F2C3D"), SessionEdge = C("#55512F"), Second = C("#4E769C"),
        Raised = C("#16304E"), Well = C("#091524"), Hover = C("#12273F"), Selected = C("#1D4166"), SelectedInk = C("#FFFFFF"),
        Pill = C("#112740"), Segment = C("#1D4166"), SegmentHover = C("#12273F"), SegmentInk = C("#F2D9A8"), LineStrong = C("#365679"),
        Notice = C("#33260F"), NoticeEdge = C("#66501F"), StatusBox = C("#112740"), Trace = C("#173452"), Glow = 0.36,
        Cards = (C("#8CCBF2"), C("#DE9A6B"), C("#E6C07B")),
    };

    public static readonly Look QuietGray = new()
    {
        Theme = AppTheme.QuietGray, Name = "Quiet gray",
        Ground = C("#212225"), Card = C("#2B2C30"), CardHover = C("#323338"), Border = C("#3B3D42"), Grid = C("#36383D"), Track = C("#1B1C1E"),
        Text = C("#FFB938"), TextSecondary = C("#D3A55A"), TextMuted = C("#B8935A"), Accent = C("#FFB938"),
        Ok = C("#FFB938"), Warn = C("#FF7A6B"), Crit = C("#FF4538"), OnStatus = C("#1B1206"),
        Session = C("#FFB938"), OnSession = C("#1B1206"), SessionSoft = C("#38332A"), SessionEdge = C("#6B5630"), Second = C("#7C8088"),
        Raised = C("#323338"), Well = C("#1B1C1E"), Hover = C("#2C2D31"), Selected = C("#3D3F45"), SelectedInk = C("#FFB938"),
        Pill = C("#2B2C30"), Segment = C("#3D3F45"), SegmentHover = C("#2C2D31"), SegmentInk = C("#FFB938"), LineStrong = C("#5A5D64"),
        Notice = C("#3A2624"), NoticeEdge = C("#6B3A34"), StatusBox = C("#2B2C30"), Trace = C("#2F3035"), Glow = 0.34, TintsControls = true,
        Cards = (C("#FFB938"), C("#FFB938"), C("#FFB938")),
    };

    public static readonly Look Daylight = new()
    {
        Theme = AppTheme.Daylight, Name = "Daylight", IsLight = true,
        Ground = C("#E9EDF1"), Card = C("#FFFFFF"), CardHover = C("#F5F7FA"), Border = C("#DCE2E8"), Grid = C("#E6EAEF"), Track = C("#E1E6EC"),
        Text = C("#17202B"), TextSecondary = C("#55616F"), TextMuted = C("#606B78"), Accent = C("#3F5BD6"),
        Ok = C("#1B7F46"), Warn = C("#9A5900"), Crit = C("#C7271F"), OnStatus = C("#FFFFFF"),
        Session = C("#3F5BD6"), OnSession = C("#FFFFFF"), SessionSoft = C("#E3E9FB"), SessionEdge = C("#BCC8F3"), Second = C("#9DB0E8"),
        Raised = C("#FFFFFF"), Well = C("#DCE2E9"), Hover = C("#DEE4EA"), Selected = C("#D3DBF7"), SelectedInk = C("#22338A"),
        Pill = C("#FFFFFF"), Segment = C("#FFFFFF"), SegmentHover = C("#D0D8E0"), SegmentInk = C("#2C46BE"), LineStrong = C("#B4BEC9"),
        Notice = C("#FFF4DC"), NoticeEdge = C("#E8CD8F"), StatusBox = C("#FFFFFF"), Trace = C("#D7DEE6"), Glow = 0.34,
        Cards = (C("#B6581C"), C("#127C80"), C("#3F5BD6")),
    };

    public static readonly IReadOnlyList<Look> All = new[] { Default, JungleNight, BlueBoard, QuietGray, Daylight };

    public static Look Of(AppTheme theme) => All.First(l => l.Theme == theme);
}
