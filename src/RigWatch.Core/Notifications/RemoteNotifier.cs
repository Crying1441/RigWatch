using System.Text;
using RigWatch.Core.Model;
using RigWatch.Core.Settings;

namespace RigWatch.Core.Notifications;

/// <summary>
/// Sends alerts and session recaps to ntfy (phone push) and/or a Discord webhook, each with its own choices. Sends
/// happen in the background and never block sampling; failures are swallowed because the event is already stored locally.
/// </summary>
public sealed class RemoteNotifier
{
    private static readonly HashSet<string> AlertKinds = new() { EventKinds.Threshold, EventKinds.Throttle, EventKinds.Trend, EventKinds.SensorLost };
    private static readonly TimeSpan RepeatGap = TimeSpan.FromMinutes(1);

    private readonly HttpClient _http;
    private readonly DiscordWebhook _discord;
    private readonly Dictionary<string, long> _lastSent = new();

    public RemoteNotifier() : this(new HttpClientHandler())
    {
    }

    internal RemoteNotifier(HttpMessageHandler handler)
    {
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        _discord = new DiscordWebhook(_http);
    }

    public void OnEvent(RemoteAlertSettings settings, EventRecord e, Sample? latest, LlmSessionSummary? session)
    {
        var phone = settings.Phone.Wants(e.Severity) && settings.Phone.Topic.Length > 0;
        var discord = settings.Discord.Wants(e.Severity) && DiscordWebhook.IsValid(settings.Discord.WebhookUrl);
        if (!AlertKinds.Contains(e.Kind) || !(phone || discord))
            return;

        // Rules already have cooldowns; this only stops a burst of related events from spamming the phone.
        var key = $"{e.Kind}|{e.SensorKey}";
        lock (_lastSent)
        {
            if (_lastSent.TryGetValue(key, out var last) && e.TimestampMs - last < RepeatGap.TotalMilliseconds)
                return;
            _lastSent[key] = e.TimestampMs;
        }

        var title = $"RigWatch {(e.Severity == Severity.Critical ? "critical alert" : "warning")}";
        var body = new StringBuilder(e.Message);
        if (latest != null)
        {
            var parts = new List<string>();
            if (latest.Get(SensorKeys.GpuTempCore) is { } core) parts.Add($"GPU {core:0} °C");
            if (latest.Get(SensorKeys.GpuTempMemory) is { } mem) parts.Add($"memory {mem:0} °C");
            if (latest.Get(SensorKeys.GpuPower) is { } w) parts.Add($"{w:0} W");
            if (latest.Get(SensorKeys.GpuVramUsed) is { } vram)
                parts.Add(SensorCapacity.For(SensorKeys.GpuVramUsed, latest.Values) is { } cap ? $"VRAM {vram:0.0} of {cap.Nominal:0.#} GB" : $"VRAM {vram:0.0} GB");
            if (parts.Count > 0)
                body.Append('\n').Append("Now: ").Append(string.Join(" · ", parts));
        }
        if (session != null)
            body.Append('\n').Append($"LLM session: {session.Process}{(session.Model != null ? $" ({session.Model})" : "")}, {session.DurationSeconds / 60:0} min");

        Send(phone ? settings.Phone : null, discord ? settings.Discord : null, title, body.ToString(), e.Severity, e.TimestampMs);
    }

    /// <summary>Sends a recap of a finished LLM session to whoever asked for them.</summary>
    public void OnSessionEnded(RemoteAlertSettings settings, LlmSessionSummary s, double pricePerKwh, string currency)
    {
        var phone = settings.Phone is { Enabled: true, SessionRecaps: true, Topic.Length: > 0 };
        var discord = settings.Discord is { Enabled: true, SessionRecaps: true } d && s.DurationSeconds >= d.RecapMinMinutes * 60
                      && DiscordWebhook.IsValid(d.WebhookUrl);
        Send(phone ? settings.Phone : null, discord ? settings.Discord : null, "LLM session finished", DescribeSession(s, pricePerKwh, currency),
            Severity.Info, s.EndMs);
    }

