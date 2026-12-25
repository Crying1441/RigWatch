using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RigWatch.App.Controls;
using RigWatch.App.Theme;
using RigWatch.Core.Insights;
using RigWatch.Core.Model;
using RigWatch.Core.Sessions;

namespace RigWatch.App.Views;

/// <summary>One line of the list beside a chart.</summary>
public sealed record InsightRow(Brush? Key, string Title, string Detail, string Value, string Extra)
{
    public Visibility KeyVisibility => Key == null ? Visibility.Collapsed : Visibility.Visible;
}

public sealed record MonthRow(DateOnly Sort, string Month, int Days, int Sessions, double Hours, double Tokens, double EnergyWh)
{
    public string HoursText => $"{Hours:0.0}";
    public string TokensText => Tokens > 0 ? $"{Tokens:N0}" : "—";
    public string EnergyText => InsightsPage.Energy(EnergyWh);
}

/// <summary>Five graphs that each answer one question: speed by context, usage, efficiency, VRAM by app and cooling.</summary>
public partial class InsightsPage : UserControl
{
    private const long DayMs = 86_400_000;

    private static readonly (string Tag, string Name)[] TabNames =
    {
        ("speed", "Speed vs. context"), ("calendar", "Usage calendar"), ("efficiency", "Efficiency"), ("vram", "VRAM by app"), ("heat", "Heat curve"),
    };

    /// <summary>The choices at the top right; the first number is the default's position.</summary>
    private static readonly Dictionary<string, (int Default, (string Label, int Value)[] Choices)> Ranges = new()
    {
        ["calendar"] = (0, new[] { ("Hours", 0), ("Tokens", 1), ("Energy", 2) }),
        ["efficiency"] = (2, new[] { ("30 days", 30), ("90 days", 90), ("1 year", 365), ("All", 100_000) }),
        ["vram"] = (2, new[] { ("1 h", 1), ("6 h", 6), ("24 h", 24), ("7 days", 168), ("30 days", 720) }),
        ["heat"] = (1, new[] { ("3 months", 3), ("6 months", 6), ("By quarter", 0) }),
    };

    private readonly Dictionary<string, int> _choice = Ranges.ToDictionary(r => r.Key, r => r.Value.Choices[r.Value.Default].Value);
    private string _tab = "speed";
    private string? _model;
    private int _version;
    private long _loadedMs;
    private Action<PlotHover>? _describe;
    private Action<DateOnly>? _describeDay;

