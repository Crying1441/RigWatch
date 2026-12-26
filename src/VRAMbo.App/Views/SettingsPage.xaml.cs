using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using VRAMbo.Core.Model;
using VRAMbo.Core.Platform;
using VRAMbo.Core.Rules;
using VRAMbo.Core.Sessions;
using VRAMbo.Core.Settings;
using VRAMbo.Core.Storage;

namespace VRAMbo.App.Views;

public partial class SettingsPage : UserControl
{
    public static readonly Severity[] Severities = { Severity.Info, Severity.Warning, Severity.Critical };
    private const string CustomLabel = "Custom…";
    private const string OwnPrice = "I'll type my own price";

    public static string DriverWarning =>
        "Anti-cheat warning: some games check which drivers are installed, even while VRAMbo is closed. PawnIO shouldn't be a problem, "
        + "but we haven't tested it with any anti-cheat and can't promise it won't get you flagged. If you play games with anti-cheat, "
        + "the safe choice is to leave this off and not install the driver. It's your decision.";

    private static readonly (string Name, int Percent)[] OverlaySizes = { ("Small", 85), ("Medium", 100), ("Large", 130), ("Extra large", 170) };

    private static readonly (string Label, int Seconds)[] UpdatePresets =
        { ("15 min", 900), ("1 h", 3600), ("4 h", 4 * 3600), ("12 h", 12 * 3600), ("24 h", 24 * 3600) };

    private List<AlertRule> _rules = new();
    private bool _fillingPrice;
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
        StateCombo.Items.Add(OwnPrice);
        foreach (var state in ElectricityPrices.All)
            StateCombo.Items.Add($"{state.Name} (${state.PerKwh:0.000})");
        foreach (var (label, seconds) in UpdatePresets)
        {
            var preset = new Wpf.Ui.Controls.Button { Content = label, Margin = new Thickness(0, 0, 6, 0) };
            preset.Click += (_, _) => ShowInterval(seconds);
            EveryPresets.Children.Add(preset);
        }
        Load();
        AppServices.Current.Tick += _ =>
        {
            if (DiscordPanel.IsVisible)
                ShowNextUpdate();
        };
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
        LoadRemote(s.RemoteAlerts);
        SpeedCheck.IsChecked = s.ReadTokenSpeed;
        LoadOverlay(s.Overlay);
        var state = ElectricityPrices.All.ToList().FindIndex(p => p.Code == s.ElectricityState);
        FillPrice(state, s.CurrencySymbol, s.ElectricityPrice);
        LmStudioUrlBox.Text = s.LmStudioUrl;
        OllamaUrlBox.Text = s.OllamaUrl;
        ProcessesBox.Text = string.Join(Environment.NewLine, s.LlmProcesses);
        CpuToggle.IsChecked = s.CpuSensorsEnabled;
        StartWithWindowsCheck.IsChecked = SystemIntegration.GetStartWithWindows();
        StartMinimizedCheck.IsChecked = s.StartMinimized;
        DrawWithGpuCheck.IsChecked = s.DrawWithGpu;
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

