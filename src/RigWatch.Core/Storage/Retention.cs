using RigWatch.Core.Sampling;

namespace RigWatch.Core.Storage;

public sealed record RetentionPolicy(int FineDays, int HistoryDays, int LongDays);

public sealed record RetentionResult(int RolledUp, int FineDeleted, int HistoryDeleted, int LongDeleted);

public static class Retention
{
    private const long DayMs = 24L * 3600 * 1000;
    private const long HourMs = 3600L * 1000;

    /// <summary>
    /// Expires old buckets per tier. History rows about to expire are first rolled up into hourly rows
    /// for any hour that has no hourly row yet, so long-term history has no holes.
    /// </summary>
    public static RetentionResult Apply(RigWatchDb db, RetentionPolicy policy, long nowMs)
    {
        var fineCutoff = nowMs - policy.FineDays * DayMs;
        var historyCutoff = nowMs - policy.HistoryDays * DayMs;
        var longCutoff = nowMs - policy.LongDays * DayMs;

        var rolled = db.ExecuteNonQuery($"""
            INSERT INTO buckets(tier, sensor_id, ts_start, interval_s, min, avg, max, samples)
            SELECT {(int)Tier.Long}, b.sensor_id, (b.ts_start / {HourMs}) * {HourMs} AS h, 3600,
                   MIN(b.min), SUM(b.avg * b.samples) / SUM(b.samples), MAX(b.max), SUM(b.samples)
            FROM buckets b
            WHERE b.tier = {(int)Tier.History} AND b.ts_start < $cutoff
              AND NOT EXISTS (
                  SELECT 1 FROM buckets l
                  WHERE l.tier = {(int)Tier.Long} AND l.sensor_id = b.sensor_id
                    AND l.ts_start = (b.ts_start / {HourMs}) * {HourMs})
            GROUP BY b.sensor_id, h;
            """, ("$cutoff", historyCutoff));

        var fine = db.ExecuteNonQuery($"DELETE FROM buckets WHERE tier = {(int)Tier.Fine} AND ts_start < $c;", ("$c", fineCutoff));
        var history = db.ExecuteNonQuery($"DELETE FROM buckets WHERE tier = {(int)Tier.History} AND ts_start < $c;", ("$c", historyCutoff));
        var longTier = db.ExecuteNonQuery($"DELETE FROM buckets WHERE tier = {(int)Tier.Long} AND ts_start < $c;", ("$c", longCutoff));
        return new RetentionResult(rolled, fine, history, longTier);
    }
}
