using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RigWatch.App.Theme;
using RigWatch.Core.Model;
using RigWatch.Core.Platform;
using RigWatch.Core.Sensors;
using RigWatch.Core.Sessions;

namespace RigWatch.App.Views;

public sealed record LoadedRow(string Name, string Setup, string Usage, string Speed);

public sealed record ProgramRow(string Name, Brush Dot, string Load, string Vram);

public sealed record LibraryRow(string Name, string Quant, double FileGb, double NeedGb, string NeedText, int Order, string VerdictText,
    Brush VerdictBrush, double Speed, string Key, string? File)
{
    /// <summary>The drive and first folder; the tooltip has the rest.</summary>
    public string Location => File == null ? "—" : string.Join('\\', File.Split('\\').Take(2)) + (File.Count(c => c == '\\') > 1 ? "\\…" : "");
    public string LocationTip => File ?? "The app that has this model doesn't say where its file is.";
    public string FileText => FileGb > 0 ? $"{FileGb:0.0} GB" : "—";
    public string SpeedText => Speed > 0 ? $"{Speed:0.#} tok/s" : "—";
}

public partial class ModelsPage : UserControl
{
    private const int MaxPrograms = 12;
    private double _libraryBasisGb = double.NaN;
    private string? _menuFile;

    public ModelsPage()
    {
        InitializeComponent();
        AppServices.Current.Tick += _ =>
        {
            if (IsVisible)
                RefreshLive();
        };
        AppServices.Current.ModelsChanged += () =>
        {
            if (IsVisible)
                RefreshAll();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                RefreshAll();
        };
    }

    private void OnRefresh(object sender, RoutedEventArgs e)
    {
        AppServices.Current.Monitor.Runtimes.RefreshSoon();
        RefreshAll();
    }

    private void RefreshAll()
    {
        _libraryBasisGb = double.NaN;
        RefreshLive();
    }

    private void RefreshLive()
    {
        var monitor = AppServices.Current.Monitor;
        if (monitor.Latest is not { } s || monitor.Capacity(SensorKeys.GpuVramUsed) is not { } capacity
            || s.Get(SensorKeys.GpuVramUsed) is not { } used)
        {
            UsedText.Text = "No supported graphics card found";
            return;
        }

        var free = s.Get(SensorKeys.GpuVramFree) ?? Math.Max(0, capacity.Total - used);
        var llm = Math.Min(used, s.Get(SensorKeys.GpuVramLlm) ?? 0);
        var other = used - llm;
        UsedText.Text = $"{used:0.0} of {capacity.Nominal:0.#} GB VRAM used";
        FreeText.Text = $"{free:0.0} GB free";
        LlmColumn.Width = new GridLength(llm, GridUnitType.Star);
        OtherColumn.Width = new GridLength(other, GridUnitType.Star);
        FreeColumn.Width = new GridLength(Math.Max(0, capacity.Total - used), GridUnitType.Star);
        LlmText.Text = $"Models {llm:0.0} GB";
        OtherText.Text = $"Windows and other programs {other:0.0} GB";
        FreeLegend.Text = $"Free {free:0.0} GB";

        var spill = s.Get(SensorKeys.GpuVramSpill) ?? 0;
        SpillText.Visibility = spill >= 1 ? Visibility.Visible : Visibility.Collapsed;
        SpillText.Text = $"VRAM is full, so {spill:0.0} GB of the model is running from system RAM. Replies will be much slower; "
                         + "a shorter context, a smaller quant or closing other programs brings it back.";

        var state = monitor.Runtimes.State;
        LoadedList.ItemsSource = state.Loaded.Select(m => Describe(m, state.Loaded.Count(o => o.Runtime == m.Runtime), s)).ToList();
        NothingLoaded.Visibility = state.Loaded.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        ProgramList.ItemsSource = monitor.GpuProcesses.Where(p => p.DedicatedGb >= 0.02).Take(MaxPrograms)
            .Select(p => new ProgramRow(p.Harness is { } app && !p.Name.StartsWith(app, StringComparison.OrdinalIgnoreCase) ? $"{p.Name} ({app})" : p.Name, Palette.Brush(p.IsLlm ? Palette.Session : Palette.Cyan),
                p.LoadPct is >= 1 ? $"{p.LoadPct:0}% load" : "", p.DedicatedGb >= 1 ? $"{p.DedicatedGb:0.0} GB" : $"{p.DedicatedGb * 1024:0} MB"))
            .ToList();

        // Verdicts depend on free VRAM, which wobbles; only redo them when it moved enough to matter.
        var available = free + llm;
        if (double.IsNaN(_libraryBasisGb) || Math.Abs(available - _libraryBasisGb) >= 0.3)
            RefreshLibrary(available, capacity.Total, state);
    }

    private static LoadedRow Describe(LoadedModel m, int loadedInApp, Sample s)
    {
        var monitor = AppServices.Current.Monitor;
        var appGb = monitor.GpuProcesses.Where(p => p.Harness == m.Runtime && p.DedicatedGb >= GpuProcessSource.EngineMinGb).Sum(p => p.DedicatedGb);
        var usage = new List<string>();
        if (loadedInApp == 1 && appGb > 0)
            usage.Add($"{appGb:0.0} GB of VRAM" + (Harness.KeepsModelInRam(m.Runtime) ? ", the rest in RAM by design" : ""));
        if (m.FileGb is > 0)
            usage.Add($"{m.FileGb:0.0} GB of weights");
        if (m.GpuFraction is { } gpu)
            usage.Add(gpu >= 0.995 ? "all on the GPU" : $"only {gpu * 100:0}% on the GPU, the rest on the CPU");
        if (s.Get(SensorKeys.LlmIdleMinutes) is >= 1 and var idle)
            usage.Add(idle < 90 ? $"idle for {idle:0} min" : $"idle for {idle / 60:0.#} h");

        var setup = string.Join("  ·  ", new[] { m.Runtime, m.Quant, m.Context is > 0 ? $"{m.Context:N0} token context" : null }.Where(x => !string.IsNullOrEmpty(x)));
        var last = monitor.LastReply is { } r && r.ModelId == m.Id ? r : null;
        var speed = last != null
            ? $"Last reply {last.TokensPerSecond:0.#} tok/s  ·  {last.OutputTokens:N0} tokens"
              + (last.FirstTokenSeconds is { } first ? $"  ·  first token after {first:0.00} s" : "")
            : m.Runtime != Harness.Ollama && AppServices.Current.Settings.ReadTokenSpeed ? "Speed appears after the next reply" : "";
        return new LoadedRow(m.Name, setup, string.Join("  ·  ", usage), speed);
    }

