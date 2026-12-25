using System.Net;
using System.Text.Json;
using RigWatch.Core.Model;
using RigWatch.Core.Notifications;
using RigWatch.Core.Sampling;
using RigWatch.Core.Settings;
using RigWatch.Core.Storage;
using Xunit;

namespace RigWatch.Core.Tests;

public sealed class RemoteAlertTests : IDisposable
{
    private const string Hook = "https://discord.com/api/webhooks/123456789012345678/abc-DEF_123";
    private const long Hour = 3_600_000;

    private readonly string _dir = Directory.CreateTempSubdirectory("rigwatch-test").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private AppSettings LoadJson(string json)
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, json);
        return SettingsStore.Load(path);
    }

    /// <summary>Stands in for Discord and remembers what it was sent.</summary>
    private sealed class FakeDiscord : HttpMessageHandler
    {
        public readonly List<(string Method, string Url, string Body)> Sent = new();
        public readonly Queue<HttpStatusCode> Next = new();
        public bool Offline;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Offline)
                throw new HttpRequestException("no route to host");
            lock (Sent)
                Sent.Add((request.Method.Method, request.RequestUri!.ToString(), request.Content!.ReadAsStringAsync(ct).Result));
            await Task.Yield();
            var response = new HttpResponseMessage(Next.Count > 0 ? Next.Dequeue() : HttpStatusCode.OK) { Content = new StringContent("""{"id":"777"}""") };
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                response.Headers.RetryAfter = new(TimeSpan.FromMilliseconds(1));
            return response;
        }
    }

    // ---------------------------------------------------------------- settings from before 2.2

    [Fact]
    public void Old_alert_settings_move_to_both_tabs_and_are_written_in_the_new_form()
    {
        var s = LoadJson("""{"RemoteAlerts":{"Enabled":true,"Ntfy":"","DiscordWebhookUrl":"HOOK","MinSeverity":"Critical","SessionSummaries":true}}""".Replace("HOOK", Hook));
        var d = s.RemoteAlerts.Discord;
        Assert.Equal((true, Hook, true, false, true), (d.Enabled, d.WebhookUrl, d.Critical, d.Warnings, d.SessionRecaps));
        Assert.False(d.Updates.Enabled);
        Assert.False(s.RemoteAlerts.Phone.Enabled); // had no topic

        var path = Path.Combine(_dir, "settings.json");
        SettingsStore.Save(s, path);
        Assert.DoesNotContain("DiscordWebhookUrl", File.ReadAllText(path));
        var again = SettingsStore.Load(path).RemoteAlerts.Discord;
        Assert.Equal((true, Hook, true), (again.Enabled, again.WebhookUrl, again.SessionRecaps));
        Assert.Equal(Hook, s.Clone().RemoteAlerts.Discord.WebhookUrl);
    }

    [Theory]
    [InlineData("""{"Enabled":false,"Ntfy":"topic","DiscordWebhookUrl":"","MinSeverity":"Warning","SessionSummaries":false}""", false, true)]
    [InlineData("""{"Enabled":true,"Ntfy":"topic","MinSeverity":"Warning"}""", true, true)]
    [InlineData("""{"Enabled":true,"Ntfy":"topic"}""", true, false)]
    public void Old_phone_settings_keep_their_switch_and_severity(string json, bool enabled, bool warnings)
    {
        var phone = LoadJson("{\"RemoteAlerts\":" + json + "}").RemoteAlerts.Phone;
        Assert.Equal(("topic", enabled, warnings), (phone.Topic, phone.Enabled, phone.Warnings));
    }

    [Fact]
    public void Turning_everything_off_in_the_new_settings_sticks()
    {
        var s = LoadJson("""{"RemoteAlerts":{"Discord":{"Enabled":true,"Critical":false,"Warnings":false}}}""");
        Assert.False(s.RemoteAlerts.Discord.Wants(Severity.Critical));
        Assert.False(LoadJson("{}").RemoteAlerts.Discord.Enabled);
        Assert.False(LoadJson("""{"RemoteAlerts":null}""").RemoteAlerts.Phone.Enabled);
    }

    // ---------------------------------------------------------------- electricity

    [Theory]
    [InlineData("{}", "US", 0.1822, "$")]
    [InlineData("""{"ElectricityPrice":0.17}""", "US", 0.1822, "$")]                             // never changed
    [InlineData("""{"ElectricityPrice":0.31}""", "", 0.31, "$")]                                 // typed in
    [InlineData("""{"ElectricityPrice":0.17,"CurrencySymbol":"€"}""", "", 0.17, "€")]
    [InlineData("""{"ElectricityPrice":0,"ElectricityState":""}""", "", 0, "$")]
    [InlineData("""{"ElectricityPrice":0.17,"ElectricityState":""}""", "", 0.17, "$")]           // really pays 17 cents
    [InlineData("""{"ElectricityPrice":0.01,"ElectricityState":"tx"}""", "TX", 0.1603, "$")]     // follows an updated table
    [InlineData("""{"ElectricityPrice":0.5,"ElectricityState":"ZZ"}""", "", 0.5, "$")]
    public void Electricity_price_follows_the_state_or_stays_your_own(string json, string state, double price, string currency)
    {
        var s = LoadJson(json);
        Assert.Equal((state, price, currency), (s.ElectricityState, s.ElectricityPrice, s.CurrencySymbol));
    }

    [Fact]
    public void Every_state_is_listed_once()
    {
        Assert.Equal(52, ElectricityPrices.All.Select(p => p.Code).Distinct().Count()); // 50 states, DC and the average
        Assert.All(ElectricityPrices.All, p => Assert.InRange(p.PerKwh, 0.10, 0.60));
    }

    // ---------------------------------------------------------------- sending

    [Theory]
    [InlineData(Hook, true)]
    [InlineData("https://canary.discord.com/api/v10/webhooks/1/a?thread_id=5", true)]
    [InlineData("http://discord.com/api/webhooks/1/a", false)]
    [InlineData("https://discord.com.evil.example/api/webhooks/1/a", false)]
    [InlineData("https://evil.example/?https://discord.com/api/webhooks/1/a", false)]
    [InlineData("https://discord.com/channels/1/2", false)]
    public void Only_discord_webhooks_are_accepted(string url, bool ok) =>
        Assert.Equal(ok, RemoteNotifier.Problem(new DiscordAlerts { WebhookUrl = url }) == null);

    [Fact]
    public async Task Failures_are_explained_without_showing_the_address()
    {
        var fake = new FakeDiscord();
        var notifier = new RemoteNotifier(fake);
        var settings = new DiscordAlerts { WebhookUrl = Hook };
        fake.Next.Enqueue(HttpStatusCode.NotFound);
        var gone = await notifier.SendTestAsync(settings);
        fake.Offline = true;
        var offline = await notifier.SendTestAsync(settings);
        Assert.Contains("no longer exists", gone);
        Assert.Contains("could not connect", offline);
        Assert.DoesNotContain("abc-DEF_123", gone + offline);

        // Told to slow down once: waits and tries again.
        fake.Offline = false;
        fake.Next.Enqueue(HttpStatusCode.TooManyRequests);
        Assert.Equal("Discord: sent", await notifier.SendTestAsync(settings));
    }

    [Fact]
    public async Task Pc_name_is_only_sent_when_asked_for()
    {
        var fake = new FakeDiscord();
        var notifier = new RemoteNotifier(fake);
        await notifier.SendTestAsync(new DiscordAlerts { WebhookUrl = Hook });
        Assert.DoesNotContain(Environment.MachineName, fake.Sent[0].Body);
        await notifier.SendTestAsync(new DiscordAlerts { WebhookUrl = Hook, ShowPcName = true });
        Assert.Contains(Environment.MachineName, fake.Sent[1].Body);
    }

    [Theory]
    [InlineData(Severity.Critical, false, 1)]
    [InlineData(Severity.Warning, false, 0)]
    [InlineData(Severity.Warning, true, 1)]
    [InlineData(Severity.Info, true, 0)]
    public async Task Alerts_respect_the_channels_choices(Severity severity, bool warnings, int expected)
    {
        var fake = new FakeDiscord();
        var s = new RemoteAlertSettings { Discord = { Enabled = true, WebhookUrl = Hook, Warnings = warnings } };
        new RemoteNotifier(fake).OnEvent(s, new EventRecord(1, 1000, EventKinds.Threshold, severity, "k", 1, "hot"), null, null);
        await Settle(fake, expected);
        Assert.Equal(expected, fake.Sent.Count);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5, 0)]
    public async Task Short_sessions_can_be_skipped(double minMinutes, int expected)
    {
        var fake = new FakeDiscord();
        var s = new RemoteAlertSettings { Discord = { Enabled = true, WebhookUrl = Hook, SessionRecaps = true, RecapMinMinutes = minMinutes } };
        new RemoteNotifier(fake).OnSessionEnded(s, new LlmSessionSummary { Process = "Ollama", Model = "a_b_c", DurationSeconds = 60 }, 0.2, "$");
        await Settle(fake, expected);
        Assert.Equal(expected, fake.Sent.Count);
        if (expected > 0)
            Assert.Contains(@"a\_b\_c", JsonDocument.Parse(fake.Sent[0].Body).RootElement.GetProperty("embeds")[0].GetProperty("description").GetString());
    }

    private static async Task Settle(FakeDiscord fake, int expected)
    {
        for (var i = 0; i < 100 && fake.Sent.Count < expected; i++)
            await Task.Delay(10);
        if (expected == 0)
            await Task.Delay(100);
    }

    // ---------------------------------------------------------------- scheduled updates

    private sealed record Rig(RigWatchDb Db, FakeDiscord Discord, List<(long From, long To)> Periods)
    {
        public bool ModelsRan = true;

        public DiscordUpdater Start(DiscordAlerts settings, long now)
        {
            var updater = new DiscordUpdater(Db, new RemoteNotifier(Discord), (from, to) =>
            {
                Periods.Add((from, to));
                return new ReportData { FromMs = from, ToMs = to, Running = ModelsRan ? new LlmSessionSummary { Process = "Ollama" } : null };
            });
            updater.Configure(settings, now, starting: true);
            return updater;
        }
    }

    private Rig NewRig() => new(new RigWatchDb(Path.Combine(_dir, "t.db")), new FakeDiscord(), new());

    private static DiscordAlerts Every(double hours, bool onlyAfterUse = false, bool replace = false) => new()
    {
        Enabled = true, WebhookUrl = Hook,
        Updates = new ScheduledUpdates { Enabled = true, EverySeconds = (int)(hours * 3600), OnlyAfterUse = onlyAfterUse, ReplaceLast = replace },
    };

    [Fact]
    public async Task Updates_go_out_on_time_and_continue_after_a_restart()
    {
        var rig = NewRig();
        var updater = rig.Start(Every(12), 1000);
        Assert.Equal(1000 + 12 * Hour, updater.NextMs);
        await updater.Tick(1000 + 12 * Hour - 1);
        Assert.Empty(rig.Periods);

        // The PC is off for the evening; the countdown carries on.
        updater = rig.Start(Every(12), 1000 + 8 * Hour);
        await updater.Tick(1000 + 12 * Hour);
        updater = rig.Start(Every(12), 1000 + 40 * Hour);
        await updater.Tick(1000 + 40 * Hour);
        await updater.Tick(1000 + 40 * Hour + 1000);
        Assert.Equal(new[] { (1000L, 1000 + 12 * Hour), (1000 + 12 * Hour, 1000 + 40 * Hour) }, rig.Periods);
        Assert.Equal(2, rig.Discord.Sent.Count);
    }

    [Fact]
    public async Task A_failed_update_is_retried_and_still_covers_the_whole_period()
    {
        var rig = NewRig();
        var updater = rig.Start(Every(4), 0 + 1);
        rig.Discord.Offline = true;
        await updater.Tick(1 + 4 * Hour);
        Assert.False(updater.Last!.Value.Result.Ok);
        await updater.Tick(1 + 4 * Hour + 30_000); // too soon to try again
        Assert.Single(rig.Periods);
        rig.Discord.Offline = false;
        await updater.Tick(1 + 4 * Hour + 60_000);
        Assert.Equal((1, 1 + 4 * Hour + 60_000), rig.Periods[^1]);
        Assert.True(updater.Last!.Value.Result.Ok);
        Assert.Equal(1 + 8 * Hour + 60_000, updater.NextMs);
    }

    [Fact]
    public async Task Changing_the_interval_restarts_the_countdown_and_off_means_off()
    {
        var rig = NewRig();
        var updater = rig.Start(Every(12), 1);
        updater.Configure(Every(1), 5 * Hour);
        Assert.Equal(6 * Hour, updater.NextMs);
        updater.Configure(Every(1), 5 * Hour + 100); // saved again without a change
        Assert.Equal(6 * Hour, updater.NextMs);
        var off = Every(1);
        off.Enabled = false;
        updater.Configure(off, 5 * Hour + 200);
        await updater.Tick(100 * Hour);
        Assert.Null(updater.NextMs);
        Assert.Empty(rig.Discord.Sent);
        // Switched on again much later: the report doesn't reach back over the time it was off.
        updater.Configure(Every(1), 200 * Hour);
        await updater.Tick(201 * Hour);
        Assert.Equal((200 * Hour, 201 * Hour), Assert.Single(rig.Periods));
    }

    [Fact]
    public async Task Quiet_periods_can_be_skipped()
    {
        var rig = NewRig();
        rig.ModelsRan = false;
        var updater = rig.Start(Every(1, onlyAfterUse: true), 1);
        await updater.Tick(1 + Hour);
        Assert.Empty(rig.Discord.Sent);
        rig.ModelsRan = true;
        await updater.Tick(1 + 2 * Hour);
        Assert.Single(rig.Discord.Sent);
    }

    [Fact]
    public async Task One_message_is_kept_up_to_date_until_someone_deletes_it()
    {
        var rig = NewRig();
        var updater = rig.Start(Every(1, replace: true), 1);
        await updater.Tick(1 + Hour);
        await updater.Tick(1 + 2 * Hour);
        rig.Discord.Next.Enqueue(HttpStatusCode.NotFound);
        await updater.Tick(1 + 3 * Hour);
        Assert.Equal(new[] { $"POST {Hook}?wait=true", $"PATCH {Hook}/messages/777", $"PATCH {Hook}/messages/777", $"POST {Hook}?wait=true" },
            rig.Discord.Sent.Select(s => $"{s.Method} {s.Url}"));
    }

    // ---------------------------------------------------------------- what an update says

    [Fact]
    public void Update_lists_what_was_chosen()
    {
        var data = new ReportData
        {
            FromMs = 0, ToMs = 4 * Hour, PricePerKwh = 0.25,
            Now = new Dictionary<string, double> { [SensorKeys.GpuTempCore] = 58.4, [SensorKeys.GpuPower] = 71 },
            Core = new RangeStats(30, 45, 74, 4 * 3600), Power = new RangeStats(15, 100, 280, 4 * 3600),
            Finished = Enumerable.Range(0, 7).Select(_ => new LlmSessionSummary
            {
                Process = "Strata", Model = "M", DurationSeconds = 600, OutputTokens = 1000, AvgTokensPerSecond = 50, EnergyWh = 20, PeakGpuCore = 74,
            }).ToList(),
            Alerts = new[] { new EventRecord(1, 5000, EventKinds.Threshold, Severity.Critical, null, null, "Memory hot") },
        };
        var all = data.Write(new ScheduledUpdates());
        Assert.Equal("RigWatch update · last 4 h", all.Title);
        string Field(string name) => all.Fields.Single(f => f.Name == name).Text;
        Assert.Contains("GPU 58 °C · 71 W", Field("Right now"));
        Assert.Contains("peaked at 74 °C, average 45 °C", Field("Since the last update"));
        Assert.StartsWith("7 finished · 1 h 10 min · 7,000 tokens", Field("LLM sessions"));
        Assert.EndsWith("and 2 more", Field("LLM sessions"));
        Assert.Equal("400 Wh ($0.10) in total\n140 Wh ($0.04) by the sessions above", Field("GPU energy"));
        Assert.Equal("1 critical\n• <t:5:t> Memory hot", Field("Alerts"));

        var only = data.Write(new ScheduledUpdates { Readings = false, Highs = false, Energy = false, Alerts = false });
        Assert.Equal("LLM sessions", Assert.Single(only.Fields).Name);
    }

    [Theory]
    [InlineData(0, "0 s")]
    [InlineData(45, "45 s")]
    [InlineData(90, "1 min 30 s")]
    [InlineData(3600, "1 h")]
    [InlineData(4.5 * 3600, "4 h 30 min")]
    [InlineData(30 * 3600, "1 d 6 h")]
    public void Durations_read_naturally(double seconds, string expected) => Assert.Equal(expected, ReportData.Duration(seconds));

    [Fact]
    public void Energy_ignores_the_time_the_pc_was_asleep()
    {
        var ring = new RingBuffer(100);
        foreach (var t in new[] { 0L, 1000, 2000, 1_200_000, 1_201_000 })
            ring.Add(t, new Dictionary<string, double> { ["p"] = 360 });
        var stats = RangeStats.For(new RigWatchDb(Path.Combine(_dir, "e.db")), ring, "p", 0, 1_202_000)!;
        Assert.Equal(34, stats.Seconds); // 1 + 1 + 30 at most across the gap + 1 + 1
        Assert.Equal(3.4, stats.WattHours, 3);
    }
}
