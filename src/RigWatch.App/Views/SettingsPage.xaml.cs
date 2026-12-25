using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using RigWatch.Core.Model;
using RigWatch.Core.Platform;
using RigWatch.Core.Rules;
using RigWatch.Core.Settings;
using RigWatch.Core.Storage;

namespace RigWatch.App.Views;

public partial class SettingsPage : UserControl
{
    public static readonly Severity[] Severities = { Severity.Info, Severity.Warning, Severity.Critical };
    private const string CustomLabel = "Custom…";

    private static readonly (string Name, int Percent)[] OverlaySizes = { ("Small", 85), ("Medium", 100), ("Large", 130), ("Extra large", 170) };

    private List<AlertRule> _rules = new();
    private (double? Left, double? Top)? _overlayPosition;

    public SettingsPage()
    {
        InitializeComponent();
        for (var s = 1; s <= 5; s++)
            PollCombo.Items.Add(s == 1 ? "1 second" : $"{s} seconds");
        foreach (var m in AppSettings.HistoryIntervalPresets)
            IntervalCombo.Items.Add(m == 1 ? "1 minute" : $"{m} minutes");
        IntervalCombo.Items.Add(CustomLabel);
        foreach (var key in OverlaySettings.Choices)
            OverlayChoices.Children.Add(new CheckBox { Content = OverlayWindow.Label(key), Tag = key, MinWidth = 130 });
        foreach (var (name, _) in OverlaySizes)
            OverlaySize.Items.Add(name);
        Load();
        // The tray icon and the overlay's own menu change these too; saving this page must not undo that.
        AppServices.Current.SettingsChanged += () =>
        {
            OverlayToggle.IsChecked = AppServices.Current.Settings.Overlay.Enabled;
            OverlayClickCheck.IsChecked = AppServices.Current.Settings.Overlay.ClickThrough;
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
                return;
            UpdateInfo();
            ShowAvailableRules();
        };
    }

    private void Load()
    {
        var s = AppServices.Current.Settings;
        PollCombo.SelectedIndex = s.PollSeconds - 1;
        var preset = Array.IndexOf(AppSettings.HistoryIntervalPresets, s.HistoryIntervalMinutes);
        IntervalCombo.SelectedIndex = preset >= 0 ? preset : IntervalCombo.Items.Count - 1;
        CustomIntervalBox.Text = s.HistoryIntervalMinutes.ToString(CultureInfo.InvariantCulture);
        FineDaysBox.Text = s.FineRetentionDays.ToString(CultureInfo.InvariantCulture);
        HistoryDaysBox.Text = s.HistoryRetentionDays.ToString(CultureInfo.InvariantCulture);
        LongDaysBox.Text = s.LongRetentionDays.ToString(CultureInfo.InvariantCulture);
        _rules = s.AlertRules.Select(r => r.Clone()).ToList();
        ShowAvailableRules();
        ToastCheck.IsChecked = s.ToastNotifications;
        RemoteToggle.IsChecked = s.RemoteAlerts.Enabled;
        NtfyBox.Text = s.RemoteAlerts.Ntfy;
        DiscordBox.Text = s.RemoteAlerts.DiscordWebhookUrl;
        RemoteSeverityCombo.SelectedIndex = s.RemoteAlerts.MinSeverity == Severity.Critical ? 0 : 1;
        RemoteResultText.Text = "";
        SessionSummaryCheck.IsChecked = s.RemoteAlerts.SessionSummaries;
        SpeedCheck.IsChecked = s.ReadTokenSpeed;
        LoadOverlay(s.Overlay);
        CurrencyBox.Text = s.CurrencySymbol;
        PriceBox.Text = s.ElectricityPrice.ToString("0.####", CultureInfo.CurrentCulture);
        LmStudioUrlBox.Text = s.LmStudioUrl;
        OllamaUrlBox.Text = s.OllamaUrl;
        ProcessesBox.Text = string.Join(Environment.NewLine, s.LlmProcesses);
        CpuToggle.IsChecked = s.CpuSensorsEnabled;
        StartWithWindowsCheck.IsChecked = SystemIntegration.GetStartWithWindows();
        StartMinimizedCheck.IsChecked = s.StartMinimized;
        SavedText.Text = "";
        UpdateInfo();
    }

    private void UpdateInfo()
    {
        var services = AppServices.Current;
        var db = services.Monitor.Db;
        var earliest = db.EarliestTimestamp();
        DbInfoText.Text = $"Database: {db.FileSizeBytes() / 1024.0 / 1024.0:0.0} MB"
                          + (earliest is { } e ? $"  ·  data since {TimeUtil.ToLocal(e):MMM d, yyyy}" : "");

        var pawn = SystemIntegration.IsPawnIoInstalled() ? "PawnIO is installed" : "PawnIO is not installed (run setup.ps1)";
        var elevated = SystemIntegration.IsElevated() ? "running as administrator" : "not running as administrator";
        var active = services.Monitor.CpuSensorsActive ? "CPU sensors are active" : "CPU sensors are inactive";
        CpuStatusText.Text = $"{pawn}  ·  {elevated}  ·  {active}";
        ElevateButton.Visibility = SystemIntegration.IsElevated() ? Visibility.Collapsed : Visibility.Visible;
        PathsText.Text = $"Data: {db.Path}\nSettings: {SettingsStore.DefaultPath}";
    }