    public InsightsPage()
    {
        InitializeComponent();
        foreach (var (tag, name) in TabNames)
        {
            var tab = new RadioButton
            {
                Content = name, Tag = tag, GroupName = "InsightTabs", Style = (Style)FindResource("RwSegment"), FontSize = 13, Padding = new Thickness(14, 7, 14, 7),
            };
            tab.Checked += (_, _) => Open(tag);
            Tabs.Children.Add(tab);
        }
        Plot.Hover += h => ShowTip(h == null || _describe == null ? null : () => _describe(h), h?.Mouse ?? default, Plot);
        Calendar.Hover += (day, at) => ShowTip(day is not { } d || _describeDay == null ? null : () => _describeDay(d), at, Calendar);
        Calendar.DayClicked += day =>
        {
            var from = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue)).ToUnixTimeMilliseconds();
            AppServices.Current.ShowHistory(null, from, Math.Min(from + DayMs, TimeUtil.NowMs()));
        };
        AppServices.Current.Tick += sample =>
        {
            if (IsVisible && TimeUtil.NowMs() - _loadedMs >= (_tab == "vram" ? 10_000 : 30_000))
                _ = LoadAsync();
        };
        AppServices.Current.SettingsChanged += () =>
        {
            if (IsVisible)
                _ = LoadAsync();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                _ = LoadAsync();
        };
        ((RadioButton)Tabs.Children[0]).IsChecked = true;
    }

    internal void ShowTab(string tag) => Tabs.Children.Cast<RadioButton>().First(t => (string)t.Tag == tag).IsChecked = true;

    private void Open(string tag)
    {
        _tab = tag;
        Filters.Children.Clear();
        if (Ranges.TryGetValue(tag, out var range))
        {
            foreach (var (label, value) in range.Choices)
            {
                var b = new RadioButton { Content = label, GroupName = "InsightRange", Style = (Style)FindResource("RwSegment"), IsChecked = _choice[tag] == value };
                b.Checked += (_, _) =>
                {
                    _choice[tag] = value;
                    _ = LoadAsync();
                };
                Filters.Children.Add(b);
            }
        }
        ShowTip(null, default, Plot);
        // The old picture would sit under the new heading until the data is there.
        Plot.Clear();
        Side.ItemsSource = null;
        (Headline.Text, Note.Text, SideTitle.Text) = ("", "", "");
        CalendarPanel.Visibility = Visibility.Collapsed;
        PlotPanel.Visibility = Empty.Visibility = Visibility.Collapsed;
        _ = LoadAsync();
    }

    /// <summary>Reads in the background and draws when done, unless something newer was asked for in the meantime.</summary>
    private async Task LoadAsync()
    {
        if (!IsLoaded && !IsVisible)
            return;
        var version = ++_version;
        _loadedMs = TimeUtil.NowMs();
        var (tab, choice) = (_tab, _choice.GetValueOrDefault(_tab));
        try
        {
            var show = await Task.Run(() => tab switch
            {
                "speed" => PrepareSpeed(),
                "calendar" => PrepareCalendar(choice),
                "efficiency" => PrepareEfficiency(choice),
                "vram" => PrepareVram(choice),
                _ => PrepareHeat(choice),
            });
            if (version == _version)
                show();
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (version == _version)
        {
            ShowEmpty("This graph couldn't be loaded", $"The history file is busy ({ex.SqliteErrorCode}). It will be tried again in a moment.");
        }
    }

    private void ShowEmpty(string headline, string text)
    {
        (Headline.Text, Note.Text, Empty.Text) = (headline, "", text);
        Empty.Visibility = Visibility.Visible;
        PlotPanel.Visibility = CalendarPanel.Visibility = Visibility.Collapsed;
        ShowTip(null, default, Plot);
    }

    private void ShowPlot(string headline, string note, string sideTitle, IEnumerable<InsightRow> side, PlotAxis x, PlotAxis y, IReadOnlyList<PlotMark> marks,
        Action<PlotHover> describe, IReadOnlyList<double>? snap = null)
    {
        (Headline.Text, Note.Text, SideTitle.Text) = (headline, note, sideTitle);
        Side.ItemsSource = side.ToList();
        Empty.Visibility = CalendarPanel.Visibility = Visibility.Collapsed;
        PlotPanel.Visibility = Visibility.Visible;
        _describe = describe;
        Plot.Show(x, y, marks, snap);
    }

    // ---------------------------------------------------------------- 1: speed vs. context

    private Action PrepareSpeed()
    {
        var monitor = AppServices.Current.Monitor;
        var all = SpeedByContext.Build(monitor.Db.QueryReplies());
        var state = monitor.Runtimes.State;
        string NameOf(ContextSeries s)
        {
            var known = state.Library.Where(m => m.Runtime == s.Runtime && m.Id == s.ModelId).Select(m => (m.Name, m.Quant))
                .Concat(state.Loaded.Where(m => m.Runtime == s.Runtime && m.Id == s.ModelId).Select(m => (m.Name, m.Quant))).FirstOrDefault();
            var (name, quant) = known.Name != null ? known : ModelNames.Split(s.ModelId);
            return quant != null && !name.Contains(quant, StringComparison.OrdinalIgnoreCase) ? $"{name} · {quant}" : name;
        }
        var names = all.ToDictionary(s => s, NameOf);

        return () =>
        {
            if (all.Count == 0)
            {
                ShowEmpty("Does your model slow down in long chats?",
                    "Nothing to show yet. From version 2.3 on, every reply in LM Studio, Unsloth, Strata or Basalt adds a dot here. "
                    + "The longer a chat gets, the more of the line you'll see.");
                return;
            }
            FillModelPicker(all, names);
            var shown = _model != null && all.Where(s => Id(s) == _model).ToList() is { Count: > 0 } one ? one : all.Take(4).ToList();
            var marks = new List<PlotMark>();
            foreach (var s in shown)
            {
                var color = s.Order < Palette.Series.Length ? Palette.Series[s.Order] : Palette.Neutral[0];
                marks.AddRange(s.Replies.TakeLast(400).Select(r => new PlotDot(new Point(r.Context, r.TokensPerSecond), color, 2.5, Tag: (s, (object)r), Opacity: 0.35)));
                marks.Add(new PlotLine(s.Steps.Select(p => new Point(p.Context, p.TokensPerSecond)).ToList(), color));
                marks.AddRange(s.Steps.Select(p => new PlotDot(new Point(p.Context, p.TokensPerSecond), color, 4.5, Tag: (s, (object)p))));
            }
            var points = shown.SelectMany(s => s.Replies).ToList();
            var from = Math.Pow(2, Math.Floor(Math.Log2(points.Min(p => p.Context))));
            var to = Math.Max(from * 4, Math.Pow(2, Math.Ceiling(Math.Log2(points.Max(p => p.Context) + 1))));
            var ticks = new List<(double, string)>();
            for (var t = from; t <= to; t *= 2)
                ticks.Add((t, Tokens(t)));

            var story = shown.FirstOrDefault(s => s.SpeedKept != null);
            var headline = story == null ? "Speed as the conversation grows"
                : $"{names[story]} in {story.Runtime} keeps {story.SpeedKept * 100:0}% of its speed at {Tokens(story.Steps[^1].Context)} tokens";
            ShowPlot(headline,
                "Small dots are single replies; the line is the typical speed. Each step to the right is a conversation twice as long.",
                "Typical speed, shortest to longest chat",
                shown.Select(s => new InsightRow(Palette.Brush(s.Order < Palette.Series.Length ? Palette.Series[s.Order] : Palette.Neutral[0]), names[s],
                    $"{s.Runtime} · {s.Replies.Count:N0} {(s.Replies.Count == 1 ? "reply" : "replies")}",
                    s.Steps.Count > 1 ? $"{s.Steps[0].TokensPerSecond:0} → {s.Steps[^1].TokensPerSecond:0} tok/s" : $"{s.Steps[0].TokensPerSecond:0} tok/s",
                    s.Steps.Count > 1 ? $"{Tokens(s.Steps[0].Context)} → {Tokens(s.Steps[^1].Context)} tokens" : $"at {Tokens(s.Steps[0].Context)} tokens")),
                new PlotAxis(from, to, ticks, "Tokens in the conversation", Log: true),
                PlotAxis.FromZero(points.Max(p => p.TokensPerSecond), "Tokens per second"), marks,
                h =>
                {
                    var (s, what) = ((ContextSeries, object))h.Dot!.Tag!;
                    if (what is ContextStep step)
                    {
                        TipTitle($"{step.TokensPerSecond:0.#} tok/s at {Tokens(step.Context)} tokens");
                        TipText($"{names[s]} · {s.Runtime}");
                        TipText($"Middle value of {step.Replies:N0} {(step.Replies == 1 ? "reply" : "replies")}");
                    }
                    else if (what is ContextPoint p)
                    {
                        TipTitle($"{p.TokensPerSecond:0.#} tok/s at {Tokens(p.Context)} tokens");
                        TipText($"{names[s]} · {s.Runtime}");
                        TipText($"{p.OutputTokens:N0}-token reply, {TimeUtil.ToLocal(p.TimestampMs):MMM d, HH:mm}");
                    }
                });
        };
    }

    private static string Id(ContextSeries s) => $"{s.Runtime}|{s.ModelId}";

    private void FillModelPicker(IReadOnlyList<ContextSeries> all, IReadOnlyDictionary<ContextSeries, string> names)
    {
        var ids = new string?[] { null }.Concat(all.Select(Id)).ToList();
        if (Filters.Children.Count == 1 && Filters.Children[0] is ComboBox { Tag: List<string?> old } && old.SequenceEqual(ids))
            return;
        var box = new ComboBox { Width = 300, Tag = ids };
        box.Items.Add(all.Count > 4 ? "The 4 most used models" : "All models");
        foreach (var s in all)
            box.Items.Add($"{names[s]} ({s.Runtime})");
        box.SelectedIndex = Math.Max(0, ids.IndexOf(_model));
        box.SelectionChanged += (_, _) =>
        {
            _model = ids[Math.Max(0, box.SelectedIndex)];
            _ = LoadAsync();
        };
        Filters.Children.Clear();
        Filters.Children.Add(box);
    }

    // ---------------------------------------------------------------- 2: usage calendar

    private Action PrepareCalendar(int metric)
    {
        var now = TimeUtil.NowMs();
        var today = DateOnly.FromDateTime(TimeUtil.ToLocal(now));
        var first = CalendarHeatmap.FirstDay(today);
        // A day earlier, for a session that ran past midnight into the first square.
        var fromMs = new DateTimeOffset(first.AddDays(-1).ToDateTime(TimeOnly.MinValue)).ToUnixTimeMilliseconds();
        var days = UsageCalendar.Build(AppServices.Current.Monitor.Db.QuerySessions(fromMs, now), now).Where(d => d.Key >= first && d.Key <= today)
            .ToDictionary(d => d.Key, d => d.Value);
        double Value(UsageDay d) => metric switch { 1 => d.Tokens, 2 => d.EnergyWh, _ => d.Hours };
        string Show(double v) => metric switch { 1 => $"{v:N0} tokens", 2 => Energy(v), _ => Hours(v) };
        var levels = UsageCalendar.Levels(days.Values.Select(Value));

        return () =>
        {
            if (days.Count == 0)
            {
                ShowEmpty("Which days do you run models?", "No sessions recorded yet. Each day with a session gets a colored square here.");
                return;
            }
            var used = days.Values.ToList();
            var busiest = used.MaxBy(Value)!;
            Headline.Text = $"Models ran on {used.Count} {(used.Count == 1 ? "day" : "days")} in the past year";
            Note.Text = "Brighter means more. Click a day to see it in History."
                        + (metric == 1 && used.All(d => d.Tokens <= 0) ? " No token counts yet: sessions from before RigWatch 2.0 don't have them." : "");
            Empty.Visibility = PlotPanel.Visibility = Visibility.Collapsed;
            CalendarPanel.Visibility = Visibility.Visible;
            Calendar.Show(today, d => days.TryGetValue(d, out var u) ? UsageCalendar.Level(Value(u), levels) : 0);

            Tiles.Children.Clear();
            Tile("In total", Show(used.Sum(Value)));
            Tile("Busiest day", Value(busiest) > 0 ? $"{busiest.Date:MMM d}" : "—", Value(busiest) > 0 ? Show(Value(busiest)) : "");
            var streak = UsageCalendar.LongestStreak(days.Keys);
            Tile("Longest streak", $"{streak} {(streak == 1 ? "day" : "days")}");
            Tile("On a day you use them", Show(used.Average(Value)), "average");

            CalendarLegend.Children.Clear();
            CalendarLegend.Children.Add(new TextBlock { Text = "Less", Style = (Style)FindResource("RwMuted"), Margin = new Thickness(0, 0, 6, 0) });
            foreach (var c in Palette.UsageLevels)
                CalendarLegend.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = Palette.Brush(c), Margin = new Thickness(0, 0, 3, 0) });
            CalendarLegend.Children.Add(new TextBlock { Text = "More", Style = (Style)FindResource("RwMuted"), Margin = new Thickness(3, 0, 0, 0) });

            var sort = Months.Items.SortDescriptions.ToList();
            var directions = Months.Columns.Select(c => c.SortDirection).ToList();
            Months.ItemsSource = used.GroupBy(d => new DateOnly(d.Date.Year, d.Date.Month, 1)).OrderByDescending(g => g.Key)
                .Select(g => new MonthRow(g.Key, g.Key.ToString("MMMM yyyy", CultureInfo.CurrentCulture), g.Count(), g.Sum(d => d.Sessions), g.Sum(d => d.Hours),
                    g.Sum(d => d.Tokens), g.Sum(d => d.EnergyWh))).ToList();
            foreach (var s in sort)
                Months.Items.SortDescriptions.Add(s);
            for (var i = 0; i < directions.Count; i++)
                Months.Columns[i].SortDirection = directions[i];

            _describeDay = day =>
            {
                TipTitle(day.ToString("dddd, MMMM d, yyyy", CultureInfo.CurrentCulture));
                if (!days.TryGetValue(day, out var d))
                {
                    TipText("No models ran");
                    return;
                }
                TipRow(null, "Time", Hours(d.Hours));
                TipRow(null, "Sessions started", $"{d.Sessions}");
                if (d.Tokens > 0)
                    TipRow(null, "Tokens", $"{d.Tokens:N0}");
                TipRow(null, "GPU energy", Energy(d.EnergyWh));
            };
        };
    }

    private void Tile(string label, string value, string extra = "")
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 44, 0) };
        panel.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("RwMuted") });
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(new TextBlock { Text = value, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("RwTextBrush") });
        if (extra.Length > 0)
            line.Children.Add(new TextBlock { Text = extra, Style = (Style)FindResource("RwCaption"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 3) });
        panel.Children.Add(line);
        Tiles.Children.Add(panel);
    }

    // ---------------------------------------------------------------- 3: efficiency

    private Action PrepareEfficiency(int days)
    {
        var now = TimeUtil.NowMs();
        var points = Efficiency.Build(AppServices.Current.Monitor.Db.QuerySessions(now - days * DayMs, now));

        return () =>
        {
            if (points.Count == 0)
            {
                ShowEmpty("Which model gives you the most for your electricity?",
                    "No sessions with a known speed in this period. RigWatch needs both the speed and the energy of a session, so this fills up as you use "
                    + "LM Studio, Unsloth, Strata, Basalt or llama.cpp.");
                return;
            }
            var best = points[0];
            ShowPlot(points.Count == 1 ? $"{best.Model} uses {best.JoulesPerToken:0.0} J per token in {best.Runtime}"
                    : $"{best.Model} in {best.Runtime} needs the least energy: {best.JoulesPerToken:0.0} J per token",
                "Lower right is best: fast, with little energy per token. Counts the whole graphics card while a session was running.",
                "Least energy first",
                points.Select(p => new InsightRow(null, p.Model, $"{p.Runtime} · {p.TokensPerSecond:0} tok/s", $"{p.JoulesPerToken:0.0} J", PerMillion(p))),
                PlotAxis.FromZero(points.Max(p => p.TokensPerSecond) * 1.12, "Tokens per second"), PlotAxis.FromZero(points.Max(p => p.JoulesPerToken) * 1.08, "Joules per token"),
                points.Select(p => new PlotDot(new Point(p.TokensPerSecond, p.JoulesPerToken), Palette.Series[0], 6, $"{ShortName(p)} · {p.Runtime}", p)).ToList(),
                h =>
                {
                    var p = (EfficiencyPoint)h.Dot!.Tag!;
                    TipTitle(p.Model);
                    TipText(p.Runtime);
                    TipRow(null, "Speed", $"{p.TokensPerSecond:0.#} tok/s");
                    TipRow(null, "Energy per token", $"{p.JoulesPerToken:0.0} J");
                    TipRow(null, "A million tokens", $"{p.KwhPerMillion:0.00} kWh" + (AppServices.Current.Cost(p.KwhPerMillion * 1000) is { } cost ? $", {cost}" : ""));
                    TipRow(null, "Based on", $"{p.Tokens:N0} tokens, {p.Sessions} {(p.Sessions == 1 ? "session" : "sessions")}");
                    var others = points.Where(o => !ReferenceEquals(o, p) && SameModel(o) == SameModel(p)).ToList();
                    if (others.Count > 0)
                        TipText("The same model elsewhere:");
                    foreach (var o in others)
                        TipRow(null, o.Runtime, $"{o.TokensPerSecond:0.#} tok/s, {o.JoulesPerToken:0.0} J");
                });
        };

        static string ShortName(EfficiencyPoint p) => p.Model.Split(" · ")[0];
        // Apps write the same model as "Qwen3.5 9B" or "Qwen3.5-9B".
        static string SameModel(EfficiencyPoint p) => new(ShortName(p).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        static string PerMillion(EfficiencyPoint p) => AppServices.Current.Cost(p.KwhPerMillion * 1000) is { } cost ? $"{cost} per million" : $"{p.KwhPerMillion:0.00} kWh per million";
    }

    // ---------------------------------------------------------------- 4: VRAM by app

    private Action PrepareVram(int hours)
    {
        var services = AppServices.Current;
        var monitor = services.Monitor;
        var to = TimeUtil.NowMs();
        var from = to - hours * 3_600_000L;
        var t = VramTimeline.Load(monitor.Db, monitor.Sensors.Values, from, to, services.Settings.HistoryIntervalMinutes * 60);

        return () =>
        {
            if (t.Used.All(double.IsNaN))
            {
                ShowEmpty("What is filling your VRAM?", "Nothing was recorded in this period. RigWatch only records while it is running, in the window or the tray.");
                return;
            }
            var capacity = monitor.Capacity(SensorKeys.GpuVramUsed);
            var x = t.Times.Select(ms => (double)ms).ToList();
            var marks = new List<PlotMark>();
            var bottom = new double[x.Count];
            var colors = new Dictionary<string, Color>();
            var others = 0;
            foreach (var layer in t.Layers)
            {
                var color = colors[layer.Name] = layer.Kind switch
                {
                    VramLayerKind.LlmApp => Palette.Series[Array.IndexOf(VramTimeline.AppOrder, layer.Name) is >= 0 and var slot ? slot : Palette.Series.Length - 1],
                    VramLayerKind.Program => Palette.Neutral[others++],
                    VramLayerKind.Rest => Palette.Neutral[3],
                    _ => Palette.Neutral[4],
                };
                var top = bottom.Select((b, i) => double.IsNaN(t.Used[i]) ? double.NaN : b + layer.Gb[i]).ToArray();
                marks.Add(new PlotArea(x, bottom.ToArray(), top, color));
                bottom = bottom.Select((b, i) => b + layer.Gb[i]).ToArray();
            }
            var peak = t.Used.Where(v => !double.IsNaN(v)).Max();
            if (capacity is { } card)
                marks.Add(new PlotLimit(card.Total, $"Card: {card.Nominal:0.#} GB"));

            double Average(VramLayer l) => l.Gb.Where((_, i) => !double.IsNaN(t.Used[i])).DefaultIfEmpty(0).Average();
            var rows = t.Layers.Select(l => (Layer: l, Key: (Brush?)Palette.Brush(colors[l.Name])))
                .Concat(t.Programs.Where(p => !colors.ContainsKey(p.Name) && p.Peak >= 0.05).Take(12).Select(p => (Layer: p, Key: (Brush?)null)));
            var top1 = t.Programs.FirstOrDefault();
            ShowPlot($"VRAM peaked at {peak:0.0}{(capacity is { } c ? $" of {c.Nominal:0.#}" : "")} GB" + (top1 != null ? $", with {top1.Name} taking up to {top1.Peak:0.0}" : ""),
                "Colored bands are LLM apps, gray ones everything else. Gaps mean RigWatch wasn't running."
                + (t.Layers.Any(l => l.Kind == VramLayerKind.NotRecorded) ? " Programs are told apart from version 2.3 on; before that only the total was recorded." : ""),
                "Peak in this period",
                rows.Select(r => new InsightRow(r.Key, r.Layer.Name, r.Layer.Kind == VramLayerKind.LlmApp ? "LLM app" : r.Key == null ? "part of smaller programs" : "",
                    $"{r.Layer.Peak:0.0} GB", Average(r.Layer) is >= 0.05 and var mean ? $"average {mean:0.0}" : "only briefly")),
                new PlotAxis(from, to, TimeTicks(from, to), hours <= 24 ? "Time" : "Date"),
                VramAxis(Math.Max(peak, capacity?.Total ?? 0)), marks,
                h =>
                {
                    var i = h.Index;
                    TipTitle(TimeUtil.ToLocal(t.Times[i]).ToString(hours <= 24 ? "ddd HH:mm" : "ddd MMM d, HH:mm", CultureInfo.CurrentCulture));
                    if (double.IsNaN(t.Used[i]))
                    {
                        TipText("RigWatch wasn't running");
                        return;
                    }
                    TipRow(null, "In use", $"{t.Used[i]:0.0} GB");
                    foreach (var l in Enumerable.Reverse(t.Layers).Where(l => l.Gb[i] >= 0.05))
                        TipRow(Palette.Brush(colors[l.Name]), l.Name, $"{l.Gb[i]:0.0} GB");
                    var small = t.Programs.Where(p => !colors.ContainsKey(p.Name) && p.Gb[i] >= 0.05).OrderByDescending(p => p.Gb[i]).Take(4).ToList();
                    if (small.Count > 0)
                        TipText("Smaller: " + string.Join(", ", small.Select(p => $"{p.Name} {p.Gb[i]:0.0}")));
                }, x);
        };
    }

    /// <summary>Ends just above the card's size, with steps that memory comes in.</summary>
    private static PlotAxis VramAxis(double max)
    {
        var step = max <= 6 ? 1 : max <= 12.5 ? 2 : max <= 25 ? 4 : max <= 50 ? 8 : 16;
        return new PlotAxis(0, max * 1.06, Enumerable.Range(0, (int)(max * 1.06 / step) + 1).Select(i => ((double)i * step, $"{i * step}")).ToList(), "GB of VRAM");
    }

    private static List<(double, string)> TimeTicks(long fromMs, long toMs)
    {
        var hours = (toMs - fromMs) / 3_600_000.0;
        var (step, format) = hours <= 1.5 ? (TimeSpan.FromMinutes(10), "HH:mm") : hours <= 8 ? (TimeSpan.FromHours(1), "HH:mm") : hours <= 30 ? (TimeSpan.FromHours(3), "HH:mm")
            : hours <= 200 ? (TimeSpan.FromDays(1), "ddd d") : (TimeSpan.FromDays(3), "MMM d");
        var ticks = new List<(double, string)>();
        // Counted from local midnight, so that ticks fall on round hours.
        var at = TimeUtil.ToLocal(fromMs).Date;
        for (; ; at += step)
        {
            var ms = new DateTimeOffset(at).ToUnixTimeMilliseconds();
            if (ms > toMs)
                return ticks;
            if (ms >= fromMs)
                ticks.Add((ms, at.ToString(format, CultureInfo.CurrentCulture)));
        }
    }

    // ---------------------------------------------------------------- 5: heat curve

    private Action PrepareHeat(int months)
    {
        var now = TimeUtil.ToLocal(TimeUtil.NowMs());
        var start = new DateTime(now.Year, now.Month, 1).AddMonths(months == 0 ? -17 : 1 - months);
        var series = HeatCurve.Build(AppServices.Current.Monitor.Db.QueryHeat(new DateTimeOffset(start).ToUnixTimeMilliseconds()), byQuarter: months == 0).TakeLast(6).ToList();

        return () =>
        {
            if (series.Count == 0)
            {
                ShowEmpty("Is your cooling getting worse?",
                    "Not enough history yet. This needs at least 15 minutes at two different power levels while the fans are spinning.");
                return;
            }
            Color ColorOf(int i) => series.Count == 1 ? Palette.Ordered[2] : Palette.Ordered[series.Count == 6 ? i : 1 + (int)Math.Round(i * 4.0 / (series.Count - 1))];
            var marks = new List<PlotMark>();
            for (var i = 0; i < series.Count; i++)
            {
                marks.Add(new PlotLine(series[i].Points.Select(p => new Point(p.Watts, p.Celsius)).ToList(), ColorOf(i)));
                marks.AddRange(series[i].Points.Select(p => new PlotDot(new Point(p.Watts, p.Celsius), ColorOf(i), 4)));
            }
            var (first, last) = (series[0], series[^1]);
            var change = series.Count > 1 ? HeatCurve.Change(first, last) : null;
            var headline = change switch
            {
                null => "GPU temperature at each power level",
                >= 1.5 => $"At the same power, your GPU runs {change:0} °C hotter in {last.Label} than in {first.Label}",
                <= -1.5 => $"At the same power, your GPU runs {-change:0} °C cooler in {last.Label} than in {first.Label}",
                _ => $"Your cooling is holding steady: {last.Label} is within {Math.Max(1, Math.Ceiling(Math.Abs(change.Value))):0} °C of {first.Label}",
            };
            // Compare the months in the middle of the range they share; its ends have the least time behind them.
            var (low, high) = (series.Max(s => s.Points[0].Watts), series.Min(s => s.Points[^1].Watts));
            double? reference = high > low ? Math.Clamp(Math.Round((low + high) / 20) * 10, low, high) : null;
            var min = series.SelectMany(s => s.Points).Min(p => p.Watts);
            var max = series.SelectMany(s => s.Points).Max(p => p.Watts);
            var steps = Enumerable.Range((int)Math.Floor(min / HeatCurve.BinWatts), (int)Math.Ceiling(max / HeatCurve.BinWatts) - (int)Math.Floor(min / HeatCurve.BinWatts) + 1)
                .Select(i => (double)i * HeatCurve.BinWatts).ToList();
            ShowPlot(headline,
                "A line that climbs month after month points to dust or aging thermal paste. A warmer room lifts it too, so look for a trend, not one month. Only counts time with the fans spinning.",
                reference is { } w ? $"At {w:0} W, and the average change since {first.Label}" : "Highest power reached",
                Enumerable.Range(0, series.Count).Reverse().Select(i =>
                {
                    var s = series[i];
                    var hours = s.Points.Sum(p => p.Minutes) / 60;
                    var delta = i > 0 ? HeatCurve.Change(first, s) : null;
                    return new InsightRow(Palette.Brush(ColorOf(i)), s.Label, $"{hours:0.#} h measured",
                        reference is { } r ? $"{HeatCurve.At(s, r):0} °C" : $"{s.Points[^1].Celsius:0} °C at {s.Points[^1].Watts:0} W",
                        delta is { } d ? $"{(d >= 0.5 ? "+" : d <= -0.5 ? "−" : "±")}{Math.Abs(d):0} °C on average" : "");
                }),
                PlotAxis.Between(min, max, "GPU power (watts)"),
                PlotAxis.Between(series.SelectMany(s => s.Points).Min(p => p.Celsius) - 1, series.SelectMany(s => s.Points).Max(p => p.Celsius) + 1, "GPU temperature (°C)"),
                marks,
                h =>
                {
                    var watts = steps[h.Index];
                    TipTitle($"At about {watts:0} W");
                    for (var i = series.Count - 1; i >= 0; i--)
                        if (watts >= series[i].Points[0].Watts - HeatCurve.BinWatts / 2.0 && watts <= series[i].Points[^1].Watts + HeatCurve.BinWatts / 2.0)
                            TipRow(Palette.Brush(ColorOf(i)), series[i].Label, $"{HeatCurve.At(series[i], watts):0.0} °C");
                }, steps);
        };
    }

    // ---------------------------------------------------------------- words and tooltip

    /// <summary>"850", "4k", "12.5k".</summary>
    private static string Tokens(double v) => v >= 1000 ? $"{v / 1024:0.#}k" : $"{v:0}";

    private static string Hours(double h) => h >= 100 ? $"{h:N0} h" : h >= 1 ? $"{(int)h} h" + ((int)(h % 1 * 60) is > 0 and var min ? $" {min} min" : "") : $"{h * 60:0} min";

    internal static string Energy(double wh) => (wh >= 1000 ? $"{wh / 1000:0.00} kWh" : $"{wh:0} Wh") + (AppServices.Current.Cost(wh) is { } cost ? $" · {cost}" : "");

    private void TipTitle(string text) => TipPanel.Children.Add(new TextBlock
        { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Palette.Brush(Palette.Text), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3) });

    private void TipText(string text) => TipPanel.Children.Add(new TextBlock
        { Text = text, FontSize = 12, Foreground = Palette.Brush(Palette.TextSecondary), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) });

    private void TipRow(Brush? key, string name, string value)
    {
        var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
        var v = new TextBlock { Text = value, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Palette.Brush(Palette.Text), Margin = new Thickness(18, 0, 0, 0) };
        DockPanel.SetDock(v, Dock.Right);
        row.Children.Add(v);
        if (key != null)
            row.Children.Add(new Border { Width = 12, Height = 3, CornerRadius = new CornerRadius(1.5), Background = key, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
        row.Children.Add(new TextBlock { Text = name, FontSize = 12, Foreground = Palette.Brush(Palette.TextSecondary), TextTrimming = TextTrimming.CharacterEllipsis });
        TipPanel.Children.Add(row);
    }

    private void ShowTip(Action? fill, Point at, UIElement from)
    {
        TipPanel.Children.Clear();
        fill?.Invoke();
        if (TipPanel.Children.Count == 0)
        {
            Tip.Visibility = Visibility.Collapsed;
            return;
        }
        Tip.Visibility = Visibility.Visible;
        Tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var p = from.TranslatePoint(at, Overlay);
        var left = p.X + 16 + Tip.DesiredSize.Width > Overlay.ActualWidth ? p.X - Tip.DesiredSize.Width - 16 : p.X + 16;
        Canvas.SetLeft(Tip, Math.Max(0, left));
        Canvas.SetTop(Tip, Math.Clamp(p.Y - Tip.DesiredSize.Height / 2, 0, Math.Max(0, Overlay.ActualHeight - Tip.DesiredSize.Height)));
    }
}
