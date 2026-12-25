using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RigWatch.Core.Notifications;

/// <summary>One block of a message: a bold heading with text under it.</summary>
public sealed record MessageField(string Name, string Text);

public sealed record DiscordMessage(string Title, string? Text, int Color, DateTimeOffset When, IReadOnlyList<MessageField>? Fields = null);

/// <summary>What happened to a message, in words for the settings page.</summary>
public sealed record SendResult(bool Ok, string Text, string? MessageId = null);

/// <summary>Posts to a Discord channel through a webhook. Never puts the webhook's address in a result or an error.</summary>
internal sealed partial class DiscordWebhook(HttpClient http)
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);

    [GeneratedRegex(@"^https://(?:(?:ptb|canary)\.)?discord(?:app)?\.com/api/(?:v\d+/)?webhooks/\d+/[\w-]+/?(?:\?\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@"[\\*_~`|>\[\]#]")]
    private static partial Regex Markdown();

    public static bool IsValid(string url) => Address().IsMatch(url);

    /// <summary>Model and file names are full of underscores, which Discord would turn into italics.</summary>
    public static string Escape(string text) => Markdown().Replace(text, @"\$0");

    public Task<SendResult> PostAsync(string url, DiscordMessage message, bool wantId = false) =>
        SendAsync(HttpMethod.Post, Build(url, "", wantId ? "wait=true" : ""), message);

    /// <summary>Rewrites an earlier message. <see cref="HttpStatusCode.NotFound"/> means someone deleted it.</summary>
    public Task<SendResult> EditAsync(string url, string messageId, DiscordMessage message) =>
        SendAsync(HttpMethod.Patch, Build(url, $"/messages/{messageId}", ""), message);

    private static Uri Build(string url, string path, string query)
    {
        var u = new UriBuilder(url);
        u.Path = u.Path.TrimEnd('/') + path;
        // Keep what was already there: "?thread_id=…" posts into a thread.
        u.Query = string.Join('&', new[] { u.Query.TrimStart('?'), query }.Where(q => q.Length > 0));
        return u.Uri;
    }

    private async Task<SendResult> SendAsync(HttpMethod method, Uri uri, DiscordMessage m)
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
                    title = Cut(m.Title, 250),
                    description = Cut(m.Text ?? "", 3000),
                    color = m.Color,
                    timestamp = m.When.ToString("o"),
                    fields = (m.Fields ?? Array.Empty<MessageField>()).Select(f => new { name = Cut(f.Name, 250), value = Cut(f.Text, 1000), inline = false }),
                },
            },
        };
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                using var response = await http.SendAsync(new HttpRequestMessage(method, uri) { Content = JsonContent.Create(payload) });
                if (response.IsSuccessStatusCode)
                    return new SendResult(true, "Discord: sent", await ReadIdAsync(response));
                if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt == 0
                    && (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2)) is var wait && wait <= LongestWait)
                {
                    await Task.Delay(wait);
                    continue;
                }
                return new SendResult(false, response.StatusCode switch
                {
                    HttpStatusCode.NotFound or HttpStatusCode.Unauthorized when method == HttpMethod.Post =>
                        "Discord: this webhook no longer exists. Create a new one and paste its address.",
                    HttpStatusCode.NotFound => "Discord: the message was deleted.",
                    HttpStatusCode.TooManyRequests => "Discord: too many messages, it asked RigWatch to slow down.",
                    _ => $"Discord: HTTP {(int)response.StatusCode}",
                });
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new SendResult(false, "Discord: could not connect. Check the internet connection.");
        }
    }

    private static async Task<string?> ReadIdAsync(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.NoContent)
            return null;
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return doc.RootElement.TryGetProperty("id", out var id) ? id.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}
