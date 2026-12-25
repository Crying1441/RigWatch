using RigWatch.Core.Model;

namespace RigWatch.Core.Insights;

public sealed record UsageDay(DateOnly Date, int Sessions, double Hours, double Tokens, double EnergyWh)
{
    public static readonly UsageDay None = new(default, 0, 0, 0, 0);
}

/// <summary>What the models did on each day.</summary>
public static class UsageCalendar
{
    /// <summary>A session that runs past midnight is shared out by time, but counted as one on the day it began.</summary>
    public static IReadOnlyDictionary<DateOnly, UsageDay> Build(IEnumerable<LlmSessionRecord> sessions, long nowMs, Func<long, DateTime>? toLocal = null)
    {
        toLocal ??= ms => TimeUtil.ToLocal(ms);
        var days = new Dictionary<DateOnly, UsageDay>();
        foreach (var s in sessions)
        {
            // The recorded duration ends at the last activity; the stored end includes the idle wait after it.
            var start = toLocal(s.StartMs);
            var end = start.AddSeconds(Math.Max(1, s.Summary.DurationSeconds));
            if (toLocal(nowMs) is var now && end > now && now > start)
                end = now;
            var total = (end - start).TotalSeconds;
            for (var from = start; from < end;)
            {
                var to = from.Date.AddDays(1) < end ? from.Date.AddDays(1) : end;
                var share = (to - from).TotalSeconds / total;
                var date = DateOnly.FromDateTime(from);
                var d = days.GetValueOrDefault(date, UsageDay.None);
                days[date] = new UsageDay(date, d.Sessions + (from == start ? 1 : 0), d.Hours + (to - from).TotalHours,
                    d.Tokens + s.Summary.OutputTokens * share, d.EnergyWh + s.Summary.EnergyWh * share);
                from = to;
            }
        }
        return days;
    }

    /// <summary>Limits that split the used days into five equal groups, so one marathon day doesn't wash out the rest.</summary>
    public static double[] Levels(IEnumerable<double> values)
    {
        var used = values.Where(v => v > 0).OrderBy(v => v).ToList();
        return used.Count == 0 ? Array.Empty<double>() : new[] { 0.2, 0.4, 0.6, 0.8 }.Select(q => used[(int)(q * (used.Count - 1))]).ToArray();
    }

    /// <summary>0 for an unused day, then 1 to 5.</summary>
    public static int Level(double value, double[] levels) => value <= 0 ? 0 : 1 + levels.Count(l => value > l);

    /// <summary>Longest run of days in a row with at least one session.</summary>
    public static int LongestStreak(IEnumerable<DateOnly> used)
    {
        var (best, run, last) = (0, 0, DateOnly.MinValue);
        foreach (var d in used.OrderBy(d => d))
        {
            run = last != DateOnly.MinValue && d == last.AddDays(1) ? run + 1 : 1;
            (best, last) = (Math.Max(best, run), d);
        }
        return best;
    }
}
