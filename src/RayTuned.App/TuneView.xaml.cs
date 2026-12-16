using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// Makes each category folder in the table list open/close and remember its state. Attached to the Expander in
/// the list's group template; reads/writes the owning <see cref="TuneView"/>'s folder state by category name.
/// </summary>
public static class GroupExpander
{
    public static readonly DependencyProperty OwnerProperty = DependencyProperty.RegisterAttached(
        "Owner", typeof(TuneView), typeof(GroupExpander), new PropertyMetadata(null, OnOwnerChanged));

    public static void SetOwner(DependencyObject o, TuneView? v) => o.SetValue(OwnerProperty, v);
    public static TuneView? GetOwner(DependencyObject o) => (TuneView?)o.GetValue(OwnerProperty);

    private static void OnOwnerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Expander exp) return;
        exp.Loaded += (_, _) => Apply(exp);
        exp.DataContextChanged += (_, _) => Apply(exp); // group containers are recycled while virtualizing
        exp.Expanded += (_, _) => Record(exp, true);
        exp.Collapsed += (_, _) => Record(exp, false);
    }

    private static string? Category(Expander exp) => (exp.DataContext as System.Windows.Data.CollectionViewGroup)?.Name?.ToString();

    private static void Apply(Expander exp)
    {
        if (GetOwner(exp) is { } owner && Category(exp) is { } cat) exp.IsExpanded = owner.ShouldExpand(cat);
    }

    private static void Record(Expander exp, bool open)
    {
        if (GetOwner(exp) is { } owner && Category(exp) is { } cat) owner.SetExpanded(cat, open);
    }
}

/// <summary>One row in the table list.</summary>
public sealed class TableItem
{
    public required string Name { get; init; }
    public required string Category { get; init; }
    public required string Size { get; init; }
    public required int Level { get; init; }
    public string Mark { get; set; } = "";

    /// <summary>Top-level folder — the part of the category before "//" (e.g. "Fueling"). Atlas groups by this.</summary>
    public string Top => Category.Split("//", 2)[0].Trim();
    /// <summary>Sub-group within the folder — the part after "//" (e.g. "Closed Loop &amp; Fuel Trims"), or "" if none.</summary>
    public string Sub => Category.Contains("//") ? Category.Split("//", 2)[1].Trim() : "";
}

/// <summary>The tune editor: table list on the left, the open table (grid, tools, graph) on the right.</summary>
public partial class TuneView : UserControl
{
    private readonly MainWindow _main;
    public TuneDocument Doc { get; }
    private readonly List<TableItem> _all;
    private List<TableItem> _shown = new();
    private string? _current;
    private RomTable? _table;
    private SwitchTable? _switch;
    private int _bannerTaps;

    /// <summary>One choice in the "Overlay" picker: a label and the channel role to overlay (null = off, "#" = hit count).</summary>
    private readonly record struct OverlayOpt(string Label, string? Role) { public override string ToString() => Label; }
    private LoggedData? _overlayLog;   // a saved log read onto the table (null = live source)
    private string? _overlayRole;      // the channel averaged in Measured mode (afr, timing…)

    /// <summary>How the logged-data overlay reads on the table.</summary>
    private enum OverlayDisplay { Measured, Suggested, Heatmap }
    private OverlayDisplay _overlayDisplay = OverlayDisplay.Measured;
    private IReadOnlyList<CellChange> _suggestChanges = Array.Empty<CellChange>();
    private CellGrid? _liveSuggestGrid;    // live-accumulated fuel factors per cell, for live Suggested
    private int _liveSuggestSamples;

    /// <summary>Category folders the user has opened (empty = all collapsed, the tidy default). While searching
    /// or filtering, <see cref="_forceExpandAll"/> overrides this so matches are always visible.</summary>
    private readonly HashSet<string> _openCats = new();
    private bool _forceExpandAll;

    /// <summary>Should this category folder be open right now? (used by <see cref="GroupExpander"/>.)</summary>
    internal bool ShouldExpand(string category) => _forceExpandAll || _openCats.Contains(category);

    /// <summary>Remembers a folder the user opened or closed (ignored while force-expanded by a search/filter).</summary>
    internal void SetExpanded(string category, bool open)
    {
        if (_forceExpandAll) return;
        if (open) _openCats.Add(category); else _openCats.Remove(category);
    }

    public TuneView(MainWindow main, TuneDocument doc)
    {
        _main = main;
        Doc = doc;
        InitializeComponent();
        TglAll.IsChecked = Settings.Current.ShowAllTables;

        _all = doc.Definition.Tables.GroupBy(t => t.Name).Select(g => g.First()).Select(t => new TableItem
        {
            Name = t.Name,
            Category = string.IsNullOrWhiteSpace(t.Category) ? "Other" : t.Category!,
            Size = SizeText(t),
            Level = t.Level ?? 1,
        }).OrderBy(i => i.Top, StringComparer.CurrentCultureIgnoreCase)
          .ThenBy(i => i.Sub, StringComparer.CurrentCultureIgnoreCase)
          .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        Cells.SelectionChanged += UpdateSelInfo;
        Cells.ValueTyped += Cells_ValueTyped;
        Cells.Nudge += steps => ApplyTool(v => TableTools.Nudge(_table!, v, Cells.Selection, steps), steps > 0 ? "Nudge up" : "Nudge down");
        doc.Changed += OnDocChanged;
        Live.Sample += OnLiveSample;
        Live.ShowCountsChanged += on => Cells.ShowHits = on;
        Live.ResetTrace += () => { Cells.ClearTrack(); Live.SetTraceStats(0, 0); };
        Live.Bind(_main.Connection);
        Live.SetContext(doc.Status.CalId);
        PreviewKeyDown += OnPreviewKeyDown;

        CmbMode.ItemsSource = new List<string> { "Measured", "Suggested", "Heatmap" };
        CmbMode.SelectedIndex = 0;
        CmbOverlay.ItemsSource = new List<OverlayOpt>
        {
            new("AFR", "afr"), new("Cmd AFR", "cmdAfr"), new("Timing", "timing"), new("Boost", "boost"),
            new("Knock (FBKC)", "fbkc"), new("Fine knock", "flkc"), new("MAF V", "mafv"),
            new("Coolant", "coolant"), new("IAT", "iat"),
        };
        CmbOverlay.DisplayMemberPath = nameof(OverlayOpt.Label);
        CmbOverlay.SelectedIndex = 0;
        _overlayRole = "afr";

        // The first time any ROM is opened, star the essential WRX tuning tables so the ★ filter is a fast path
        // to the maps that matter. One-time (a flag), additive (never un-stars), and the button below re-applies.
        if (!Settings.Current.StarredEssentials)
        {
            StarEssentials(announce: false);
            Settings.Current.StarredEssentials = true;
            Settings.Current.Save();
        }

        RenderBanner();
        RebuildList();
        ShowHome();
    }

