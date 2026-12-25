using RigWatch.Core.Settings;
using RigWatch.Core.Storage;

namespace RigWatch.Core.Notifications;

/// <summary>
/// Posts the scheduled updates. When the last one went out is kept in the database, so "every 12 hours" also works on
/// a PC that is restarted every day. One that couldn't be sent, say because Wi-Fi wasn't back after sleep, is retried.
/// </summary>
public sealed class DiscordUpdater
{
    private const string SentKey = "discord_update_covered_until";
    private const string CountFromKey = "discord_update_count_from";
    private const long RetryMs = 60_000;
    private const int MaxRetries = 10;

    private readonly RigWatchDb _db;
    private readonly RemoteNotifier _notifier;
    private readonly Func<long, long, ReportData> _collect;
    private readonly object _lock = new();
    private DiscordAlerts _settings = new();
    private long _coveredUntilMs;
    private long _countFromMs;
    private long _retryAtMs;
    private int _retries;
    private string? _messageId;
    private bool _sending;

    public DiscordUpdater(RigWatchDb db, RemoteNotifier notifier, Func<long, long, ReportData> collect)
    {
        _db = db;
        _notifier = notifier;
        _collect = collect;
        _coveredUntilMs = db.GetNumber(SentKey) ?? 0;
        _countFromMs = db.GetNumber(CountFromKey) ?? 0;
    }

    /// <summary>What happened to the last scheduled update since RigWatch started; null before the first.</summary>
    public (long AtMs, SendResult Result)? Last { get; private set; }

    /// <summary>When the next update goes out, or null when they are off.</summary>
    public long? NextMs
    {
        get
        {
            lock (_lock)
                return !IsOn(_settings) ? null : _retryAtMs > 0 ? _retryAtMs : _countFromMs + _settings.Updates.EverySeconds * 1000L;
        }
    }

    private static bool IsOn(DiscordAlerts s) => s.Enabled && s.Updates.Enabled && RemoteNotifier.Problem(s) == null;

    /// <summary>Applies settings at start-up (<paramref name="starting"/>) or after a change, which restarts the countdown.</summary>
    public void Configure(DiscordAlerts settings, long nowMs, bool starting = false)
    {
        lock (_lock)
        {
            var old = _settings;
            _settings = settings;
            if (!IsOn(settings))
                return;
            var turnedOn = !starting && !IsOn(old) || _coveredUntilMs == 0;
            if (turnedOn)
                Save(ref _coveredUntilMs, SentKey, nowMs);
            if (turnedOn || !starting && old.Updates.EverySeconds != settings.Updates.EverySeconds)
            {
                Save(ref _countFromMs, CountFromKey, nowMs);
                (_retryAtMs, _retries) = (0, 0);
            }
            if (old.WebhookUrl != settings.WebhookUrl)
                _messageId = null;
        }
    }

    /// <summary>Called with every sample. Sends in the background when an update is due.</summary>
    public Task Tick(long nowMs)
    {
        DiscordAlerts settings;
        long fromMs;
        lock (_lock)
        {
            // A clock set back would otherwise hold updates up until it catches up.
            if (_countFromMs > nowMs)
                _countFromMs = nowMs;
            if (_sending || NextMs is not { } next || nowMs < next)
                return Task.CompletedTask;
            _sending = true;
            settings = _settings;
            fromMs = Math.Min(_coveredUntilMs, nowMs);
        }
        return Task.Run(() => SendAsync(settings, fromMs, nowMs));
    }

    private async Task SendAsync(DiscordAlerts settings, long fromMs, long nowMs)
    {
        SendResult? result = null;
        try
        {
            var report = _collect(fromMs, nowMs).Write(settings.Updates);
            if (report.ModelsRan || !settings.Updates.OnlyAfterUse)
                result = await _notifier.SendUpdateAsync(settings, report, settings.Updates.ReplaceLast ? _messageId : null);
        }
        catch (Exception ex)
        {
            result = new SendResult(false, $"The update could not be put together: {ex.Message}");
        }
        lock (_lock)
        {
            _sending = false;
            if (result != null)
                Last = (nowMs, result);
            if (result is { Ok: false } && _retries < MaxRetries)
            {
                _retries++;
                _retryAtMs = nowMs + RetryMs;
                return;
            }
            (_retryAtMs, _retries) = (0, 0);
            if (result is { Ok: true, MessageId: { } id })
                _messageId = id;
            Save(ref _countFromMs, CountFromKey, nowMs);
            // After giving up, the next update still covers the time this one should have.
            if (result is not { Ok: false })
                Save(ref _coveredUntilMs, SentKey, nowMs);
        }
    }

    /// <summary>Sends one now with the given, possibly unsaved, settings. The schedule isn't affected.</summary>
    public async Task<string> SendNowAsync(DiscordAlerts settings, long nowMs)
    {
        var report = await Task.Run(() => _collect(nowMs - settings.Updates.EverySeconds * 1000L, nowMs).Write(settings.Updates));
        return (await _notifier.SendUpdateAsync(settings, report)).Text;
    }

    private void Save(ref long field, string key, long value)
    {
        field = value;
        try
        {
            _db.SetNumber(key, value);
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            // Only matters after a restart, when the countdown would start over.
        }
    }
}
