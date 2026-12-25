using System.Text.Json.Serialization;
using RigWatch.Core.Model;

namespace RigWatch.Core.Settings;

/// <summary>What one place, a phone or a Discord channel, is sent.</summary>
public abstract class AlertChannel
{
    public bool Enabled { get; set; }
    public bool Critical { get; set; } = true;
    public bool Warnings { get; set; }

    /// <summary>A recap each time an LLM session ends.</summary>
    public bool SessionRecaps { get; set; }

    /// <summary>Off by default: a computer's name can say more about its owner than a shared channel should know.</summary>
    public bool ShowPcName { get; set; }

    public bool Wants(Severity severity) =>
        Enabled && (severity == Severity.Critical ? Critical : severity == Severity.Warning && Warnings);
}

public sealed class PhoneAlerts : AlertChannel
{
    /// <summary>An ntfy topic name (sent via ntfy.sh) or a full topic URL on any ntfy server.</summary>
    public string Topic { get; set; } = "";
}

public sealed class DiscordAlerts : AlertChannel
{
    /// <summary>Works like a password: anyone who has it can post to the channel.</summary>
    public string WebhookUrl { get; set; } = "";

    /// <summary>Sessions shorter than this get no recap; 0 sends them all.</summary>
    public double RecapMinMinutes { get; set; }

    public ScheduledUpdates Updates { get; set; } = new();
}

/// <summary>A report posted to Discord every so often, whether or not anything went wrong.</summary>
public sealed class ScheduledUpdates
{
    /// <summary>Discord takes about 30 messages a minute from a webhook; this leaves room for the alerts.</summary>
    public const int MinSeconds = 10;
    public const int MaxSeconds = 30 * 86_400;

    public bool Enabled { get; set; }
    public int EverySeconds { get; set; } = 4 * 3600;

    public bool Readings { get; set; } = true;
    public bool Highs { get; set; } = true;
    public bool Sessions { get; set; } = true;
    public bool Energy { get; set; } = true;
    public bool Alerts { get; set; } = true;

    /// <summary>Stay quiet when no model ran since the last update.</summary>
    public bool OnlyAfterUse { get; set; }

    /// <summary>Rewrite the last update instead of posting another message.</summary>
    public bool ReplaceLast { get; set; }

    [JsonIgnore]
    public bool HasContent => Readings || Highs || Sessions || Energy || Alerts;

    public static int Clamp(double seconds) => (int)Math.Clamp(double.IsFinite(seconds) ? seconds : 0, MinSeconds, MaxSeconds);
}

/// <summary>Alerts sent away from this PC.</summary>
public sealed class RemoteAlertSettings
{
    public PhoneAlerts Phone { get; set; } = new();
    public DiscordAlerts Discord { get; set; } = new();

    // Before 2.2 the phone and Discord shared these. They are read once, moved into the two above, and no longer written.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] internal bool? Enabled { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] internal string? Ntfy { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] internal string? DiscordWebhookUrl { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] internal Severity? MinSeverity { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] internal bool? SessionSummaries { get; set; }

    internal void Normalize()
    {
        Phone ??= new();
        Discord ??= new();
        Discord.Updates ??= new();
        Phone.Topic = Phone.Topic?.Trim() ?? "";
        Discord.WebhookUrl = Discord.WebhookUrl?.Trim() ?? "";

        if (Enabled != null || Ntfy != null || DiscordWebhookUrl != null || MinSeverity != null || SessionSummaries != null)
        {
            if (Phone.Topic.Length == 0)
                Phone.Topic = Ntfy?.Trim() ?? "";
            if (Discord.WebhookUrl.Length == 0)
                Discord.WebhookUrl = DiscordWebhookUrl?.Trim() ?? "";
            foreach (var (channel, address) in new (AlertChannel, string)[] { (Phone, Phone.Topic), (Discord, Discord.WebhookUrl) })
            {
                channel.Enabled = Enabled == true && address.Length > 0;
                channel.Critical = true;
                channel.Warnings = (MinSeverity ?? Severity.Critical) != Severity.Critical;
                channel.SessionRecaps = SessionSummaries == true;
            }
            (Enabled, Ntfy, DiscordWebhookUrl, MinSeverity, SessionSummaries) = (null, null, null, null, null);
        }

        Discord.RecapMinMinutes = double.IsFinite(Discord.RecapMinMinutes) ? Math.Clamp(Discord.RecapMinMinutes, 0, 1440) : 0;
        Discord.Updates.EverySeconds = ScheduledUpdates.Clamp(Discord.Updates.EverySeconds);
        if (!Discord.Updates.HasContent)
            Discord.Updates.Readings = true;
    }
}
