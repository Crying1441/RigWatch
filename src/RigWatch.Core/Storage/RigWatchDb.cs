using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RigWatch.Core.Model;
using RigWatch.Core.Sampling;
using RigWatch.Core.Sessions;

namespace RigWatch.Core.Storage;

/// <summary>
/// SQLite storage. Each call opens a pooled connection, so the sampler thread can write while the UI
/// reads from background tasks (WAL mode).
/// </summary>
public sealed class RigWatchDb
{
    private const int SchemaVersion = 1;
    private readonly string _connectionString;
    private readonly ConcurrentDictionary<string, long> _sensorIds = new();

    public RigWatchDb(string path)
    {
        Path = path;
        var dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
        }.ToString();
        Initialize();
    }

    public string Path { get; }

    public static string DefaultPath => System.IO.Path.Combine(RigWatchPaths.DataDir, "rigwatch.db");

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
        return c;
    }

    private void Initialize()
    {
        using var c = Open();
        Exec(c, """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE IF NOT EXISTS sensors(
                id INTEGER PRIMARY KEY,
                key TEXT NOT NULL UNIQUE,
                name TEXT NOT NULL,
                unit TEXT NOT NULL,
                hardware TEXT NOT NULL,
                category TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS buckets(
                tier INTEGER NOT NULL,
                sensor_id INTEGER NOT NULL,
                ts_start INTEGER NOT NULL,
                interval_s INTEGER NOT NULL,
                min REAL NOT NULL,
                avg REAL NOT NULL,
                max REAL NOT NULL,
                samples INTEGER NOT NULL,
                PRIMARY KEY(tier, sensor_id, ts_start)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS events(
                id INTEGER PRIMARY KEY,
                ts INTEGER NOT NULL,
                kind TEXT NOT NULL,
                severity INTEGER NOT NULL,
                sensor_key TEXT,
                value REAL,
                message TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_events_ts ON events(ts);
            CREATE TABLE IF NOT EXISTS llm_sessions(
                id INTEGER PRIMARY KEY,
                process TEXT NOT NULL,
                start_ts INTEGER NOT NULL,
                end_ts INTEGER,
                summary_json TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_sessions_start ON llm_sessions(start_ts);
            CREATE TABLE IF NOT EXISTS llm_replies(
                id INTEGER PRIMARY KEY,
                ts INTEGER NOT NULL,
                runtime TEXT NOT NULL,
                model_id TEXT NOT NULL,
                prompt_tokens INTEGER NOT NULL,
                output_tokens INTEGER NOT NULL,
                tokens_per_s REAL NOT NULL,
                first_token_s REAL,
                total_s REAL);
            CREATE INDEX IF NOT EXISTS ix_replies_model ON llm_replies(model_id, ts);
            CREATE TABLE IF NOT EXISTS model_footprints(
                model_id TEXT NOT NULL,
                context INTEGER NOT NULL,
                vram_gb REAL NOT NULL,
                ts INTEGER NOT NULL,
                PRIMARY KEY(model_id, context)) WITHOUT ROWID;
            """);
        Exec(c, $"INSERT OR IGNORE INTO meta(key, value) VALUES('schema_version', '{SchemaVersion}');");
        // Added in 2.3; older replies keep null.
        if (!HasColumn(c, "llm_replies", "context_tokens"))
            Exec(c, "ALTER TABLE llm_replies ADD COLUMN context_tokens INTEGER;");
    }

    private static bool HasColumn(SqliteConnection c, string table, string column)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info($t) WHERE name = $c;";
        cmd.Parameters.AddWithValue("$t", table);
        cmd.Parameters.AddWithValue("$c", column);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    private static void Exec(SqliteConnection c, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    // ---------------------------------------------------------------- small values that outlive a restart

    public long? GetNumber(string key)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key=$k;";
        cmd.Parameters.AddWithValue("$k", key);
        return long.TryParse(cmd.ExecuteScalar() as string, out var v) ? v : null;
    }

    public void SetNumber(string key, long value)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO meta(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    // ---------------------------------------------------------------- sensors

    public void EnsureSensors(IEnumerable<SensorInfo> sensors)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var s in sensors)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO sensors(key, name, unit, hardware, category) VALUES($k, $n, $u, $h, $c)
                ON CONFLICT(key) DO UPDATE SET name=excluded.name, unit=excluded.unit, hardware=excluded.hardware, category=excluded.category
                RETURNING id;
                """;
            cmd.Parameters.AddWithValue("$k", s.Key);
            cmd.Parameters.AddWithValue("$n", s.Name);
            cmd.Parameters.AddWithValue("$u", s.Unit);
            cmd.Parameters.AddWithValue("$h", s.Hardware);
            cmd.Parameters.AddWithValue("$c", s.Category.ToString());
            _sensorIds[s.Key] = (long)cmd.ExecuteScalar()!;
        }
        tx.Commit();
    }

    public IReadOnlyList<SensorInfo> GetSensors()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, key, name, unit, hardware, category FROM sensors ORDER BY key;";
        using var r = cmd.ExecuteReader();
        var list = new List<SensorInfo>();
        while (r.Read())
        {
            _sensorIds[r.GetString(1)] = r.GetInt64(0);
            Enum.TryParse<SensorCategory>(r.GetString(5), out var cat);
            list.Add(new SensorInfo(r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), cat));
        }
        return list;
    }

    private long? SensorId(string key)
    {
        if (_sensorIds.TryGetValue(key, out var id))
            return id;
        GetSensors();
        return _sensorIds.TryGetValue(key, out id) ? id : null;
    }

    // ---------------------------------------------------------------- buckets

    /// <summary>
    /// Upserts buckets. A row for an existing bucket (same tier, sensor and start) is merged rather than
    /// replaced, so a bucket flushed on exit resumes cleanly when the app restarts inside it.
    /// </summary>
    public void WriteBuckets(IReadOnlyCollection<BucketRow> rows)
    {
        if (rows.Count == 0)
            return;
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO buckets(tier, sensor_id, ts_start, interval_s, min, avg, max, samples)
            VALUES($t, $s, $ts, $i, $mn, $av, $mx, $n)
            ON CONFLICT(tier, sensor_id, ts_start) DO UPDATE SET
                interval_s = MAX(interval_s, excluded.interval_s),
                min = MIN(min, excluded.min),
                max = MAX(max, excluded.max),
                avg = (avg * samples + excluded.avg * excluded.samples) / (samples + excluded.samples),
                samples = samples + excluded.samples;
            """;
        var pT = cmd.Parameters.Add("$t", SqliteType.Integer);
        var pS = cmd.Parameters.Add("$s", SqliteType.Integer);
        var pTs = cmd.Parameters.Add("$ts", SqliteType.Integer);
        var pI = cmd.Parameters.Add("$i", SqliteType.Integer);
        var pMn = cmd.Parameters.Add("$mn", SqliteType.Real);
        var pAv = cmd.Parameters.Add("$av", SqliteType.Real);
        var pMx = cmd.Parameters.Add("$mx", SqliteType.Real);
        var pN = cmd.Parameters.Add("$n", SqliteType.Integer);
        cmd.Prepare();
        foreach (var row in rows)
        {
            if (SensorId(row.Key) is not { } id)
                continue;
            pT.Value = (int)row.Tier;
            pS.Value = id;
            pTs.Value = row.StartMs;
            pI.Value = row.IntervalSeconds;
            pMn.Value = row.Min;
            pAv.Value = row.Avg;
            pMx.Value = row.Max;
            pN.Value = row.Samples;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public IReadOnlyList<BucketPoint> QueryBuckets(string key, Tier tier, long fromMs, long toMs)
    {
        if (SensorId(key) is not { } id)
            return Array.Empty<BucketPoint>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT ts_start, interval_s, min, avg, max, samples FROM buckets
            WHERE tier=$t AND sensor_id=$s AND ts_start >= $from AND ts_start <= $to
            ORDER BY ts_start;
            """;
        cmd.Parameters.AddWithValue("$t", (int)tier);
        cmd.Parameters.AddWithValue("$s", id);
        cmd.Parameters.AddWithValue("$from", fromMs);
        cmd.Parameters.AddWithValue("$to", toMs);
        using var r = cmd.ExecuteReader();
        var list = new List<BucketPoint>();
        while (r.Read())
            list.Add(new BucketPoint(r.GetInt64(0), r.GetInt32(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4), r.GetInt32(5)));
        return list;
    }

    /// <summary>When the first of these sensors was first stored in a tier, or null when none was.</summary>
    public long? FirstStored(IEnumerable<string> keys, Tier tier)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT MIN(ts_start) FROM buckets WHERE tier = $t AND sensor_id = $s;";
        cmd.Parameters.AddWithValue("$t", (int)tier);
        var sensor = cmd.Parameters.Add("$s", SqliteType.Integer);
        long? first = null;
        foreach (var id in keys.Select(SensorId).OfType<long>())
        {
            sensor.Value = id;
            if (cmd.ExecuteScalar() is long at && !(at >= first))
                first = at;
        }
        return first;
    }

    public long? EarliestTimestamp()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        // One index seek per sensor and tier; a plain MIN(ts_start) would scan the whole table.
        cmd.CommandText = $"""
            SELECT MIN(first) FROM (
                SELECT (SELECT MIN(b.ts_start) FROM buckets b WHERE b.tier = t.tier AND b.sensor_id = s.id) AS first
                FROM sensors s CROSS JOIN (SELECT {(int)Tier.Fine} AS tier UNION ALL SELECT {(int)Tier.History} UNION ALL SELECT {(int)Tier.Long}) t);
            """;
        return cmd.ExecuteScalar() is long v ? v : null;
    }

    // ---------------------------------------------------------------- events

    public long AddEvent(EventRecord e)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO events(ts, kind, severity, sensor_key, value, message)
            VALUES($ts, $k, $sev, $sk, $v, $m) RETURNING id;
            """;
        cmd.Parameters.AddWithValue("$ts", e.TimestampMs);
        cmd.Parameters.AddWithValue("$k", e.Kind);
        cmd.Parameters.AddWithValue("$sev", (int)e.Severity);
        cmd.Parameters.AddWithValue("$sk", (object?)e.SensorKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$v", (object?)e.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$m", e.Message);
        return (long)cmd.ExecuteScalar()!;
    }

    public IReadOnlyList<EventRecord> QueryEvents(long fromMs, long toMs, Severity minSeverity = Severity.Info,
        string? sensorKey = null, int limit = 5000)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT id, ts, kind, severity, sensor_key, value, message FROM events
            WHERE ts >= $from AND ts <= $to AND severity >= $sev {(sensorKey != null ? "AND sensor_key = $sk" : "")}
            ORDER BY ts DESC LIMIT $lim;
            """;
        cmd.Parameters.AddWithValue("$from", fromMs);
        cmd.Parameters.AddWithValue("$to", toMs);
        cmd.Parameters.AddWithValue("$sev", (int)minSeverity);
        cmd.Parameters.AddWithValue("$lim", limit);
        if (sensorKey != null)
            cmd.Parameters.AddWithValue("$sk", sensorKey);
        using var r = cmd.ExecuteReader();
        var list = new List<EventRecord>();
        while (r.Read())
        {
            list.Add(new EventRecord(r.GetInt64(0), r.GetInt64(1), r.GetString(2), (Severity)r.GetInt32(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetDouble(5), r.GetString(6)));
        }
        return list;
    }

    // ---------------------------------------------------------------- sessions

    public long InsertSession(string process, long startMs, LlmSessionSummary summary)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO llm_sessions(process, start_ts, end_ts, summary_json) VALUES($p, $s, NULL, $j) RETURNING id;";
        cmd.Parameters.AddWithValue("$p", process);
        cmd.Parameters.AddWithValue("$s", startMs);
        cmd.Parameters.AddWithValue("$j", JsonSerializer.Serialize(summary));
        return (long)cmd.ExecuteScalar()!;
    }

    public void UpdateSession(long id, long? endMs, LlmSessionSummary summary)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE llm_sessions SET end_ts=$e, summary_json=$j WHERE id=$id;";
        cmd.Parameters.AddWithValue("$e", (object?)endMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$j", JsonSerializer.Serialize(summary));
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Closes sessions left open by a crash, using the last summary update as the end time.</summary>
    public int CloseOrphanedSessions()
    {
        var open = QuerySessions(0, long.MaxValue).Where(s => s.EndMs == null).ToList();
        foreach (var s in open)
        {
            var end = Math.Max(s.Summary.EndMs, s.StartMs);
            UpdateSession(s.Id, end, s.Summary);
        }
        return open.Count;
    }

    public IReadOnlyList<LlmSessionRecord> QuerySessions(long fromMs, long toMs)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id, process, start_ts, end_ts, summary_json FROM llm_sessions
            WHERE start_ts <= $to AND COALESCE(end_ts, $to) >= $from
            ORDER BY start_ts DESC;
            """;
        cmd.Parameters.AddWithValue("$from", fromMs);
        cmd.Parameters.AddWithValue("$to", toMs);
        using var r = cmd.ExecuteReader();
        var list = new List<LlmSessionRecord>();
        while (r.Read())
        {
            var summary = JsonSerializer.Deserialize<LlmSessionSummary>(r.GetString(4)) ?? new LlmSessionSummary();
            list.Add(new LlmSessionRecord(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetInt64(3), summary));
        }
        return list;
    }

    // ---------------------------------------------------------------- models

    public void AddReply(GenerationStat g)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO llm_replies(ts, runtime, model_id, prompt_tokens, output_tokens, tokens_per_s, first_token_s, total_s, context_tokens)
            VALUES($ts, $r, $m, $p, $o, $tps, $f, $t, $c);
            """;
        cmd.Parameters.AddWithValue("$ts", g.TimestampMs);
        cmd.Parameters.AddWithValue("$r", g.Runtime);
        cmd.Parameters.AddWithValue("$m", g.ModelId);
        cmd.Parameters.AddWithValue("$c", (object?)g.ContextTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$p", g.PromptTokens);
        cmd.Parameters.AddWithValue("$o", g.OutputTokens);
        cmd.Parameters.AddWithValue("$tps", g.TokensPerSecond);
        cmd.Parameters.AddWithValue("$f", (object?)g.FirstTokenSeconds ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", (object?)g.TotalSeconds ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Speed per model. Rates are weighted by tokens, so a two-word reply doesn't count as much as an essay.</summary>
    public IReadOnlyDictionary<string, ModelSpeed> QueryModelSpeeds()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT model_id, COUNT(*), SUM(prompt_tokens), SUM(output_tokens),
                   SUM(output_tokens) / NULLIF(SUM(output_tokens / tokens_per_s), 0), AVG(first_token_s), MAX(ts)
            FROM llm_replies GROUP BY model_id;
            """;
        using var r = cmd.ExecuteReader();
        var result = new Dictionary<string, ModelSpeed>();
        while (r.Read())
        {
            result[r.GetString(0)] = new ModelSpeed(r.GetString(0), r.GetInt32(1), r.GetInt64(2), r.GetInt64(3),
                r.IsDBNull(4) ? null : r.GetDouble(4), r.IsDBNull(5) ? null : r.GetDouble(5), r.GetInt64(6));
        }
        return result;
    }

    /// <summary>Replies for which the size of the conversation is known, oldest first.</summary>
    public IReadOnlyList<Insights.ReplyRow> QueryReplies()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT ts, runtime, model_id, output_tokens, tokens_per_s, context_tokens FROM llm_replies WHERE context_tokens IS NOT NULL ORDER BY ts;";
        using var r = cmd.ExecuteReader();
        var list = new List<Insights.ReplyRow>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetDouble(4), r.GetInt32(5)));
        return list;
    }

    /// <summary>Power, temperature and fan over the same stretches of time: hourly rows, then the finer ones from where they start.</summary>
    public IReadOnlyList<Insights.HeatRow> QueryHeat(long fromMs)
    {
        if (SensorId(SensorKeys.GpuPower) is not { } power || SensorId(SensorKeys.GpuTempCore) is not { } core)
            return Array.Empty<Insights.HeatRow>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT p.ts_start, p.interval_s, p.avg, t.avg, f.min FROM buckets p
            JOIN buckets t ON t.tier = p.tier AND t.sensor_id = $t AND t.ts_start = p.ts_start
            LEFT JOIN buckets f ON f.tier = p.tier AND f.sensor_id = $f AND f.ts_start = p.ts_start
            WHERE p.sensor_id = $p AND p.ts_start >= $from AND (p.tier = {(int)Tier.History} OR (p.tier = {(int)Tier.Long} AND p.ts_start + p.interval_s * 1000 <=
                COALESCE((SELECT MIN(ts_start) FROM buckets WHERE tier = {(int)Tier.History} AND sensor_id = $p), $max)))
            ORDER BY p.ts_start;
            """;
        cmd.Parameters.AddWithValue("$p", power);
        cmd.Parameters.AddWithValue("$t", core);
        cmd.Parameters.AddWithValue("$f", SensorId(SensorKeys.GpuFanPct) ?? -1);
        cmd.Parameters.AddWithValue("$from", fromMs);
        cmd.Parameters.AddWithValue("$max", long.MaxValue);
        using var r = cmd.ExecuteReader();
        var list = new List<Insights.HeatRow>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), r.GetInt32(1), r.GetDouble(2), r.GetDouble(3), r.IsDBNull(4) ? null : r.GetDouble(4)));
        return list;
    }

    public void SaveFootprint(ModelFootprint f)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO model_footprints(model_id, context, vram_gb, ts) VALUES($m, $c, $v, $ts)
            ON CONFLICT(model_id, context) DO UPDATE SET vram_gb = excluded.vram_gb, ts = excluded.ts;
            """;
        cmd.Parameters.AddWithValue("$m", f.ModelId);
        cmd.Parameters.AddWithValue("$c", f.Context);
        cmd.Parameters.AddWithValue("$v", f.VramGb);
        cmd.Parameters.AddWithValue("$ts", f.TimestampMs);
        cmd.ExecuteNonQuery();
    }

    /// <summary>The most recent measurement for each model.</summary>
    public IReadOnlyDictionary<string, ModelFootprint> QueryFootprints()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT model_id, context, vram_gb, ts FROM model_footprints ORDER BY ts;";
        using var r = cmd.ExecuteReader();
        var result = new Dictionary<string, ModelFootprint>();
        while (r.Read())
            result[r.GetString(0)] = new ModelFootprint(r.GetString(0), r.GetInt64(1), r.GetDouble(2), r.GetInt64(3));
        return result;
    }

    // ---------------------------------------------------------------- retention

    internal int ExecuteNonQuery(string sql, params (string Name, object Value)[] parameters)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value);
        return cmd.ExecuteNonQuery();
    }

    public long FileSizeBytes()
    {
        long total = 0;
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var f = new FileInfo(Path + suffix);
            if (f.Exists)
                total += f.Length;
        }
        return total;
    }
}