    /// <summary>
    /// Lists only rules whose sensors this PC reports (e.g. no hotspot on RTX 50 cards, no CPU temperature while
    /// CPU sensors are off). Hidden rules are kept and saved unchanged.
    /// </summary>
    private void ShowAvailableRules()
    {
        var live = AppServices.Current.Monitor.Latest?.Values;
        if (NewRuleSensor.Items.Count == 0)
        {
            NewRuleSensor.ItemsSource = AppServices.Current.Monitor.Sensors.Values
                .Where(s => live?.ContainsKey(s.Key) == true && !SensorKeys.IsInternal(s.Key) && s.Category is not (SensorCategory.Flag or SensorCategory.Info))
                .OrderBy(s => s.Name)
                .Select(s => new { s.Key, Name = s.Unit.Length > 0 ? $"{s.Name} ({s.Unit})" : s.Name })
                .ToList();
            NewRuleSensor.SelectedIndex = 0;
        }

        // LLM readings only exist while a model is loaded, which doesn't mean they are unsupported.
        bool Available(AlertRule r) => live == null || r.SensorKey == SensorKeys.LlmIdleMinutes
            || (live.ContainsKey(r.SensorKey) && (r.SecondaryKey == null || live.ContainsKey(r.SecondaryKey)));

        RulesList.ItemsSource = _rules.Where(Available).ToList();
        var hidden = _rules.Where(r => !Available(r)).Select(r => r.Name).ToList();
        HiddenRulesText.Text = hidden.Count == 0 ? ""
            : $"Hidden because this PC doesn't report the sensor: {string.Join(", ", hidden)}.";
        HiddenRulesText.Visibility = hidden.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void LoadOverlay(OverlaySettings o)
    {
        OverlayToggle.IsChecked = o.Enabled;
        foreach (CheckBox box in OverlayChoices.Children)
            box.IsChecked = o.Keys.Contains((string)box.Tag);
        OverlayOpacity.Value = o.Opacity;
        ShowOverlayOpacity();
        // The closest size, in case the file was edited by hand.
        OverlaySize.SelectedIndex = Array.IndexOf(OverlaySizes, OverlaySizes.MinBy(x => Math.Abs(x.Percent - o.Scale)));
        OverlayClickCheck.IsChecked = o.ClickThrough;
        _overlayPosition = null;
    }

    private void ReadOverlay(OverlaySettings o)
    {
        o.Enabled = OverlayToggle.IsChecked == true;
        o.Keys = OverlayChoices.Children.Cast<CheckBox>().Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToList();
        o.Opacity = (int)OverlayOpacity.Value;
        o.Scale = OverlaySizes[Math.Max(0, OverlaySize.SelectedIndex)].Percent;
        o.ClickThrough = OverlayClickCheck.IsChecked == true;
        if (_overlayPosition is { } position)
            (o.Left, o.Top) = position;
    }

    private void OnOverlayOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => ShowOverlayOpacity();

    private void ShowOverlayOpacity()
    {
        if (OverlayOpacityText != null)
            OverlayOpacityText.Text = $"Background: {OverlayOpacity.Value:0}% solid";
    }

    private void OnResetOverlay(object sender, RoutedEventArgs e)
    {
        _overlayPosition = (null, null);
        SavedText.Text = "Press Save to move the overlay back to the top right corner.";
    }

    private RemoteAlertSettings ReadRemoteSettings() => new()
    {
        Enabled = RemoteToggle.IsChecked == true,
        Ntfy = NtfyBox.Text.Trim(),
        DiscordWebhookUrl = DiscordBox.Text.Trim(),
        MinSeverity = RemoteSeverityCombo.SelectedIndex == 1 ? Severity.Warning : Severity.Critical,
        SessionSummaries = SessionSummaryCheck.IsChecked == true,
    };

    private async void OnTestRemote(object sender, RoutedEventArgs e)
    {
        TestRemoteButton.IsEnabled = false;
        RemoteResultText.Text = "Sending…";
        RemoteResultText.Text = await AppServices.Current.Monitor.Notifier.SendTestAsync(ReadRemoteSettings());
        TestRemoteButton.IsEnabled = true;
    }

    private void OnIntervalChanged(object sender, SelectionChangedEventArgs e) =>
        CustomIntervalPanel.Visibility = IntervalCombo.SelectedItem as string == CustomLabel ? Visibility.Visible : Visibility.Collapsed;

    private static int ParseInt(string text, int fallback, int min, int max) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var v) ? Math.Clamp(v, min, max) : fallback;