    /// <summary>Stars the essential tuning tables in this definition (additive). Reports the count when asked.</summary>
    private void StarEssentials(bool announce)
    {
        var s = Settings.Current.Starred;
        int added = 0;
        foreach (var name in TuningEssentials.Pick(Doc.Definition.Tables))
            if (!s.Contains(name)) { s.Add(name); added++; }
        if (added > 0) Settings.Current.Save();
        if (announce)
        {
            RebuildList();
            ListFoot.Text = added > 0
                ? $"Starred {added} essential tuning tables — use ★ Starred to see just those."
                : "The essential tuning tables are already starred.";
        }
    }

    private void StarEssentials_Click(object sender, RoutedEventArgs e) => StarEssentials(announce: true);

    private string SizeText(TableDef t)
    {
        if (Doc.IsSwitch(t)) return "switch";
        var rt = Doc.Table(t.Name);
        if (rt == null) return "—";
        if (rt.Cols > 1) return $"{rt.Rows}×{rt.Cols}";
        return rt.Rows > 1 ? $"{rt.Rows}" : "1";
    }

    // ------------------------------------------------------------ banner

    private void RenderBanner()
    {
        var st = Doc.Status;
        string icon = "✔", title, text;
        Brush bg = (Brush)FindResource("OkSoft");
        void Warn() { icon = "⚠"; bg = (Brush)FindResource("WarnSoft"); }
        void Bad() { icon = "⛔"; bg = (Brush)FindResource("BadSoft"); }

        switch (st.Kind)
        {
            case RomKind.Stock:
                title = "Factory ROM. Ready to edit.";
                text = $"Matches the stock {st.Stock!.RomId} ({st.Stock.Description}) on RayTuned's list.";
                break;
            case RomKind.RayTune when st.CanRestoreStock:
                title = "RayTune. Ready to edit.";
                text = $"Built on factory {st.Block!.BaseRomId}{(st.BaseVerified ? " (a known stock ROM)" : "")}, saved {DateTimeOffset.FromUnixTimeSeconds(st.Block.Created).LocalDateTime:g} by {st.Block.AppVersion}. " +
                       "The factory ROM can always be rebuilt from it.";
                break;
            case RomKind.RayTune:
                Bad();
                title = "RayTune, but the factory ROM can't be rebuilt. View only.";
                text = "The signature's restore data doesn't lead back to the factory ROM it names, so RayTuned won't build on it.";
                break;
            case RomKind.Modified:
                Bad();
                title = "Changed by another tool. View only.";
                text = st.Reason ?? "";
                break;
            case RomKind.Unverified when Doc.ExpertMode:
                Warn();
                title = "Expert mode: editing a ROM RayTuned doesn't recognise.";
                text = $"Checksums are fine, but {st.CalId ?? "this ROM"} isn't on the factory list. The saved tune still records the original bytes.";
                break;
            case RomKind.Unverified:
                Warn();
                title = "Unknown ROM.";
                text = $"The checksums are fine, but this {st.CalId ?? ""} ROM isn't on RayTuned's factory list, so it might already be tuned. If you know it's stock (a backup from your car), use “Edit anyway”.";
                break;
            case RomKind.Damaged:
                Bad();
                title = "Damaged or tuned by another tool. View only.";
                text = st.Reason ?? "";
                break;
            case RomKind.Partial:
                Warn();
                title = "Partial ROM. View only.";
                text = st.Reason ?? "";
                break;
            default:
                Warn();
                title = "View only.";
                text = st.Reason ?? "RayTuned can't edit this kind of ROM.";
                break;
        }

        if (Doc.Definition.IsForTunerRom)
        {
            var who = Doc.Definition.RomId.Market ?? Doc.Definition.RomId.Submodel ?? "tuner";
            text += $" This definition is made for a {who}-modified ROM, so it only reads that kind of file correctly.";
            if (st.Kind is RomKind.Stock or RomKind.RayTune) { Warn(); title = "Wrong kind of definition. View only."; text += " On this factory ROM its tables point at the wrong places, so editing is off."; }
        }
        if (Doc.Definition.MissingIncludes.Count > 0)
            text += $" Missing base definition: {string.Join(", ", Doc.Definition.MissingIncludes)} (add its folder), so some tables won't open.";

        BannerIcon.Text = icon;
        BannerTitle.Text = title;
        BannerText.Text = text + $"  ·  Definition: {Path.GetFileName(Doc.Definition.SourceFile ?? Doc.Definition.RomId.XmlId)}";
        Banner.Background = bg;
        BtnSave.Visibility = Doc.CanEdit ? Visibility.Visible : Visibility.Collapsed;
        BtnRestore.Visibility = st.Kind == RomKind.RayTune && st.CanRestoreStock ? Visibility.Visible : Visibility.Collapsed;
        BtnExpert.Visibility = Doc.CanUseExpertMode && !Doc.ExpertMode ? Visibility.Visible : Visibility.Collapsed;
        ToolBar.IsEnabled = Doc.CanEdit;
        UpdateChangedCount();
        RenderRomDetails();
    }

    // ------------------------------------------------------------ ROM details + features (top of the left tree)

    private IReadOnlyList<RomFeature> _romFeatures = Array.Empty<RomFeature>();

    /// <summary>Fills the ROM-details header (ECU, car, cal id, checksum status, file/dirty) and the ROM Features
    /// section from the loaded ROM. Matches features by cal id; applying one goes through the normal save path.</summary>
    private void RenderRomDetails()
    {
        var st = Doc.Status;
        RdFile.Text = Path.GetFileName(Doc.FilePath) + (Doc.HasUnsavedEdits ? "  ·  unsaved changes" : "");
        RdEcu.Text = st.Layout?.Name ?? "—";
        var car = st.Layout?.Car;
        if (string.IsNullOrWhiteSpace(car)) car = Doc.Definition.RomId.CarText;
        RdCar.Text = string.IsNullOrWhiteSpace(car) ? "—" : car;
        var cal = st.CalId ?? Doc.Definition.RomId.XmlId;
        RdCal.Text = string.IsNullOrWhiteSpace(cal) ? "—" : cal;
        RdChecksum.Text = st.Kind switch
        {
            RomKind.Damaged => "Needs fixing",
            RomKind.Partial => "Partial ROM",
            _ => "Valid (fixed on save)",
        };

        var feats = RomFeatures.ForRom(null, cal);
        _romFeatures = feats;
        RenderRomFeatures(feats);
        if (feats.Count == 0) RdFeatures.Text = "";
        else
        {
            int on = feats.Count(f => f.IsEnabled(Doc.Work) == true);
            RdFeatures.Text = $"{on}/{feats.Count} on";
        }
    }