    private void RefreshLibrary(double availableGb, double totalGb, LlmRuntimeState state)
    {
        _libraryBasisGb = availableGb;
        var db = AppServices.Current.Monitor.Db;
        var speeds = db.QueryModelSpeeds();
        var measured = db.QueryFootprints();
        var loaded = state.Loaded.Select(m => (m.Runtime, m.Id)).ToHashSet();

        FitBasis.Text = state.Library.Count == 0 ? ""
            : $"Compared with {availableGb:0.0} GB: free VRAM plus what the loaded model would give back. Use … or right-click to find a model's file.";
        // Replacing the rows drops the user's chosen sort, so carry it over.
        var sort = Library.Items.SortDescriptions.ToList();
        var directions = Library.Columns.Select(c => c.SortDirection).ToList();
        var selected = (Library.SelectedItem as LibraryRow)?.Key;
        Library.ItemsSource = state.Library.Select(m =>
        {
            var footprint = measured.GetValueOrDefault(m.Id);
            var fit = ModelFit.Evaluate(m.FileGb, footprint?.VramGb, availableGb, totalGb);
            var verdict = loaded.Contains((m.Runtime, m.Id)) ? FitVerdict.Loaded : fit.Verdict;
            var need = fit.Measured
                ? $"{fit.NeedGb:0.0} GB" + (footprint!.Context > 0 ? $" at {footprint.Context / 1024}k" : " measured")
                : $"about {fit.NeedGb:0.0} GB";
            return new LibraryRow(m.Name, m.Quant ?? "—", m.FileGb, fit.NeedGb, need, (int)verdict, Text(verdict, fit), Color(verdict),
                speeds.GetValueOrDefault(m.Id)?.TokensPerSecond ?? 0, $"{m.Runtime}|{m.Id}", m.File);
        }).OrderBy(r => r.Order).ThenBy(r => r.NeedGb).ToList();
        foreach (var description in sort)
            Library.Items.SortDescriptions.Add(description);
        for (var i = 0; i < directions.Count; i++)
            Library.Columns[i].SortDirection = directions[i];
        Library.SelectedItem = Library.Items.Cast<LibraryRow>().FirstOrDefault(r => r.Key == selected);
        LibraryEmpty.Visibility = state.Library.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Picks the row under the mouse first, because a right-click doesn't select it.</summary>
    private void OnLibraryMenuOpening(object sender, ContextMenuEventArgs e)
    {
        for (var at = e.OriginalSource as DependencyObject; at != null; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
        {
            if (at is not DataGridRow { Item: LibraryRow row })
                continue;
            Library.SelectedItem = row;
            break;
        }
        PrepareLibraryMenu();
        e.Handled = Library.SelectedItem == null;
    }

    /// <summary>The "…" button opens the same menu as a right-click.</summary>
    private void OnLibraryMore(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LibraryRow row } button || Library.ContextMenu is not { } menu)
            return;
        Library.SelectedItem = row;
        PrepareLibraryMenu();
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.Closed += Reset;
        menu.IsOpen = true;

        // A right-click must open the menu at the mouse again.
        void Reset(object? s, RoutedEventArgs a)
        {
            menu.Closed -= Reset;
            menu.ClearValue(ContextMenu.PlacementProperty);
            menu.ClearValue(ContextMenu.PlacementTargetProperty);
        }
    }

    /// <summary>The rows are replaced while the menu is open, so this remembers the path instead of the row.</summary>
    private void PrepareLibraryMenu()
    {
        _menuFile = (Library.SelectedItem as LibraryRow)?.File;
        ShowFileItem.IsEnabled = CopyPathItem.IsEnabled = _menuFile != null;
    }

    private void OnShowFile(object sender, RoutedEventArgs e)
    {
        if (_menuFile != null && !SystemIntegration.ShowInExplorer(_menuFile))
            MessageBox.Show($"This is no longer there:\n\n{_menuFile}\n\nPress Refresh to update the list.", "RigWatch", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnCopyPath(object sender, RoutedEventArgs e)
    {
        if (_menuFile != null)
            Clipboard.SetText(_menuFile);
    }

    private static string Text(FitVerdict verdict, FitResult fit) => verdict switch
    {
        FitVerdict.Loaded => "Loaded now",
        FitVerdict.Fits => "Fits",
        FitVerdict.Tight => "Tight: keep the context short",
        FitVerdict.NeedsRoom => "Fits if you close other programs",
        _ => $"Too big: about {fit.OverflowGb:0} GB would run from system RAM",
    };

    private static Brush Color(FitVerdict verdict) => Palette.Brush(verdict switch
    {
        FitVerdict.Loaded => Palette.Session,
        FitVerdict.Fits => Palette.Ok,
        FitVerdict.Tight or FitVerdict.NeedsRoom => Palette.Warn,
        _ => Palette.Crit,
    });
}