    /// <summary>Empty resets to the default address; anything that isn't a web address is ignored.</summary>
    private static string ReadUrl(string text, string fallback)
    {
        text = text.Trim();
        return text.Length == 0 || (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") ? text : fallback;
    }

    private void OnAddRule(object sender, RoutedEventArgs e)
    {
        if (NewRuleSensor.SelectedValue is not string key)
            return;
        var services = AppServices.Current;
        var current = services.Monitor.Latest?.Get(key) ?? 0;
        _rules.Add(new AlertRule
        {
            Name = $"{services.DisplayName(key)} high",
            SensorKey = key,
            // A starting point above the current reading, so a new alert doesn't fire straight away.
            Threshold = Math.Round(services.Unit(key) == "%" ? Math.Min(95, current + 20) : current * 1.25 + 1),
            SustainSeconds = 30,
            Custom = true,
        });
        ShowAvailableRules();
        SavedText.Text = "Alert added. Set its threshold, then press Save.";
    }

    private void OnDeleteRule(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AlertRule { Custom: true } rule })
            return;
        _rules.Remove(rule);
        ShowAvailableRules();
        SavedText.Text = "Alert removed. Press Save to keep the change.";
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        var services = AppServices.Current;
        var old = services.Settings;
        var s = old.Clone();

        s.PollSeconds = PollCombo.SelectedIndex + 1;
        s.HistoryIntervalMinutes = IntervalCombo.SelectedIndex < AppSettings.HistoryIntervalPresets.Length
            ? AppSettings.HistoryIntervalPresets[IntervalCombo.SelectedIndex]
            : ParseInt(CustomIntervalBox.Text, old.HistoryIntervalMinutes, 1, 24 * 60);
        s.FineRetentionDays = ParseInt(FineDaysBox.Text, old.FineRetentionDays, 1, 365);
        s.HistoryRetentionDays = ParseInt(HistoryDaysBox.Text, old.HistoryRetentionDays, 1, 3650);
        s.LongRetentionDays = ParseInt(LongDaysBox.Text, old.LongRetentionDays, 1, 36500);
        s.AlertRules = _rules.Select(r => r.Clone()).ToList();
        s.ToastNotifications = ToastCheck.IsChecked == true;
        s.RemoteAlerts = ReadRemoteSettings();
        s.ReadTokenSpeed = SpeedCheck.IsChecked == true;
        ReadOverlay(s.Overlay);
        s.CurrencySymbol = CurrencyBox.Text;
        if (double.TryParse(PriceBox.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var price))
            s.ElectricityPrice = price;
        s.LmStudioUrl = ReadUrl(LmStudioUrlBox.Text, old.LmStudioUrl);
        s.OllamaUrl = ReadUrl(OllamaUrlBox.Text, old.OllamaUrl);
        s.LlmProcesses = ProcessesBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        s.CpuSensorsEnabled = CpuToggle.IsChecked == true;
        s.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
        s.StartMinimized = StartMinimizedCheck.IsChecked == true;
        s.Normalize();

        try
        {
            SystemIntegration.SetStartWithWindows(s.StartWithWindows);
        }
        catch (Exception ex)
        {
            SavedText.Text = $"Could not update startup entry: {ex.Message}";
        }

        services.UpdateSettings(s);
        SavedText.Text = $"Saved at {DateTime.Now:HH:mm:ss}";
        Load();
        SavedText.Text = $"Saved at {DateTime.Now:HH:mm:ss}";

        var needsRestart = s.CpuSensorsEnabled != old.CpuSensorsEnabled
                           && (s.CpuSensorsEnabled ? !services.Monitor.CpuSensorsActive : services.Monitor.CpuSensorsActive);
        if (!needsRestart)
            return;

        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Restart RigWatch",
            Content = s.CpuSensorsEnabled
                ? "CPU and board sensors need RigWatch to restart as administrator. Restart now?"
                : "RigWatch needs to restart to stop reading CPU and board sensors. Restart now?",
            PrimaryButtonText = "Restart",
            CloseButtonText = "Later",
        };
        if (await box.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary)
        {
            var app = (App)Application.Current;
            if (s.CpuSensorsEnabled)
                app.RestartElevated();
            else
                app.Restart();
        }
    }

    private void OnRevert(object sender, RoutedEventArgs e) => Load();

    private void OnCleanup(object sender, RoutedEventArgs e)
    {
        var services = AppServices.Current;
        var result = Retention.Apply(services.Monitor.Db, services.Settings.Retention, TimeUtil.NowMs());
        services.Loader.Invalidate();
        UpdateInfo();
        SavedText.Text = $"Cleanup: rolled up {result.RolledUp}, removed {result.FineDeleted + result.HistoryDeleted + result.LongDeleted} rows";
    }

    private void OnRestartElevated(object sender, RoutedEventArgs e) => ((App)Application.Current).RestartElevated();

    private void OnCopyUninstall(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText("winget uninstall namazso.PawnIO");
        SavedText.Text = "Copied: winget uninstall namazso.PawnIO";
    }
}
