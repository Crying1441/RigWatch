using System.Net.Http.Json;
using System.Text;
using RigWatch.Core.Model;
using RigWatch.Core.Settings;

namespace RigWatch.Core.Notifications;

/// <summary>
/// Sends alert events to ntfy (phone push) and/or a Discord webhook. Sends happen in the background and
/// never block sampling; failures are swallowed because the event is already stored locally.
/// </summary>
public sealed class RemoteNotifier
{
    private static readonly HashSet<string> AlertKinds = new() { EventKinds.Threshold, EventKinds.Throttle, EventKinds.Trend, EventKinds.SensorLost };
    private static readonly TimeSpan RepeatGap = TimeSpan.FromMinutes(1);

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly Dictionary<string, long> _lastSent = new();

    public void OnEvent(RemoteAlertSettings settings, EventRecord e, Sample? latest, LlmSessionSummary? session)
    {
        if (!settings.Enabled || e.Severity < settings.MinSeverity || !AlertKinds.Contains(e.Kind) || !HasTarget(settings))
            return;

        // Rules already have cooldowns; this only stops a burst of related events from spamming the phone.
        var key = $"{e.Kind}|{e.SensorKey}";
        lock (_lastSent)
        {
            if (_lastSent.TryGetValue(key, out var last) && e.TimestampMs - last < RepeatGap.TotalMilliseconds)
                return;
            _lastSent[key] = e.TimestampMs;
        }

        var title = $"RigWatch {(e.Severity == Severity.Critical ? "critical" : "warning")} on {Environment.MachineName}";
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

        _ = Task.Run(() => SendAsync(settings, title, body.ToString(), e.Severity, DateTimeOffset.FromUnixTimeMilliseconds(e.TimestampMs)));
    }

    /// <summary>Sends a recap of a finished LLM session, if the user asked for them.</summary>
    public void OnSessionEnded(RemoteAlertSettings settings, LlmSessionSummary s, double pricePerKwh, string currency)
    {
        if (!settings.Enabled || !settings.SessionSummaries || !HasTarget(settings))
            return;
        var body = DescribeSession(s, pricePerKwh, currency);
        _ = Task.Run(() => SendAsync(settings, $"LLM session finished on {Environment.MachineName}", body, Severity.Info,
            DateTimeOffset.FromUnixTimeMilliseconds(s.EndMs)));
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

    /// <summary>Sends a test message to every configured target and reports what happened.</summary>
    public async Task<string> SendTestAsync(RemoteAlertSettings settings)
    {
        if (!HasTarget(settings))
            return "Add an ntfy topic or a Discord webhook URL first.";
        var results = await SendAsync(settings, $"RigWatch test from {Environment.MachineName}",
            "If you can read this, RigWatch alerts will reach you here.", Severity.Info, DateTimeOffset.Now);
        return string.Join("  ·  ", results);
    }

    private static bool HasTarget(RemoteAlertSettings s) =>
        !string.IsNullOrWhiteSpace(s.Ntfy) || !string.IsNullOrWhiteSpace(s.DiscordWebhookUrl);

    private async Task<List<string>> SendAsync(RemoteAlertSettings s, string title, string body, Severity severity, DateTimeOffset when)
    {
        var results = new List<string>();
        if (!string.IsNullOrWhiteSpace(s.Ntfy))
            results.Add(await TryAsync("ntfy", () => SendNtfyAsync(s.Ntfy.Trim(), title, body, severity)));
        if (!string.IsNullOrWhiteSpace(s.DiscordWebhookUrl))
            results.Add(await TryAsync("Discord", () => SendDiscordAsync(s.DiscordWebhookUrl.Trim(), title, body, severity, when)));
        return results;
    }

    private static async Task<string> TryAsync(string name, Func<Task<HttpResponseMessage>> send)
    {
        try
        {
            using var response = await send();
            return response.IsSuccessStatusCode ? $"{name}: sent" : $"{name}: HTTP {(int)response.StatusCode}";
        }
        catch (Exception ex)
        {
            return $"{name}: {ex.Message}";
        }
    }

    private Task<HttpResponseMessage> SendNtfyAsync(string target, string title, string body, Severity severity)
    {
        var url = target.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? target : $"https://ntfy.sh/{Uri.EscapeDataString(target)}";
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };
        request.Headers.Add("Title", title);
        request.Headers.Add("Priority", severity switch { Severity.Critical => "urgent", Severity.Warning => "high", _ => "default" });
        request.Headers.Add("Tags", severity switch { Severity.Critical => "rotating_light,thermometer", Severity.Warning => "warning,thermometer", _ => "thermometer" });
        return _http.SendAsync(request);
    }

    private Task<HttpResponseMessage> SendDiscordAsync(string url, string title, string body, Severity severity, DateTimeOffset when)
    {
        var payload = new
        {
            username = "RigWatch",
            // Model names come from files on disk; never let one ping a channel.
            allowed_mentions = new { parse = Array.Empty<string>() },
            embeds = new[]
            {
                new
                {
                    title,
                    description = body,
                    color = severity switch { Severity.Critical => 0xEF4444, Severity.Warning => 0xF59E0B, _ => 0x22D3EE },
                    timestamp = when.ToString("o"),
                },
            },
        };
        return _http.PostAsJsonAsync(url, payload);
    }
}