        var installed = SystemIntegration.IsPawnIoInstalled();
        var pawn = installed ? "PawnIO is installed" : "PawnIO is not installed";
        PawnIoButton.Content = installed ? "Copy the command to remove PawnIO" : "Copy the command to install PawnIO";
        var state = SensorHelper.State;
        var helper = state switch
        {
            SensorHelperState.Installed => "the sensor helper is installed",
            SensorHelperState.Outdated => "the sensor helper is from another version of VRAMbo",
            _ => "the sensor helper is not installed",
        };
        var active = services.Monitor.CpuSensorsActive ? "CPU sensors are active" : "CPU sensors are inactive";
        CpuStatusText.Text = $"{pawn}  ·  {helper}  ·  {active}";
        SetUpHelperButton.Content = state == SensorHelperState.Outdated ? "Update the sensor helper" : "Set up the sensor helper";
        SetUpHelperButton.Visibility = state == SensorHelperState.Installed ? Visibility.Collapsed : Visibility.Visible;
        RemoveHelperButton.Visibility = state == SensorHelperState.NotInstalled ? Visibility.Collapsed : Visibility.Visible;
        LmsBlockedText.Visibility = LlmModelProbe.CanRunLms ? Visibility.Collapsed : Visibility.Visible;
        PathsText.Text = $"Data: {db.Path}\nSettings: {SettingsStore.DefaultPath}";
        AboutText.Text = $"VRAMbo {typeof(App).Assembly.GetName().Version?.ToString(3)}  ·  free and open source under the MIT license";
    }

    private static readonly string[] LicenseFiles =
    {
        "LICENSE", "THIRD-PARTY-NOTICES.md", "dotnet-runtime.txt", "wpf-ui.txt", "communitytoolkit.txt", "scottplot.txt", "skiasharp.txt", "glfw.txt",
        "hidsharp-apache-2.0.txt", "mpl-2.0.txt", "pawnio-modules-lgpl-2.1.txt",
    };

    private void OnShowLicenses(object sender, RoutedEventArgs e)
    {
        if (LicensesText.Text.Length == 0)
            LicensesText.Text = string.Join($"\n\n{new string('=', 80)}\n\n", LicenseFiles.Select(Read));
        var show = LicensesText.Visibility != Visibility.Visible;
        LicensesText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        LicensesButton.Content = show ? "Hide licenses" : "Show licenses";

        static string Read(string name)
        {
            using var reader = new StreamReader(Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/{name}")).Stream);
            return reader.ReadToEnd();
        }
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

    // ---------------------------------------------------------------- phone and Discord

    private void OnAlertTab(object sender, RoutedEventArgs e)
    {
        // The first tab is checked while the page is still being built.
        if (DiscordPanel == null)
            return;
        RulesPanel.Visibility = RulesTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PhonePanel.Visibility = PhoneTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        DiscordPanel.Visibility = DiscordTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ShowNextUpdate();
    }

    private void LoadRemote(RemoteAlertSettings s)
    {
        PhoneToggle.IsChecked = s.Phone.Enabled;
        NtfyBox.Password = s.Phone.Topic;
        PhoneCriticalCheck.IsChecked = s.Phone.Critical;
        PhoneWarningCheck.IsChecked = s.Phone.Warnings;
        PhoneRecapCheck.IsChecked = s.Phone.SessionRecaps;
        PhonePcNameCheck.IsChecked = s.Phone.ShowPcName;
        PhoneResultText.Text = "";

        DiscordToggle.IsChecked = s.Discord.Enabled;
        DiscordBox.Password = s.Discord.WebhookUrl;
        DiscordCriticalCheck.IsChecked = s.Discord.Critical;
        DiscordWarningCheck.IsChecked = s.Discord.Warnings;
        DiscordRecapCheck.IsChecked = s.Discord.SessionRecaps;
        RecapMinBox.Text = s.Discord.RecapMinMinutes.ToString("0.##", CultureInfo.CurrentCulture);
        DiscordPcNameCheck.IsChecked = s.Discord.ShowPcName;
        var updates = s.Discord.Updates;
        UpdatesToggle.IsChecked = updates.Enabled;
        ShowInterval(updates.EverySeconds);
        UpdateReadingsCheck.IsChecked = updates.Readings;
        UpdateHighsCheck.IsChecked = updates.Highs;
        UpdateSessionsCheck.IsChecked = updates.Sessions;
        UpdateEnergyCheck.IsChecked = updates.Energy;
        UpdateAlertsCheck.IsChecked = updates.Alerts;
        UpdateAfterUseCheck.IsChecked = updates.OnlyAfterUse;
        UpdateReplaceCheck.IsChecked = updates.ReplaceLast;
        DiscordResultText.Text = "";
        ShowNextUpdate();
    }

    private PhoneAlerts ReadPhone() => new()
    {
        Enabled = PhoneToggle.IsChecked == true,
        Topic = NtfyBox.Password.Trim(),
        Critical = PhoneCriticalCheck.IsChecked == true,
        Warnings = PhoneWarningCheck.IsChecked == true,
        SessionRecaps = PhoneRecapCheck.IsChecked == true,
        ShowPcName = PhonePcNameCheck.IsChecked == true,
    };

    private DiscordAlerts ReadDiscord() => new()
    {
        Enabled = DiscordToggle.IsChecked == true,
        WebhookUrl = DiscordBox.Password.Trim(),
        Critical = DiscordCriticalCheck.IsChecked == true,
        Warnings = DiscordWarningCheck.IsChecked == true,
        SessionRecaps = DiscordRecapCheck.IsChecked == true,
        RecapMinMinutes = ParseNumber(RecapMinBox.Text),
        ShowPcName = DiscordPcNameCheck.IsChecked == true,
        Updates = new ScheduledUpdates
        {
            Enabled = UpdatesToggle.IsChecked == true,
            EverySeconds = ScheduledUpdates.Clamp(ParseNumber(EveryHoursBox.Text) * 3600 + ParseNumber(EveryMinutesBox.Text) * 60 + ParseNumber(EverySecondsBox.Text)),
            Readings = UpdateReadingsCheck.IsChecked == true,
            Highs = UpdateHighsCheck.IsChecked == true,
            Sessions = UpdateSessionsCheck.IsChecked == true,
            Energy = UpdateEnergyCheck.IsChecked == true,
            Alerts = UpdateAlertsCheck.IsChecked == true,
            OnlyAfterUse = UpdateAfterUseCheck.IsChecked == true,
            ReplaceLast = UpdateReplaceCheck.IsChecked == true,
        },
    };

    /// <summary>An empty or unreadable box counts as 0.</summary>
    private static double ParseNumber(string text) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && double.IsFinite(v) ? Math.Max(0, v) : 0;

    private void ShowInterval(int seconds)
    {
        EveryHoursBox.Text = (seconds / 3600).ToString(CultureInfo.CurrentCulture);
        EveryMinutesBox.Text = (seconds / 60 % 60).ToString(CultureInfo.CurrentCulture);
        EverySecondsBox.Text = (seconds % 60).ToString(CultureInfo.CurrentCulture);
    }

    private void ShowNextUpdate()
    {
        var updates = AppServices.Current.Monitor.DiscordUpdates;
        var parts = new List<string>();
        if (updates.NextMs is { } next)
        {
            var due = TimeUtil.ToLocal(next);
            parts.Add(due <= DateTime.Now ? "Next update is on its way" : $"Next update at {(due.Date == DateTime.Today ? $"{due:HH:mm:ss}" : $"{due:ddd MMM d, HH:mm}")}");
        }
        else if (UpdatesToggle.IsChecked == true)
        {
            parts.Add(DiscordToggle.IsChecked == true ? "Starts when you press Save" : "Turn on Discord alerts at the top of this tab as well");
        }
        if (updates.Last is { } last)
            parts.Add($"last one at {TimeUtil.ToLocal(last.AtMs):HH:mm:ss}" + (last.Result.Ok ? "" : $" failed ({last.Result.Text})"));
        NextUpdateText.Text = $"The shortest interval is {ScheduledUpdates.MinSeconds} seconds."
                              + (parts.Count > 0 ? "  " + string.Join("  ·  ", parts) : "");
    }

    private async void OnTestPhone(object sender, RoutedEventArgs e) =>
        await SendAsync(TestPhoneButton, PhoneResultText, () => AppServices.Current.Monitor.Notifier.SendTestAsync(ReadPhone()));

    private async void OnTestDiscord(object sender, RoutedEventArgs e) =>
        await SendAsync(TestDiscordButton, DiscordResultText, () => AppServices.Current.Monitor.Notifier.SendTestAsync(ReadDiscord()));

    private async void OnUpdateNow(object sender, RoutedEventArgs e) =>
        await SendAsync(UpdateNowButton, DiscordResultText, () => AppServices.Current.Monitor.DiscordUpdates.SendNowAsync(ReadDiscord(), TimeUtil.NowMs()));

    private static async Task SendAsync(UIElement button, TextBlock result, Func<Task<string>> send)
    {
        button.IsEnabled = false;
        result.Text = "Sending…";
        try
        {
            result.Text = await send();
        }
        catch (Exception ex)
        {
            result.Text = $"Could not send: {ex.Message}";
        }
        button.IsEnabled = true;
    }

    // ---------------------------------------------------------------- electricity price

    private void FillPrice(int stateIndex, string currency, double price)
    {
        _fillingPrice = true;
        StateCombo.SelectedIndex = stateIndex + 1;
        CurrencyBox.Text = currency;
        PriceBox.Text = price.ToString("0.####", CultureInfo.CurrentCulture);
        _fillingPrice = false;
        ShowPriceInfo();
    }

    private void OnStateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingPrice)
            return;
        if (StateCombo.SelectedIndex > 0)
            FillPrice(StateCombo.SelectedIndex - 1, "$", ElectricityPrices.All[StateCombo.SelectedIndex - 1].PerKwh);
        else
            ShowPriceInfo();
    }

    /// <summary>Typing a price means it is no longer the state's average.</summary>
    private void OnPriceEdited(object sender, TextChangedEventArgs e)
    {
        if (_fillingPrice || StateCombo.SelectedIndex <= 0)
            return;
        _fillingPrice = true;
        StateCombo.SelectedIndex = 0;
        _fillingPrice = false;
        ShowPriceInfo();
    }

    private void ShowPriceInfo() => PriceInfoText.Text = "Used to work out what your sessions cost. " + (StateCombo.SelectedIndex > 0
        ? $"This is the average home price for {ElectricityPrices.Period} from the U.S. Energy Information Administration. The list is built in, so your location stays on this PC. Your bill has your exact price."
        : "The price per kWh is on your electricity bill.");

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
        s.RemoteAlerts = new RemoteAlertSettings { Phone = ReadPhone(), Discord = ReadDiscord() };
        s.ReadTokenSpeed = SpeedCheck.IsChecked == true;
        ReadOverlay(s.Overlay);
        s.CurrencySymbol = CurrencyBox.Text;
        if (double.TryParse(PriceBox.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var price))
            s.ElectricityPrice = price;
        s.ElectricityState = StateCombo.SelectedIndex > 0 ? ElectricityPrices.All[StateCombo.SelectedIndex - 1].Code : "";
        s.LmStudioUrl = ReadUrl(LmStudioUrlBox.Text, old.LmStudioUrl);
        s.OllamaUrl = ReadUrl(OllamaUrlBox.Text, old.OllamaUrl);
        s.LlmProcesses = ProcessesBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        s.CpuSensorsEnabled = CpuToggle.IsChecked == true;
        s.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
        s.StartMinimized = StartMinimizedCheck.IsChecked == true;
        s.DrawWithGpu = DrawWithGpuCheck.IsChecked == true;
        s.Normalize();
        if (s.CpuSensorsEnabled && !old.CpuSensorsEnabled && !await ConfirmDriverAsync())
            s.CpuSensorsEnabled = false;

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
        if (s.CpuSensorsEnabled && SensorHelper.State == SensorHelperState.NotInstalled)
        {
            var ready = await HelperSetup.InstallAsync();
            UpdateInfo();
            if (!ready)
                return;
        }

        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Restart VRAMbo",
            Content = s.CpuSensorsEnabled
                ? "VRAMbo needs to restart to read CPU and board sensors. Restart now?"
                  + (SystemIntegration.IsPawnIoInstalled() ? "" : "\n\nPawnIO isn't installed yet, so there will be no readings until you install it.")
                : "VRAMbo needs to restart to stop reading CPU and board sensors. Restart now?",
            PrimaryButtonText = "Restart",
            CloseButtonText = "Later",
        };
        if (await box.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary)
            ((App)Application.Current).Restart();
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

    private async void OnSetUpHelper(object sender, RoutedEventArgs e)
    {
        var ready = await HelperSetup.InstallAsync();
        UpdateInfo();
        var services = AppServices.Current;
        if (ready && services.Settings.CpuSensorsEnabled && !services.Monitor.CpuSensorsActive)
            ((App)Application.Current).Restart();
        else if (ready)
            SavedText.Text = "The sensor helper is ready.";
    }

    private async void OnRemoveHelper(object sender, RoutedEventArgs e)
    {
        var removed = await HelperSetup.RemoveAsync();
        UpdateInfo();
        if (!removed)
            return;
        var services = AppServices.Current;
        var settings = services.Settings.Clone();
        settings.CpuSensorsEnabled = false;
        services.UpdateSettings(settings);
        CpuToggle.IsChecked = false;
        if (services.Monitor.CpuSensorsActive)
            ((App)Application.Current).Restart();
        else
            SavedText.Text = "The sensor helper was removed.";
    }

    private void OnCopyPawnIoCommand(object sender, RoutedEventArgs e)
    {
        var command = SystemIntegration.IsPawnIoInstalled() ? "winget uninstall --id namazso.PawnIO -e" : "winget install --id namazso.PawnIO -e";
        Clipboard.SetText(command);
        SavedText.Text = $"Copied: {command}";
    }

    private static async Task<bool> ConfirmDriverAsync()
    {
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Before you turn this on",
            Content = new TextBlock { Text = DriverWarning, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            PrimaryButtonText = "Turn it on",
            CloseButtonText = "Keep it off",
        };
        return await box.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }
}