    internal static string DescribeSession(LlmSessionSummary s, double pricePerKwh, string currency)
    {
        var lines = new List<string> { $"{s.Model ?? s.Process} · {s.DurationSeconds / 60:0.#} min" };
        if (s.OutputTokens > 0)
            lines.Add($"{s.OutputTokens:N0} tokens in {s.Replies} {(s.Replies == 1 ? "reply" : "replies")} · {s.AvgTokensPerSecond:0.#} tok/s · {s.JoulesPerToken:0.0} J per token");
        var cost = pricePerKwh > 0 ? $" ({currency}{s.EnergyWh / 1000 * pricePerKwh:0.000})" : "";
        lines.Add($"{s.EnergyWh:0.#} Wh{cost} · avg {s.AvgPowerW:0} W · peak GPU {s.PeakGpuCore:0} °C · peak VRAM {s.PeakVramGb:0.0} GB");
        if (s.ThermalThrottleSeconds > 0)
            lines.Add($"Thermal throttled for {s.ThermalThrottleSeconds:0} s");
        return string.Join('\n', lines);
    }

    public async Task<string> SendTestAsync(PhoneAlerts phone) => phone.Topic.Length == 0
        ? "Add an ntfy topic first."
        : await SendPhoneAsync(phone, "RigWatch test", "If you can read this, RigWatch alerts will reach you here.", Severity.Info);

    public async Task<string> SendTestAsync(DiscordAlerts discord) => Problem(discord)
        ?? (await SendDiscordAsync(discord, "RigWatch test", "If you can read this, RigWatch alerts will reach you here.", Severity.Info, DateTimeOffset.Now)).Text;

    /// <summary>Posts a scheduled update, or rewrites the message <paramref name="replaceId"/> if it is still there.</summary>
    public async Task<SendResult> SendUpdateAsync(DiscordAlerts discord, StatusReport report, string? replaceId = null)
    {
        if (Problem(discord) is { } problem)
            return new SendResult(false, problem);
        var message = new DiscordMessage(Title(discord, report.Title), null, 0x22D3EE, report.When, report.Fields);
        if (replaceId != null && await _discord.EditAsync(discord.WebhookUrl, replaceId, message) is { Ok: true } edited)
            return edited with { MessageId = replaceId };
        return await _discord.PostAsync(discord.WebhookUrl, message, wantId: true);
    }

    /// <summary>Why nothing can be sent to this address, or null when it looks right.</summary>
    public static string? Problem(DiscordAlerts discord) => discord.WebhookUrl.Length == 0
        ? "Paste a Discord webhook address first."
        : DiscordWebhook.IsValid(discord.WebhookUrl) ? null
        : "That isn't a Discord webhook address. It starts with https://discord.com/api/webhooks/";

    private void Send(PhoneAlerts? phone, DiscordAlerts? discord, string title, string body, Severity severity, long whenMs)
    {
        if (phone != null)
            _ = Task.Run(() => SendPhoneAsync(phone, title, body, severity));
        if (discord != null)
            _ = Task.Run(() => SendDiscordAsync(discord, title, body, severity, DateTimeOffset.FromUnixTimeMilliseconds(whenMs)));
    }

    private static string Title(AlertChannel channel, string title) => channel.ShowPcName ? $"{title} on {Environment.MachineName}" : title;

    private Task<SendResult> SendDiscordAsync(DiscordAlerts discord, string title, string body, Severity severity, DateTimeOffset when) =>
        _discord.PostAsync(discord.WebhookUrl, new DiscordMessage(Title(discord, title), DiscordWebhook.Escape(body),
            severity switch { Severity.Critical => 0xEF4444, Severity.Warning => 0xF59E0B, _ => 0x22D3EE }, when));

    private async Task<string> SendPhoneAsync(PhoneAlerts phone, string title, string body, Severity severity)
    {
        try
        {
            var url = phone.Topic.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? phone.Topic : $"https://ntfy.sh/{Uri.EscapeDataString(phone.Topic)}";
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };
            request.Headers.Add("Title", Title(phone, title));
            request.Headers.Add("Priority", severity switch { Severity.Critical => "urgent", Severity.Warning => "high", _ => "default" });
            request.Headers.Add("Tags", severity switch { Severity.Critical => "rotating_light,thermometer", Severity.Warning => "warning,thermometer", _ => "thermometer" });
            using var response = await _http.SendAsync(request);
            return response.IsSuccessStatusCode ? "ntfy: sent" : $"ntfy: HTTP {(int)response.StatusCode}";
        }
        catch (Exception ex)
        {
            return $"ntfy: {ex.Message}";
        }
    }
}