    private void RenderRomFeatures(IReadOnlyList<RomFeature> feats)
    {
        RomFeaturesList.Children.Clear();
        TxtNoFeatures.Visibility = feats.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var f in feats)
        {
            var cb = new CheckBox
            {
                Content = f.Credit is { Length: > 0 } c ? $"{f.Name}  (via {c})" : f.Name,
                IsChecked = f.IsEnabled(Doc.Work) == true,
                IsEnabled = Doc.CanEdit && f.Patches.Count > 0,
                Foreground = (Brush)FindResource("Text"),
                Margin = new Thickness(0, 4, 0, 0),
                Tag = f.Id,
                ToolTip = f.Description,
            };
            cb.Click += Feature_Toggle;
            RomFeaturesList.Children.Add(cb);
        }
    }

    private void Feature_Toggle(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string id } cb) return;
        var f = _romFeatures.FirstOrDefault(x => x.Id == id);
        if (f == null) return;
        // Scaffold: the feature model + loader are in place, but applying a patch to the ROM is not wired to the
        // edit/undo path yet (no feature packs ship, so there is nothing to test it against). Revert the toggle and
        // say so rather than silently doing nothing or writing unverified bytes.
        cb.IsChecked = f.IsEnabled(Doc.Work) == true;
        Msg.Text = "Toggling ROM features isn't available in this build yet.";
    }

    /// <summary>Opens a tracked map and connects the dock to the simulator — for the offline workspace demo.</summary>
    public async Task StartLiveDemoAsync()
    {
        var maps = Doc.Definition.Tables
            .Select(t => (t, rt: Doc.Table(t.Name)))
            .Where(x => x.rt is { } r && r.Rows > 4 && r.Cols > 4 && CellTracking.Classify(r.X) == AxisKind.Rpm)
            .ToList();
        var pick = maps.FirstOrDefault(x => CellTracking.Classify(x.rt!.Y) == AxisKind.Load);
        if (pick.t == null) pick = maps.FirstOrDefault(x => CellTracking.Classify(x.rt!.Y) == AxisKind.Map);
        if (pick.t == null) pick = maps.FirstOrDefault();
        if (pick.t != null) ShowTable(pick.t.Name);
        TglLive.IsChecked = true;
        DockCol.Width = new GridLength(300);
        DockSplit.Visibility = Visibility.Visible;
        Live.SetTracePanelVisible(true);
        Live.SetShowCounts(true);
        Cells.ShowHits = true;
        // Show the per-cell AFR average on the map (the headline "log on the table" overlay) for the demo.
        if (CmbOverlay.Items.OfType<OverlayOpt>().FirstOrDefault(o => o.Role == "afr") is { Role: not null } afr)
            CmbOverlay.SelectedItem = afr;
        await _main.Connection.ConnectSimulatedAsync();
        Live.SetActive(true);
    }

    /// <summary>Show or hide the live dock beside the table. The connection stays; only logging starts/stops.</summary>
    private void ToggleLive_Click(object sender, RoutedEventArgs e)
    {
        bool on = TglLive.IsChecked == true;
        DockCol.Width = on ? new GridLength(300) : new GridLength(0);
        DockSplit.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) Cells.ClearTrack();
        Live.SetActive(on);
        Live.SetTracePanelVisible(on && _table != null);
        Cells.ShowHits = on && Live.ShowCounts;
    }

    /// <summary>Each live sample: trace the cell the engine is in now onto the open table, and (unless a saved
    /// log is being overlaid) accumulate the chosen channel's value there for the per-cell average.</summary>
    private void OnLiveSample(LogSample s)
    {
        if (_table == null || !Live.Connected) { return; }
        double? Get(string role) => CellTracking.RoleParam(role, Live.LoggedParams) is { } p && s.Values.TryGetValue(p.Id, out var v) ? v : null;
        var cell = CellTracking.Cell(_table, Doc.Work, Get);

        if (_overlayLog != null)
        {
            // A saved log is on the table — don't disturb it; just move the current-cell marker.
            Cells.SetCurrentCell(cell?.Row ?? -1, cell?.Col ?? -1);
        }
        else if (_overlayDisplay == OverlayDisplay.Suggested)
        {
            // Live auto-tune: pool each sample's fuel correction factor onto the cell it's in, and rebuild the
            // suggestion overlay every so often so it fills in as you drive.
            if (cell is { } c)
            {
                double? f = LiveFuelFactor(s);
                if (f is double ff && ff > 0.5 && ff < 1.5)
                {
                    (_liveSuggestGrid ??= new CellGrid(_table.Rows, _table.Cols)).Add(c.Row, c.Col, ff);
                    if (++_liveSuggestSamples % 10 == 0) RebuildLiveSuggestions();
                }
                Cells.SetCurrentCell(c.Row, c.Col);
            }
            else Cells.SetCurrentCell(-1, -1);
        }
        else if (cell is { } c)
        {
            double? overlay = _overlayDisplay == OverlayDisplay.Measured && _overlayRole is string role && LiveParamForRole(role) is { } lp
                              && s.Values.TryGetValue(lp.Id, out var ov) ? ov : null;
            Cells.SetTrack(c.Row, c.Col, overlay);
        }
        else Cells.SetTrack(-1, -1);

        var (cells, max, _) = Cells.TraceStats();
        if (_overlayDisplay != OverlayDisplay.Suggested) Live.SetTraceStats(cells, max);
    }

    // ------------------------------------------------------------ logged-data overlay on the table

    /// <summary>The overlay mode (Measured / Suggested / Heatmap) changed: show the right extra controls and redraw.</summary>
    private void OverlayMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        _overlayDisplay = CmbMode.SelectedIndex switch { 1 => OverlayDisplay.Suggested, 2 => OverlayDisplay.Heatmap, _ => OverlayDisplay.Measured };
        if (CmbOverlay != null) CmbOverlay.IsEnabled = _overlayDisplay == OverlayDisplay.Measured;
        if (SuggestTools != null) SuggestTools.Visibility = _overlayDisplay == OverlayDisplay.Suggested ? Visibility.Visible : Visibility.Collapsed;
        _liveSuggestGrid = null; _liveSuggestSamples = 0;
        ApplyOverlay();
    }

    private void Overlay_Changed(object sender, SelectionChangedEventArgs e)
    {
        _overlayRole = CmbOverlay.SelectedItem is OverlayOpt o ? o.Role : null;
        if (_overlayDisplay == OverlayDisplay.Measured) ApplyOverlay();
    }

    private void OverlayLog_Click(object sender, RoutedEventArgs e)
    {
        if (_table == null) { Msg.Text = "Open a table first, then load a log to read on it."; return; }
        var dlg = new OpenFileDialog
        {
            Title = "Open a log to read on this table",
            Filter = "RayTuned / RomRaider logs (*.csv)|*.csv|All files (*.*)|*.*",
            InitialDirectory = Directory.Exists(DataLogger.DefaultDir) ? DataLogger.DefaultDir : null,
        };
        if (dlg.ShowDialog(_main) != true) return;
        try { _overlayLog = LoggedData.Load(dlg.FileName); }
        catch (Exception ex) { Msg.Text = $"Couldn't read that log: {ex.Message}"; return; }
        Msg.Text = $"Reading {Path.GetFileName(dlg.FileName)} on this table.";
        ApplyOverlay();
    }

    /// <summary>Minimum samples a cell needs before "Apply all" writes it (and the shading confidence scale).</summary>
    private int Conf() => int.TryParse(ConfBox?.Text, out var n) && n > 0 ? n : 6;

    private void ConfBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _overlayDisplay == OverlayDisplay.Suggested) { ApplyOverlay(); e.Handled = true; }
    }

    /// <summary>Build the overlay for the current table in the current mode, from a loaded log or the live feed.</summary>
    private void ApplyOverlay()
    {
        if (_table == null) return;
        switch (_overlayDisplay)
        {
            case OverlayDisplay.Heatmap:
                Cells.SetOverlayMode(TableGrid.CellOverlay.Hits, null);
                if (_overlayLog != null) Cells.SetLogOverlay(CellAggregator.FromLog(_table, Doc.Work, _overlayLog, -1));
                else { Cells.ClearTrack(); if (!Live.Connected) Msg.Text = "Turn on 📈 Live (or Load log…) to fill this heatmap."; }
                break;
            case OverlayDisplay.Measured:
                ApplyMeasured();
                break;
            case OverlayDisplay.Suggested:
                ApplySuggested();
                break;
        }
    }

    private void ApplyMeasured()
    {
        if (_table == null) return;
        Cells.SetOverlayMode(TableGrid.CellOverlay.Average, v => v.ToString("0.0", CultureInfo.InvariantCulture));
        if (_overlayLog != null)
        {
            int col = _overlayRole != null ? _overlayLog.Role(_overlayRole) : -1;
            if (col < 0) { Cells.ClearTrack(); Msg.Text = $"That log has no {OverlayLabel()} channel to read on this table."; return; }
            Cells.SetLogOverlay(CellAggregator.FromLog(_table, Doc.Work, _overlayLog, col));
        }
        else { Cells.ClearTrack(); if (!Live.Connected) Msg.Text = "Turn on 📈 Live (or Load log…) to fill this overlay."; }
    }

    private void ApplySuggested()
    {
        if (_table == null) return;
        if (_overlayLog != null)
        {
            _suggestChanges = OverlayTuner.Suggest(_table, Doc.Work, _overlayLog, Doc.Values(_table));
            Cells.SetSuggestionOverlay(_suggestChanges, _table.Codec.Format, Conf());
            int withData = _suggestChanges.Count(c => c.Samples > 0), changed = _suggestChanges.Count(c => c.Changed);
            Msg.Text = withData == 0
                ? (OverlayTuner.IsMafVoltageTable(_table)
                    ? "No usable MAF samples in this log (need MAF voltage + AFR / commanded AFR or fuel trims)."
                    : "No fuel data landed in this table's cells (need AFR / commanded AFR or fuel trims, plus RPM and load/MAP).")
                : $"{withData} cells have data; {changed} would change (capped per pass). Green = more fuel, orange = less. Review, then Apply.";
        }
        else if (Live.Connected)
        {
            RebuildLiveSuggestions();
            if (_suggestChanges.Count == 0) Msg.Text = "Drive to collect fuel data — suggestions fill in as cells get samples.";
        }
        else
        {
            _suggestChanges = Array.Empty<CellChange>();
            Cells.ClearSuggestionOverlay();
            Msg.Text = "Turn on 📈 Live (or Load log…) to get suggestions.";
        }
    }

    /// <summary>Rebuild live auto-tune suggestions from the accumulated per-cell fuel factors.</summary>
    private void RebuildLiveSuggestions()
    {
        if (_table == null || _liveSuggestGrid is not { } g) { _suggestChanges = Array.Empty<CellChange>(); return; }
        var current = Doc.Values(_table);
        var opt = new MafTuneOptions();
        double maxUp = 1 + opt.MaxChangePct / 100.0, maxDn = 1 - opt.MaxChangePct / 100.0;
        var list = new List<CellChange>();
        for (int row = 0; row < _table.Rows; row++)
            for (int col = 0; col < _table.Cols; col++)
            {
                int n = g.Count(row, col);
                if (n == 0) continue;
                int idx = _table.Index(row, col);
                double cur = idx < current.Length ? current[idx] : 0;
                double avg = g.Mean(row, col);
                double suggested = n >= opt.MinSamples && double.IsFinite(avg) ? cur * Math.Clamp(avg, maxDn, maxUp) : cur;
                list.Add(new CellChange(row, col, cur, suggested, n, Detail: avg));
            }
        _suggestChanges = list;
        Cells.SetSuggestionOverlay(_suggestChanges, _table.Codec.Format, Conf());
    }

    /// <summary>One sample's fuel correction factor (open loop: measured ÷ commanded AFR; closed loop: 1 + trim),
    /// from the live channels, or null when the sample can't produce one.</summary>
    private double? LiveFuelFactor(LogSample s)
    {
        double V(string role) => LiveParamForRole(role) is { } p && s.Values.TryGetValue(p.Id, out var v) ? v : double.NaN;
        return MafTuner.FactorFor(V("afr"), V("cmdAfr"), V("stft"), V("ltft"), new MafTuneOptions());
    }

    private enum SuggestScope { Cell, Selection, All }

    private void ApplyCell_Click(object sender, RoutedEventArgs e) => ApplySuggestions(SuggestScope.Cell);
    private void ApplySelection_Click(object sender, RoutedEventArgs e) => ApplySuggestions(SuggestScope.Selection);
    private void ApplyAll_Click(object sender, RoutedEventArgs e) => ApplySuggestions(SuggestScope.All);

    /// <summary>Write the suggested values into the table: one cell, the selection, or every cell at or above the
    /// minimum-samples threshold. Goes through the normal edit path, so Undo works and Save re-checksums.</summary>
    private void ApplySuggestions(SuggestScope scope)
    {
        if (_table == null) return;
        if (!Doc.CanEdit) { Msg.Text = "This ROM is view-only."; return; }
        if (TglStock.IsChecked == true) { Msg.Text = "Turn off \"Show stock values\" to apply."; return; }
        if (_suggestChanges.Count == 0) { Msg.Text = "No suggestions yet. In Suggested mode, load a log or turn on 📈 Live."; return; }

        var byCell = _suggestChanges.Where(c => c.Changed).ToDictionary(c => (c.Row, c.Col));
        var sel = Cells.Selection;
        IEnumerable<CellChange> pick = scope switch
        {
            SuggestScope.Cell => byCell.TryGetValue((sel.Top, sel.Left), out var c0) ? new[] { c0 } : Enumerable.Empty<CellChange>(),
            SuggestScope.Selection => sel.Cells().Where(p => byCell.ContainsKey((p.Row, p.Col))).Select(p => byCell[(p.Row, p.Col)]),
            _ => _suggestChanges.Where(c => c.Changed && c.Samples >= Conf()),
        };
        var writes = pick.Select(c => (_table!.Index(c.Row, c.Col), c.Suggested)).ToList();
        if (writes.Count == 0) { Msg.Text = scope == SuggestScope.All ? $"No cells have at least {Conf()} samples yet." : "No suggestion for the selected cell(s)."; return; }
        try
        {
            Doc.SetValues(_table, writes, $"Auto-tune {writes.Count} cell{(writes.Count == 1 ? "" : "s")} in {_table.Name}");
            Msg.Text = $"Applied {writes.Count} suggestion{(writes.Count == 1 ? "" : "s")}. Re-log to check and converge.";
        }
        catch (Exception ex) { Msg.Text = "Not applied: " + ex.Message; }
    }

    /// <summary>Re-show the overlay for the table now open (called when the table changes).</summary>
    private void ReapplyLogOverlay()
    {
        _liveSuggestGrid = null; _liveSuggestSamples = 0;
        if (_table == null) return;
        if (_overlayLog != null || Live.Connected) ApplyOverlay();
        else { _suggestChanges = Array.Empty<CellChange>(); Cells.ClearSuggestionOverlay(); }
    }

    private string OverlayLabel() => CmbOverlay.SelectedItem is OverlayOpt o ? o.Label : "that";

    /// <summary>The live parameter that plays an overlay role, by name (afr/timing/boost/knock/… that cell-tracking's roles don't cover).</summary>
    private LogParam? LiveParamForRole(string role)
    {
        string[] keys = role switch
        {
            "afr" => new[] { "air/fuel", "afr", "a/f", "lambda (wide" },
            "cmdAfr" => new[] { "commanded afr", "commanded air", "target afr", "commanded lambda" },
            "stft" => new[] { "short term fuel trim", "short term ft", "stft", "a/f correction" },
            "ltft" => new[] { "long term fuel trim", "long term ft", "ltft", "a/f learning" },
            "timing" => new[] { "ignition timing", "ignition total", "timing (" },
            "boost" => new[] { "boost (" },
            "fbkc" => new[] { "feedback knock", "knock correction" },
            "flkc" => new[] { "fine knock", "fine learning knock" },
            "mafv" => new[] { "maf sensor voltage", "maf voltage" },
            "coolant" => new[] { "coolant" },
            "iat" => new[] { "intake air temp", "iat" },
            _ => Array.Empty<string>(),
        };
        if (keys.Length == 0) return null;
        return Live.LoggedParams.FirstOrDefault(p =>
        {
            var str = (p.Name + " " + p.Unit).ToLowerInvariant();
            return keys.Any(str.Contains);
        });
    }

    /// <summary>"Edit anyway" on an unknown-but-valid ROM: confirm, then turn on expert-mode editing.</summary>
    private void Expert_Click(object sender, RoutedEventArgs e) => EnterExpertMode();

    /// <summary>The banner is also a shortcut into expert mode (kept from before the button existed).</summary>
    private void Banner_Click(object sender, MouseButtonEventArgs e)
    {
        if (!Doc.CanUseExpertMode || Doc.ExpertMode) return;
        if (++_bannerTaps < 7) return;
        _bannerTaps = 0;
        EnterExpertMode();
    }

    private void EnterExpertMode()
    {
        if (!Doc.CanUseExpertMode || Doc.ExpertMode) return;
        if (new ExpertWindow { Owner = _main }.ShowDialog() == true)
        {
            Doc.SetExpertMode(true);
            RenderBanner();
            RefreshTable();
        }
    }

    private void UpdateChangedCount()
    {
        int n = Doc.ChangedTables().Count;
        BtnChanged.Content = n == 0 ? "No changes yet" : $"● {n} table{(n == 1 ? "" : "s")} changed";
        BtnChanged.Foreground = n == 0 ? (Brush)FindResource("Muted") : new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x1C));
    }

    private void ChangedCount_Click(object sender, RoutedEventArgs e)
    {
        TglChanged.IsChecked = !(TglChanged.IsChecked == true);
        RebuildList();
    }

    // ------------------------------------------------------------ table list

    private void RebuildList()
    {
        var q = Search.Text.Trim();
        SearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool showAll = TglAll.IsChecked == true, changedOnly = TglChanged.IsChecked == true, starredOnly = TglStarred.IsChecked == true;
        var starred = new HashSet<string>(Settings.Current.Starred);
        var changed = new HashSet<string>(Doc.ChangedTables());
        foreach (var i in _all) i.Mark = changed.Contains(i.Name) ? "●" : starred.Contains(i.Name) ? "★" : "";

        // When searching or filtering, open every folder so matches show; otherwise keep the tidy collapsed view,
        // but make sure the folder holding the open table is open so the selection is visible.
        _forceExpandAll = words.Length > 0 || changedOnly || starredOnly;
        if (_current is { } cur && _all.FirstOrDefault(i => i.Name == cur)?.Top is { } curTop) _openCats.Add(curTop);

        _shown = _all.Where(i =>
                (showAll || words.Length > 0 || changedOnly || (i.Level <= 3 && !i.Category.Equals("Unidentified", StringComparison.OrdinalIgnoreCase))) &&
                (!changedOnly || changed.Contains(i.Name)) &&
                (!starredOnly || starred.Contains(i.Name)) &&
                words.All(w => i.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || i.Category.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var view = new ListCollectionView(_shown);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(TableItem.Top)));
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(TableItem.Sub)));
        List.SelectionChanged -= List_SelectionChanged;
        List.ItemsSource = view;
        List.SelectedItem = _shown.FirstOrDefault(i => i.Name == _current);
        List.SelectionChanged += List_SelectionChanged;

        int hidden = _all.Count - _shown.Count;
        ListFoot.Text = $"Showing {_shown.Count} of {_all.Count} tables." +
                        (!showAll && words.Length == 0 && !changedOnly && hidden > 0 ? " \"Show all\" adds advanced and unidentified ones." : "");
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, TglAll)) { Settings.Current.ShowAllTables = TglAll.IsChecked == true; Settings.Current.Save(); }
        RebuildList();
    }

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && _shown.Count > 0) { List.SelectedIndex = Math.Max(0, List.SelectedIndex); FocusSelected(); e.Handled = true; }
        else if (e.Key == Key.Enter && _shown.Count > 0) { List.SelectedIndex = Math.Max(0, List.SelectedIndex); Cells.Focus(); e.Handled = true; }
        else if (e.Key == Key.Escape) { Search.Text = ""; e.Handled = true; }
    }

    private void FocusSelected()
    {
        if (List.ItemContainerGenerator.ContainerFromItem(List.SelectedItem) is ListBoxItem li) li.Focus();
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is TableItem i) ShowTable(i.Name);
    }

    private void Step(int d)
    {
        if (_shown.Count == 0) return;
        var view = (ListCollectionView)List.ItemsSource;
        int idx = view.IndexOf(List.SelectedItem);
        int next = Math.Clamp(idx + d, 0, view.Count - 1);
        List.SelectedItem = view.GetItemAt(next);
        List.ScrollIntoView(List.SelectedItem);
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => Step(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => Step(+1);

    private void Star_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        var s = Settings.Current.Starred;
        if (!s.Remove(_current)) s.Add(_current);
        Settings.Current.Save();
        BtnStar.Content = s.Contains(_current) ? "★" : "☆";
        RebuildList();
    }

    // ------------------------------------------------------------ the open table

    private void ShowHome()
    {
        _current = null;
        _table = null;
        _switch = null;
        Live.SetTracePanelVisible(false);
        TblName.Text = Doc.Definition.RomId.XmlId + " · " + Doc.Definition.RomId.CarText;
        TblMeta.Text = $"{_all.Count} tables in this definition";
        TblDesc.Text = "";
        ToolBar.Visibility = Visibility.Collapsed;
        GridScroll.Visibility = Visibility.Collapsed;
        SwitchPanel.Visibility = Visibility.Collapsed;
        HomePanel.Visibility = Visibility.Visible;
        SetGraphVisible(false);
        SelInfo.Text = "";
    }

    private void ShowTable(string name)
    {
        _current = name;
        Msg.Text = "";
        if (TglLive.IsChecked == true) Live.SetTracePanelVisible(true);
        // Keep the folder holding this table open, so opening a table (from search, or clearing a filter) doesn't
        // hide where it lives. Only rebuilds when the folder wasn't already open — a click within one costs nothing.
        if (!_forceExpandAll && _all.FirstOrDefault(i => i.Name == name)?.Top is { } top && _openCats.Add(top))
            RebuildList();
        var def = Doc.Definition.Tables.First(t => t.Name == name);
        HomePanel.Visibility = Visibility.Collapsed;
        BtnStar.Content = Settings.Current.Starred.Contains(name) ? "★" : "☆";
        TblName.Text = name;
        TblDesc.Text = def.Description ?? "";
        _table = null;
        _switch = null;

        if (Doc.IsSwitch(def))
        {
            _switch = Doc.Switch(name);
            ToolBar.Visibility = Visibility.Collapsed;
            GridScroll.Visibility = Visibility.Collapsed;
            SetGraphVisible(false);
            if (_switch == null) { ShowError(def, name); return; }
            TblMeta.Text = $"{def.Category} · switch · {_switch.Options.Count} options";
            RenderSwitch();
            return;
        }

        SwitchPanel.Visibility = Visibility.Collapsed;
        _table = Doc.Table(name);
        if (_table == null) { ShowError(def, name); return; }
        ToolBar.Visibility = Visibility.Visible;
        GridScroll.Visibility = Visibility.Visible;
        var t = _table;
        string axes = t.Def.Type == "3D" ? $" · across: {t.X?.Name} {Units(t.X?.Units)} · down: {t.Y?.Name} {Units(t.Y?.Units)}"
                    : t.Def.Type == "2D" ? $" · down: {t.Y?.Name} {Units(t.Y?.Units)}" : "";
        var sc = t.Codec.Scaling;
        string range = sc.Min != null || sc.Max != null ? $" · allowed {sc.Min?.ToString(CultureInfo.InvariantCulture) ?? "…"} to {sc.Max?.ToString(CultureInfo.InvariantCulture) ?? "…"}" : "";
        TblMeta.Text = $"{t.Def.Category} · {(t.Cols > 1 ? $"{t.Rows}×{t.Cols}" : $"{t.Rows}")} · values in {(t.Codec.Units.Length > 0 ? t.Codec.Units : "raw units")}{range}{axes}";
        RefreshTable();
        ReapplyLogOverlay();
    }

    private static string Units(string? u) => string.IsNullOrWhiteSpace(u) ? "" : $"({u})";

    private void ShowError(TableDef def, string name)
    {
        TblMeta.Text = def.Category ?? "";
        SwitchPanel.Visibility = Visibility.Visible;
        SwitchPanel.Children.Clear();
        SwitchPanel.Children.Add(new TextBlock
        {
            Text = "RayTuned can't open this table: " + (Doc.TableError(name) ?? "unknown reason") +
                   "\nThat's usually a gap in the definition file (a missing scaling or base definition), not a problem with your ROM.",
            TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Warn"),
        });
    }

    private void RenderSwitch()
    {
        var s = _switch!;
        SwitchPanel.Visibility = Visibility.Visible;
        SwitchPanel.Children.Clear();
        int cur = s.Current(Doc.Work), stock = s.Current(Doc.Stock);
        SwitchPanel.Children.Add(new TextBlock { Text = "Pick one:", Style = (Style)FindResource("MutedText"), Margin = new Thickness(0, 0, 0, 8) });
        for (int i = 0; i < s.Options.Count; i++)
        {
            int idx = i;
            var rb = new RadioButton
            {
                Content = s.Options[i].Name + (i == stock ? "   (stock)" : ""),
                IsChecked = i == cur,
                IsEnabled = Doc.CanEdit,
                Foreground = (Brush)FindResource("Text"),
                Margin = new Thickness(0, 4, 0, 4),
                FontSize = 14,
                GroupName = "sw",
            };
            rb.Checked += (_, _) =>
            {
                if (s.Current(Doc.Work) == idx) return;
                try { Doc.SetSwitch(s, idx); }
                catch (Exception ex) { Msg.Text = ex.Message; RenderSwitch(); }
            };
            SwitchPanel.Children.Add(rb);
        }
        if (cur < 0)
            SwitchPanel.Children.Add(new TextBlock
            {
                Text = $"Right now the ROM holds {Convert.ToHexString(Doc.Work, s.Address, s.Length)}, which isn't one of the options. Leave it unless you know why.",
                TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Warn"), Margin = new Thickness(0, 8, 0, 0),
            });
        SelInfo.Text = cur == stock ? "Same as stock." : "Changed from stock.";
    }

    private void RefreshTable()
    {
        if (_switch != null) { RenderSwitch(); return; }
        if (_table == null) return;
        var t = _table;
        bool showStock = TglStock.IsChecked == true;
        double[] v;
        try { v = showStock ? Doc.StockValues(t) : Doc.Values(t); }
        catch (Exception e) { Msg.Text = e.Message; return; }
        var changed = Enumerable.Range(0, t.Cells).Select(i => !showStock && Doc.IsCellChanged(t, i)).ToArray();
        string[] xl = t.X?.Labels(Doc.Work) ?? new[] { t.Codec.Units.Length > 0 ? t.Codec.Units : "Value" };
        string[] yl = t.Y?.Labels(Doc.Work) ?? Enumerable.Range(1, t.Rows).Select(i => t.Rows == 1 ? "" : i.ToString()).ToArray();
        Cells.ReadOnly = !Doc.CanEdit || showStock;
        Cells.Show(t, v, changed, xl, yl);

        if (t.Rows > 1 && t.Cols > 1) { SetGraphVisible(true); Surface.Visibility = Visibility.Visible; Line.Visibility = Visibility.Collapsed; Surface.Show(v, t.Rows, t.Cols); }
        else if (t.Rows > 1)
        {
            SetGraphVisible(true);
            Surface.Visibility = Visibility.Collapsed;
            Line.Visibility = Visibility.Visible;
            var x = t.Y?.Values(Doc.Work) ?? Enumerable.Range(1, t.Rows).Select(i => (double)i).ToArray();
            Line.Show(x, v, t.Y?.Units ?? "", t.Codec.Units, t.Codec.Format);
        }
        else SetGraphVisible(false);
        BtnUndo.IsEnabled = Doc.CanUndo;
        BtnRedo.IsEnabled = Doc.CanRedo;
        BtnUndo.ToolTip = Doc.UndoText is string u ? $"Undo: {u} (Ctrl+Z)" : "Nothing to undo";
        BtnRedo.ToolTip = Doc.RedoText is string r ? $"Redo: {r} (Ctrl+Y)" : "Nothing to redo";
        UpdateSelInfo();
    }

    private void SetGraphVisible(bool on)
    {
        GraphRow.Height = on ? new GridLength(Math.Max(GraphRow.ActualHeight, 240)) : new GridLength(0);
        GraphSplit.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSelInfo()
    {
        if (_table == null) return;
        var t = _table;
        var sel = Cells.Selection;
        double[] v, s;
        try { v = Doc.Values(t); s = Doc.StockValues(t); } catch { return; }
        var idx = sel.Cells().Select(c => t.Index(c.Row, c.Col)).Where(i => i < t.Cells).ToList();
        if (idx.Count == 0) return;
        var f = t.Codec.Format;
        if (idx.Count == 1)
        {
            int i = idx[0];
            string where = (t.X != null ? $"{t.X.Name} {t.X.Labels(Doc.Work)[sel.Left]}" : "") +
                           (t.Y != null ? $"{(t.X != null ? ", " : "")}{t.Y.Name} {t.Y.Labels(Doc.Work)[sel.Top]}" : "");
            string diff = Math.Abs(v[i] - s[i]) > 1e-12 ? $"  ·  stock {f(s[i])} ({(v[i] - s[i] >= 0 ? "+" : "")}{f(v[i] - s[i])}{(s[i] != 0 ? $", {(v[i] / s[i] - 1) * 100:+0.0;-0.0}%" : "")})" : "  ·  same as stock";
            SelInfo.Text = $"{(where.Length > 0 ? where + ":  " : "")}{f(v[i])} {t.Codec.Units}{diff}";
        }
        else
        {
            var vals = idx.Select(i => v[i]).ToList();
            SelInfo.Text = $"{sel.Rows}×{sel.Cols} selected  ·  min {f(vals.Min())}  ·  max {f(vals.Max())}  ·  average {f(vals.Average())} {t.Codec.Units}";
        }
    }

    // ------------------------------------------------------------ editing

    private void OnDocChanged()
    {
        RefreshTable();
        RebuildListMarksOnly();
        UpdateChangedCount();
        RenderRomDetails();
        // In Suggested mode the current values just moved, so recompute what's left to suggest.
        if (_table != null && _overlayDisplay == OverlayDisplay.Suggested) ApplyOverlay();
    }

    private void RebuildListMarksOnly()
    {
        // Only the marks change; rebuilding keeps it simple and the list is quick to build.
        var keep = List.SelectedItem;
        RebuildList();
        if (keep is TableItem k) List.SelectedItem = _shown.FirstOrDefault(i => i.Name == k.Name);
    }

    private bool ReadyToEdit()
    {
        if (_table == null) return false;
        if (!Doc.CanEdit) { Msg.Text = "This ROM is view-only."; return false; }
        if (TglStock.IsChecked == true) { Msg.Text = "Turn off \"Show stock values\" to edit."; return false; }
        return true;
    }

    private void ApplyTool(Func<double[], List<(int, double)>> make, string what)
    {
        if (!ReadyToEdit()) return;
        try
        {
            var values = make(Doc.Values(_table!));
            Doc.SetValues(_table!, values, $"{what} ({values.Count} cell{(values.Count == 1 ? "" : "s")} in {_table!.Name})");
            Msg.Text = "";
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException)
        {
            Msg.Text = "Not changed: " + e.Message;
        }
    }

    private static bool TryNumber(string s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ||
        double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out v);

    private bool ValueFromBox(out double v)
    {
        if (TryNumber(ValueBox.Text.Trim(), out v)) return true;
        Msg.Text = "Type a number in the box first.";
        ValueBox.Focus();
        return false;
    }

    private void Cells_ValueTyped(string text)
    {
        if (!TryNumber(text, out var v)) { Msg.Text = $"\"{text}\" isn't a number."; return; }
        ApplyTool(_ => TableTools.Set(_table!, Cells.Selection, v), $"Set to {text}");
    }

    private void Set_Click(object sender, RoutedEventArgs e) { if (ValueFromBox(out var v)) ApplyTool(_ => TableTools.Set(_table!, Cells.Selection, v), $"Set to {v}"); }
    private void Add_Click(object sender, RoutedEventArgs e) { if (ValueFromBox(out var v)) ApplyTool(x => TableTools.Add(_table!, x, Cells.Selection, v), $"Add {v}"); }
    private void Percent_Click(object sender, RoutedEventArgs e) { if (ValueFromBox(out var v)) ApplyTool(x => TableTools.Percent(_table!, x, Cells.Selection, v), $"Change by {v}%"); }

    private void ValueBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Set_Click(sender, e); e.Handled = true; }
    }

    private void Interpolate_Click(object sender, RoutedEventArgs e)
    {
        if (_table == null) return;
        if (Cells.Selection.Count < 3) { Msg.Text = "Select at least 3 cells in a row, column or block to interpolate."; return; }
        ApplyTool(x => TableTools.Interpolate(_table!, x, Cells.Selection, _table!.X?.Values(Doc.Work), _table!.Y?.Values(Doc.Work)), "Interpolate");
    }

    private void Smooth_Click(object sender, RoutedEventArgs e) => ApplyTool(x => TableTools.Smooth(_table!, x, Cells.Selection), "Smooth");

    private void Undo_Click(object sender, RoutedEventArgs e) => DoUndo();
    private void Redo_Click(object sender, RoutedEventArgs e) => DoRedo();

    private void DoUndo()
    {
        var ed = Doc.Undo();
        if (ed != null) { GoTo(ed.Table); Msg.Text = $"Undid: {ed.Description}"; }
    }

    private void DoRedo()
    {
        var ed = Doc.Redo();
        if (ed != null) { GoTo(ed.Table); Msg.Text = $"Redid: {ed.Description}"; }
    }

    /// <summary>Opens a table by name (used from the command line), optionally selecting "r1,c1,r2,c2".</summary>
    public void SelectTable(string name, string? select)
    {
        var match = _all.FirstOrDefault(i => i.Name == name) ?? _all.FirstOrDefault(i => i.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (match == null) return;
        GoTo(match.Name);
        if (select?.Split(',').Select(int.Parse).ToArray() is { Length: 4 } s) Cells.SetSelectionPublic(s[0], s[1], s[2], s[3]);
    }

    /// <summary>Opens a table even if the current filter hides it.</summary>
    private void GoTo(string name)
    {
        if (_current == name) return;
        var item = _shown.FirstOrDefault(i => i.Name == name);
        if (item != null) { List.SelectedItem = item; List.ScrollIntoView(item); }
        else ShowTable(name);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_table == null) return;
        Clipboard.SetText(TableTools.Copy(_table, TglStock.IsChecked == true ? Doc.StockValues(_table) : Doc.Values(_table), Cells.Selection));
        Msg.Text = $"Copied {Cells.Selection.Count} cell{(Cells.Selection.Count == 1 ? "" : "s")}.";
    }

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        if (!Clipboard.ContainsText()) { Msg.Text = "Nothing to paste."; return; }
        var text = Clipboard.GetText();
        ApplyTool(_ => TableTools.Paste(_table!, Cells.Selection, text), "Paste");
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        if (!ReadyToEdit()) return;
        try { Doc.RevertTable(_table!); Msg.Text = $"{_table!.Name} is back to stock."; }
        catch (Exception ex) { Msg.Text = ex.Message; }
    }

    private void TglStock_Click(object sender, RoutedEventArgs e) => RefreshTable();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        bool inText = Keyboard.FocusedElement is TextBox;
        if (ctrl && e.Key == Key.S) { Save_Click(this, e); e.Handled = true; }
        else if (ctrl && e.Key == Key.F) { Search.Focus(); Search.SelectAll(); e.Handled = true; }
        else if (inText) return;
        else if (ctrl && e.Key == Key.Z) { DoUndo(); e.Handled = true; }
        else if (ctrl && e.Key == Key.Y) { DoRedo(); e.Handled = true; }
        else if (ctrl && e.Key == Key.C) { Copy_Click(this, e); e.Handled = true; }
        else if (ctrl && e.Key == Key.V) { Paste_Click(this, e); e.Handled = true; }
        else if (e.Key == Key.PageDown && Keyboard.Modifiers == ModifierKeys.Control) { Step(+1); e.Handled = true; }
    }

    // ------------------------------------------------------------ saving

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!Doc.CanEdit) { Msg.Text = "This ROM is view-only, so it can't be saved as a tune."; return; }
        var changed = Doc.ChangedTables();
        if (changed.Count == 0) { Msg.Text = "Nothing has changed from stock yet."; return; }
        var w = new SaveTuneWindow(Doc, changed) { Owner = _main };
        if (w.ShowDialog() != true) return;

        var id = Doc.Status.Layout?.CalId(Doc.Stock) ?? Doc.Definition.RomId.XmlId;
        var dlg = new SaveFileDialog
        {
            Title = "Save tune",
            Filter = "ROM file (*.bin)|*.bin",
            FileName = $"{id}_RayTune_{DateTime.Now:yyyy-MM-dd_HHmm}.bin",
            InitialDirectory = Path.GetDirectoryName(Doc.FilePath),
        };
        if (dlg.ShowDialog(_main) != true) return;
        if (Doc.Status.Kind == RomKind.Stock && string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(Doc.FilePath), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(_main, "That's your stock backup. Pick a different name so you keep the original.", "Keep your stock ROM", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            var tuned = Doc.BuildTune();
            File.WriteAllBytes(dlg.FileName, tuned);
            Doc.MarkSaved();
            Msg.Text = "";
            MessageBox.Show(_main, $"Saved {Path.GetFileName(dlg.FileName)}.\n\n{changed.Count} table{(changed.Count == 1 ? "" : "s")} changed. Checksums fixed, and the file passed RayTuned's check.",
                "Tune saved", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(_main, $"The tune wasn't saved:\n\n{ex.Message}", "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        var restored = Doc.Status.Restored;
        if (restored == null || !Doc.Status.CanRestoreStock) return;
        var dlg = new SaveFileDialog
        {
            Title = "Save the factory ROM",
            Filter = "ROM file (*.bin)|*.bin",
            FileName = $"{Doc.Status.Block!.BaseRomId}_stock_rebuilt.bin",
            InitialDirectory = Path.GetDirectoryName(Doc.FilePath),
        };
        if (dlg.ShowDialog(_main) != true) return;
        File.WriteAllBytes(dlg.FileName, restored);
        Msg.Text = $"Saved the factory ROM as {Path.GetFileName(dlg.FileName)}.";
    }
}

/// <summary>Shows what's about to be saved and anything to know before flashing it.</summary>
public sealed class SaveTuneWindow : RtDialog
{
    public SaveTuneWindow(TuneDocument doc, List<string> changed) : base("Save tune", 560)
    {
        var st = doc.Status;
        Para($"This saves a new tune: the factory {st.Layout?.CalId(doc.Stock) ?? doc.Definition.RomId.XmlId} ROM plus your changes, " +
             "with the checksums fixed. RayTuned writes no marking of any kind into the file, so keep your stock backup — that's how you return to factory. " +
             "Reopening this tune later edits it in expert mode.", false);
        Para($"Changed ({changed.Count}):");
        var list = new TextBlock
        {
            Text = string.Join("\n", changed.Take(30).Select(n => "• " + n)) + (changed.Count > 30 ? $"\n…and {changed.Count - 30} more" : ""),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 0, 10),
        };
        Body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        if (st.Layout == RomLayout.Fa20dDenso)
            Para("FR-S / BRZ / 86: RayTuned can't write to these cars. Flash this file with EcuFlash over a cable, and keep your stock backup.", false)
                .Foreground = (Brush)Application.Current.Resources["Warn"];
        else
            Para("Writing tunes to the car isn't in RayTuned yet: it stays locked until it's proven on a bench ECU.");
        if (doc.ExpertMode)
            Para("Expert mode: this ROM wasn't on RayTuned's factory list.", false).Foreground = (Brush)Application.Current.Resources["Warn"];
        AddButton("Cancel", () => DialogResult = false);
        AddButton("Choose where to save…", () => DialogResult = true, primary: true);
    }
}
