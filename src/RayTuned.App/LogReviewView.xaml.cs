using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// The "Review a log" screen: open a saved log, find the wide-open-throttle pulls, estimate power with a
/// virtual dyno, and turn the fuel data into MAF-scaling corrections. All the maths lives in RayTuned.Core
/// (<see cref="LoggedData"/>, <see cref="PullDetector"/>, <see cref="VirtualDyno"/>, <see cref="MafTuner"/>);
/// this view just drives it and draws the result.
/// </summary>
public partial class LogReviewView : UserControl
{
    private readonly MainWindow _main;
    private LoggedData? _log;
    private string? _logPath;
    private LogMeta? _logMeta;
    private IReadOnlyList<Pull> _pulls = Array.Empty<Pull>();
    private bool _hasSpeed;
    private bool _loading;

    private IReadOnlyList<MafObservation> _obs = Array.Empty<MafObservation>();
    private TuneDocument? _romDoc;
    private RomTable? _mafTable;
    private IReadOnlyList<MafSuggestion> _suggestions = Array.Empty<MafSuggestion>();
    private bool _ready; // controls aren't all built until the ctor finishes; ignore input events until then

    /// <summary>Set before showing to auto-load the newest log once the view lays out (offline screenshot path).</summary>
    public bool AutoLoadNewest { get; set; }

    public LogReviewView(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        PopulateRecent();
        _ready = true;
        Loaded += (_, _) => { if (AutoLoadNewest) LoadNewest(); };
    }

    /// <summary>Load the most recent saved log (used by the offline screenshot path).</summary>
    public void LoadNewest() { if (CmbRecent.Items.Count > 0) CmbRecent.SelectedIndex = 0; }

    /// <summary>Scroll the "Channels over time" panel into view (offline screenshot path).</summary>
    public void ScrollToTimeline() { UpdateLayout(); Scroller.ScrollToBottom(); }

    /// <summary>Scroll the "Auto-tune a table" panel into view (offline screenshot path).</summary>
    public void ScrollToAutoTune() { UpdateLayout(); AutoTunePanel.BringIntoView(); UpdateLayout(); }

    /// <summary>Scroll the "Log analysis" charts (histogram/scatter/correlation) into view (offline screenshot path).</summary>
    public void ScrollToAnalysis()
    {
        UpdateLayout();
        AnalysisPanel.BringIntoView();
        UpdateLayout();
        DrawHistogram(); DrawScatter(); DrawCorrelation();
    }

    /// <summary>Overlay the second-newest saved log as the comparison (offline screenshot path).</summary>
    public void CompareWithSecondNewestForDemo()
    {
        if (CmbRecent.Items.Count >= 2 && CmbRecent.Items[1] is RecentLog r) LoadCompare(r.Path);
    }

    private sealed record RecentLog(string Path)
    {
        public string Name => System.IO.Path.GetFileName(Path);
        public override string ToString() => Name;
    }

    private void PopulateRecent()
    {
        var logs = new DataLogger(DataLogger.DefaultDir).List().Select(p => new RecentLog(p)).ToList();
        CmbRecent.DisplayMemberPath = nameof(RecentLog.Name);
        CmbRecent.ItemsSource = logs;
        CmbRecent.SelectedIndex = -1;
        if (logs.Count == 0) TxtStatus.Text = "No saved logs yet. Log a drive first, then come back here.";
    }

    // ---------- loading ----------

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open a log",
            Filter = "RayTuned / RomRaider logs (*.csv)|*.csv|All files (*.*)|*.*",
            InitialDirectory = Directory.Exists(DataLogger.DefaultDir) ? DataLogger.DefaultDir : null,
        };
        if (dlg.ShowDialog(_main) == true) LoadLog(dlg.FileName);
    }

    private void Recent_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (CmbRecent.SelectedItem is RecentLog r) LoadLog(r.Path);
    }

    private void LoadLog(string path)
    {
        try
        {
            _log = LoggedData.Load(path);
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"Couldn't read {System.IO.Path.GetFileName(path)}: {ex.Message}";
            return;
        }
        _logPath = path;
        _logMeta = LogMeta.ForCsv(path); // the .meta.json beside it, if RayTuned wrote the log

        _loading = true;
        _pulls = PullDetector.Find(_log);
        _hasSpeed = _log.Role("speed") >= 0;
        _obs = MafTuner.Observe(_log);
        _romDoc = null; _mafTable = null; _suggestions = Array.Empty<MafSuggestion>();

        double dur = _log.RowCount > 0 ? _log.TimeS[^1] : 0;
        double hz = dur > 0 ? _log.RowCount / dur : 0;
        _loadedName = System.IO.Path.GetFileName(path);
        TxtStatus.Text = $"Loaded {_loadedName}";
        TxtSummary.Text = $"{_log.RowCount} samples over {dur:F1} s ({hz:F0} Hz) · {_log.ColCount - 1} channels · " +
                          $"{_pulls.Count} wide-open-throttle pull{(_pulls.Count == 1 ? "" : "s")} found.";
        SummaryPanel.Visibility = Visibility.Visible;

        // Pull picker.
        CmbPull.Items.Clear();
        for (int i = 0; i < _pulls.Count; i++)
        {
            var p = _pulls[i];
            CmbPull.Items.Add($"Pull {i + 1}:  {p.RpmStart:F0} → {p.RpmEnd:F0} rpm  ·  {p.DurationS:F1} s");
        }
        DynoPanel.Visibility = _pulls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        GearInputs.Visibility = TyreInputs.Visibility = _hasSpeed ? Visibility.Collapsed : Visibility.Visible;
        if (_pulls.Count > 0) CmbPull.SelectedIndex = 0;

        // MAF panel.
        MafPanel.Visibility = Visibility.Visible;
        MafGrid.Visibility = Visibility.Collapsed;
        BtnCopyMaf.IsEnabled = BtnSaveMaf.IsEnabled = false;
        if (_obs.Count == 0)
            TxtMafStatus.Text = "This log has no MAF-sensor voltage channel, so MAF scaling can't be lined up with the table. " +
                                "Add \"MAF Sensor Voltage\" (and AFR + fuel trims) to what you log, then drive and re-open the log.";
        else
            TxtMafStatus.Text = $"{_obs.Count} usable fuel samples. Load the ROM this log came from to see corrections.";

        BuildTimeline();
        BuildInsights();
        BuildAnalysis();
        BuildAutoTune();

        _loading = false;
        ComputeDyno();
    }

    private static double ParseOr(TextBox box, double fallback) =>
        double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && v > 0 ? v : fallback;

    private void Pull_Changed(object sender, SelectionChangedEventArgs e) => ComputeDyno();
    private void DynoInput_Changed(object sender, TextChangedEventArgs e) { if (_ready && !_loading) ComputeDyno(); }
    private void Chart_SizeChanged(object sender, SizeChangedEventArgs e) { if (_ready && _dyno != null) DrawChart(_dyno); }

    // ---------- virtual dyno ----------

    private DynoResult? _dyno;

    private void ComputeDyno()
    {
        if (_log == null || _pulls.Count == 0 || CmbPull.SelectedIndex < 0) { _dyno = null; Chart.Children.Clear(); return; }
        var pull = _pulls[CmbPull.SelectedIndex];

        double weight = ParseOr(TxtWeight, 3500);
        double lossPct = ParseOr(TxtLoss, 15);
        var p = new DynoParams { WeightLb = weight, DrivetrainLoss = Math.Clamp(lossPct / 100.0, 0, 0.4) };

        double? ratio = _hasSpeed ? null : ParseOr(TxtRatio, 5.1);
        double tyre = ParseOr(TxtTyre, 26);
        _dyno = VirtualDyno.ForPull(_log, pull, p, ratio, tyre);

        if (_dyno.HasData)
        {
            TxtPeaks.Text = $"Peak {_dyno.PeakCrankHp:F0} hp @ {_dyno.PeakHpRpm:F0} rpm   ·   " +
                            $"{_dyno.PeakTorqueLbFt:F0} lb-ft @ {_dyno.PeakTorqueRpm:F0} rpm   " +
                            $"(≈{_dyno.PeakWheelHp:F0} whp)";
            TxtDynoNote.Text = _hasSpeed
                ? "Speed came from the log's vehicle-speed channel."
                : "No speed channel in this log, so speed is derived from RPM and the overall ratio above. Set the ratio for the gear you pulled in.";
        }
        else
        {
            TxtPeaks.Text = "Not enough clean acceleration in this pull to estimate power.";
            TxtDynoNote.Text = "";
        }
        DrawChart(_dyno);
    }

    private void DrawChart(DynoResult dyno)
    {
        Chart.Children.Clear();
        double w = Chart.ActualWidth, h = Chart.ActualHeight;
        if (w < 20 || h < 20 || !dyno.HasData) return;

        const double padL = 44, padR = 44, padT = 14, padB = 24;
        double x0 = padL, x1 = w - padR, y0 = h - padB, y1 = padT;

        double rpmMin = dyno.Curve.Min(c => c.Rpm), rpmMax = dyno.Curve.Max(c => c.Rpm);
        double hpMax = Math.Max(10, dyno.Curve.Max(c => c.CrankHp));
        double tqMax = Math.Max(10, dyno.Curve.Max(c => c.CrankTorqueLbFt));
        double axisMax = Math.Ceiling(Math.Max(hpMax, tqMax) / 50) * 50;
        if (rpmMax <= rpmMin) rpmMax = rpmMin + 1;

        double XAt(double rpm) => x0 + (rpm - rpmMin) / (rpmMax - rpmMin) * (x1 - x0);
        double YAt(double val) => y0 - val / axisMax * (y0 - y1);

        var line = (Brush)FindResource("Line");
        var muted = (Brush)FindResource("Muted");

        // Gridlines + Y labels (shared 0..axisMax scale for hp and torque).
        for (int i = 0; i <= 4; i++)
        {
            double val = axisMax * i / 4;
            double y = YAt(val);
            Chart.Children.Add(new Line { X1 = x0, X2 = x1, Y1 = y, Y2 = y, Stroke = line, StrokeThickness = 1, Opacity = 0.5 });
            AddText($"{val:F0}", x0 - 40, y - 9, muted, 11, 36, TextAlignment.Right);
        }
        // X labels (rpm).
        for (int i = 0; i <= 4; i++)
        {
            double rpm = rpmMin + (rpmMax - rpmMin) * i / 4;
            double x = XAt(rpm);
            AddText($"{rpm:F0}", x - 24, y0 + 4, muted, 11, 48, TextAlignment.Center);
        }

        Chart.Children.Add(Curve(dyno.Curve, c => c.CrankHp, XAt, YAt, (Brush)FindResource("Accent")));
        Chart.Children.Add(Curve(dyno.Curve, c => c.CrankTorqueLbFt, XAt, YAt, (Brush)FindResource("Warn")));

        // Legend.
        AddText("■ Power (hp)", x0 + 6, y1 + 2, (Brush)FindResource("Accent"), 12, 120, TextAlignment.Left);
        AddText("■ Torque (lb-ft)", x0 + 120, y1 + 2, (Brush)FindResource("Warn"), 12, 140, TextAlignment.Left);
    }

    private static Polyline Curve(IReadOnlyList<DynoPoint> pts, Func<DynoPoint, double> val, Func<double, double> XAt, Func<double, double> YAt, Brush brush)
    {
        var poly = new Polyline { Stroke = brush, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        foreach (var c in pts) poly.Points.Add(new Point(XAt(c.Rpm), YAt(val(c))));
        return poly;
    }

    private void AddText(string text, double x, double y, Brush brush, double size, double width, TextAlignment align)
    {
        var tb = new TextBlock { Text = text, Foreground = brush, FontSize = size, Width = width, TextAlignment = align };
        Canvas.SetLeft(tb, x);
        Canvas.SetTop(tb, y);
        Chart.Children.Add(tb);
    }

    // ---------- MAF auto-tune ----------

    private sealed record SugRow(double Voltage, double Current, double Suggested, string Delta, string Samples);

    private void LoadRom_Click(object sender, RoutedEventArgs e)
    {
        if (_obs.Count == 0) return;
        var dlg = new OpenFileDialog
        {
            Title = "Open the ROM this log came from",
            Filter = "ROM files (*.bin;*.hex;*.rom)|*.bin;*.hex;*.rom|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(_main) != true) return;

        try
        {
            var rom = File.ReadAllBytes(dlg.FileName);
            MainWindow.Library.Refresh();
            var matches = MainWindow.Library.MatchesFor(rom);
            if (matches.Count == 0)
            {
                TxtMafStatus.Text = "No definition matched that ROM, so the MAF table can't be found. Open it in the editor first, or add its definition folder.";
                return;
            }
            var def = MainWindow.Library.Resolve(matches[0]);
            var doc = new TuneDocument(dlg.FileName, rom, def);
            var table = FindMafTable(doc);
            var (volts, current) = table != null ? AxisAndValues(doc, table) : (null, null);
            if (table == null || volts == null || current == null)
            {
                TxtMafStatus.Text = "That ROM's definition has no MAF-sensor scaling table with a voltage axis.";
                return;
            }

            _romDoc = doc; _mafTable = table;
            _suggestions = MafTuner.Suggest(volts, current, _obs);
            ShowSuggestions();
        }
        catch (Exception ex)
        {
            TxtMafStatus.Text = $"Couldn't read that ROM: {ex.Message}";
        }
    }

    private void ShowSuggestions()
    {
        int changed = _suggestions.Count(s => s.Changed);
        int enoughData = _suggestions.Count(s => s.Samples >= 6);
        MafGrid.ItemsSource = _suggestions.Select(s => new SugRow(
            s.Voltage, s.Current, s.Suggested,
            s.Changed ? $"{s.ChangePct:+0.0;-0.0}%" : "—",
            s.Samples.ToString())).ToList();
        MafGrid.Visibility = Visibility.Visible;
        BtnCopyMaf.IsEnabled = true;
        BtnSaveMaf.IsEnabled = changed > 0;
        TxtMafStatus.Text = $"{_mafTable!.Name}: {enoughData} of {_suggestions.Count} breakpoints had enough data; " +
                            $"{changed} would change. Changes are capped at 25% per pass — re-log and repeat to converge. " +
                            "Review every number before you write it.";
    }

    private void CopyMaf_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder("MAF voltage\tCurrent\tSuggested\tChange %\tSamples\n");
        foreach (var s in _suggestions)
            sb.Append($"{s.Voltage.ToString("F3", CultureInfo.InvariantCulture)}\t{s.Current.ToString("F2", CultureInfo.InvariantCulture)}\t" +
                      $"{s.Suggested.ToString("F2", CultureInfo.InvariantCulture)}\t{s.ChangePct.ToString("F1", CultureInfo.InvariantCulture)}\t{s.Samples}\n");
        try { Clipboard.SetText(sb.ToString()); TxtMafStatus.Text = "Copied the table to the clipboard."; }
        catch (Exception ex) { TxtMafStatus.Text = $"Couldn't copy: {ex.Message}"; }
    }

    private void SaveMaf_Click(object sender, RoutedEventArgs e)
    {
        if (_romDoc is not { } doc || _mafTable is not { } table) return;
        if (!doc.CanEdit)
        {
            TxtMafStatus.Text = "That ROM is view-only (unrecognised), so a corrected tune can't be built from it here. Open it in the editor and use \"Edit anyway\".";
            return;
        }

        var writes = new List<(int Index, double Value)>();
        for (int i = 0; i < _suggestions.Count; i++)
            if (_suggestions[i].Changed) writes.Add((i, _suggestions[i].Suggested));
        if (writes.Count == 0) return;

        var confirm = MessageBox.Show(_main,
            $"Write {writes.Count} corrected value{(writes.Count == 1 ? "" : "s")} into \"{table.Name}\" and save a new tune?\n\n" +
            "This is auto-tune output — double-check it in the editor and log again before you flash it.",
            "Save corrected tune", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.OK) return;

        try
        {
            doc.SetValues(table, writes, $"MAF scaling auto-tune ({writes.Count} breakpoints)");
            var dlg = new SaveFileDialog
            {
                Title = "Save corrected tune",
                Filter = "ROM file (*.bin)|*.bin",
                FileName = $"{doc.Definition.RomId.XmlId}_MAFtune_{DateTime.Now:yyyy-MM-dd_HHmm}.bin",
            };
            if (dlg.ShowDialog(_main) == true)
            {
                File.WriteAllBytes(dlg.FileName, doc.BuildTune());
                Settings.Current.AddRecent(dlg.FileName);
                TxtMafStatus.Text = $"Saved {System.IO.Path.GetFileName(dlg.FileName)}. Open it in the editor to review, then log again.";
            }
        }
        catch (Exception ex)
        {
            TxtMafStatus.Text = $"Couldn't save the tune: {ex.Message}";
        }
    }

    /// <summary>The MAF-sensor scaling table in this ROM's definition, if it has one with a voltage axis.</summary>
    private static RomTable? FindMafTable(TuneDocument doc)
    {
        RomTable? Try(Func<string, bool> match)
        {
            foreach (var def in doc.Definition.Tables)
            {
                var n = def.Name.ToLowerInvariant();
                if (!match(n)) continue;
                RomTable? t;
                try { t = doc.Table(def.Name); } catch { continue; }
                if (t == null) continue;
                var (volts, _) = AxisAndValues(doc, t);
                if (volts != null) return t;
            }
            return null;
        }
        // Prefer an explicit "MAF ... scaling/sensor" table, then anything MAF with a voltage axis.
        return Try(n => n.Contains("maf") && (n.Contains("scal") || n.Contains("sensor")))
            ?? Try(n => n.Contains("mass air"))
            ?? Try(n => n.Contains("maf"));
    }

    /// <summary>The voltage axis and current values of a 1-axis MAF table, or (null, null) if it isn't one.</summary>
    private static (double[]? Volts, double[]? Values) AxisAndValues(TuneDocument doc, RomTable t)
    {
        TableAxis? axis = t.Cols == 1 ? t.Y : t.Rows == 1 ? t.X : null;
        if (axis == null) return (null, null);

        // The voltage breakpoints come from the axis values, or from its labels when the axis is static
        // (Subaru defs store the MAF voltage axis as fixed labels, not bytes in the ROM).
        var volts = axis.Values(doc.Work);
        if (volts == null || volts.Length == 0)
        {
            var labels = axis.Labels(doc.Work);
            if (labels.Length == 0) return (null, null);
            var parsed = new double[labels.Length];
            for (int i = 0; i < labels.Length; i++)
                if (!double.TryParse(labels[i], NumberStyles.Float, CultureInfo.InvariantCulture, out parsed[i]))
                    return (null, null);
            volts = parsed;
        }

        // Must look like a MAF voltage axis: named for voltage, rising within sensor range.
        bool voltish = (axis.Name + " " + axis.Units).ToLowerInvariant().Contains("volt")
                       && volts[0] >= 0 && volts[^1] <= 6;
        if (!voltish) return (null, null);
        var values = doc.Values(t);
        return values.Length == volts.Length ? (volts, values) : (null, null);
    }

    // ---------- channels over time: plot, scrub, overlay ----------

    /// <summary>One plottable channel: where it is in log A (and the compare log B), with a colour and whether it's shown.</summary>
    private sealed class Channel
    {
        public required string Role;
        public required string Name;
        public required string Unit;
        public required Color Colour;
        public int ColA;
        public int ColB = -1;
        public bool Selected;
    }

    private LoggedData? _logB;
    private string? _logBName;
    private string? _logAName;
    private string? _loadedName;
    private readonly List<Channel> _channels = new();
    private double _cursorT;

    // Candidate channels in priority order, with a distinct colour each. Only those present in the log appear.
    private static readonly (string Role, string Name, Color Colour)[] Candidates =
    {
        ("rpm",     "RPM",     Color.FromRgb(0x5B, 0x9D, 0xF6)),
        ("boost",   "Boost",   Color.FromRgb(0xF0, 0x9A, 0x3A)),
        ("map",     "MAP",     Color.FromRgb(0xE0, 0x6C, 0x2A)),
        ("afr",     "AFR",     Color.FromRgb(0x4C, 0xC2, 0x7A)),
        ("cmdAfr",  "Cmd AFR", Color.FromRgb(0x2E, 0x9E, 0x8F)),
        ("timing",  "Timing",  Color.FromRgb(0xC9, 0x7B, 0xE0)),
        ("fbkc",    "FBKC",    Color.FromRgb(0xE2, 0x5A, 0x5A)),
        ("flkc",    "FLKC",    Color.FromRgb(0xE2, 0x8A, 0xA8)),
        ("dam",     "DAM",     Color.FromRgb(0xD8, 0xC2, 0x2A)),
        ("mafv",    "MAF V",   Color.FromRgb(0x8A, 0xB0, 0x5A)),
        ("throttle","Throttle",Color.FromRgb(0x9A, 0xA2, 0xAF)),
        ("speed",   "Speed",   Color.FromRgb(0x6C, 0x8C, 0xC0)),
        ("iat",     "IAT",     Color.FromRgb(0xC0, 0x90, 0x60)),
        ("coolant", "Coolant", Color.FromRgb(0xB0, 0x60, 0x60)),
        ("load",    "Load",    Color.FromRgb(0x70, 0xB0, 0xB0)),
    };

    // Default to the handful that matter most for a tuning pull, whichever are present.
    private static readonly string[] DefaultOn = { "rpm", "afr", "boost", "cmdAfr", "timing", "fbkc" };

    private void BuildTimeline()
    {
        _channels.Clear();
        _logB = null; _logBName = null;
        TxtCompareInfo.Text = "";
        if (_log == null) { TimelinePanel.Visibility = Visibility.Collapsed; return; }
        _logAName = _loadedName;

        foreach (var (role, name, colour) in Candidates)
        {
            int col = _log.Role(role);
            if (col < 0) continue;
            _channels.Add(new Channel { Role = role, Name = name, Unit = UnitOf(_log.Headers[col]), Colour = colour, ColA = col });
        }

        if (_channels.Count == 0) { TimelinePanel.Visibility = Visibility.Collapsed; return; }

        int picked = 0;
        foreach (var ch in _channels)
            if (DefaultOn.Contains(ch.Role) && picked < 4) { ch.Selected = true; picked++; }
        if (picked == 0) _channels[0].Selected = true; // always show at least one

        BuildChips();
        BtnCompare.IsEnabled = true;
        BtnCompare.Content = "Compare a second log…";

        double dur = _log.RowCount > 0 ? _log.TimeS[^1] : 0;
        Scrub.Maximum = Math.Max(0.01, dur);
        _cursorT = dur * 0.6; // start mid-drive so the readout isn't empty
        Scrub.Value = _cursorT;

        TimelinePanel.Visibility = Visibility.Visible;
        DrawTrace();
        UpdateReadout();
    }

    private void BuildChips()
    {
        ChannelChips.Children.Clear();
        foreach (var ch in _channels)
        {
            var swatch = new Border
            {
                Width = 11, Height = 11, CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(ch.Colour), Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var label = new TextBlock { Text = ch.Name, VerticalAlignment = VerticalAlignment.Center };
            var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { swatch, label } };
            var cb = new CheckBox { Content = content, IsChecked = ch.Selected, Margin = new Thickness(0, 0, 16, 6), Tag = ch };
            cb.Checked += Chip_Toggled;
            cb.Unchecked += Chip_Toggled;
            ChannelChips.Children.Add(cb);
        }
    }

    private void Chip_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: Channel ch } cb) ch.Selected = cb.IsChecked == true;
        DrawTrace();
        UpdateReadout();
    }

    private void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (_log == null) return;
        if (_logB != null) // toggle off
        {
            _logB = null; _logBName = null;
            foreach (var ch in _channels) ch.ColB = -1;
            BtnCompare.Content = "Compare a second log…";
            TxtCompareInfo.Text = "";
            DrawTrace(); UpdateReadout();
            return;
        }

        var dlg = new OpenFileDialog
        {
            Title = "Open a second log to overlay",
            Filter = "RayTuned / RomRaider logs (*.csv)|*.csv|All files (*.*)|*.*",
            InitialDirectory = Directory.Exists(DataLogger.DefaultDir) ? DataLogger.DefaultDir : null,
        };
        if (dlg.ShowDialog(_main) != true) return;
        LoadCompare(dlg.FileName);
    }

    /// <summary>Overlays the log at <paramref name="path"/> as the dashed comparison. Public for the offline demo.</summary>
    public void LoadCompare(string path)
    {
        if (_log == null) return;
        try { _logB = LoggedData.Load(path); }
        catch (Exception ex) { TxtCompareInfo.Text = $"Couldn't read that log: {ex.Message}"; return; }

        _logBName = System.IO.Path.GetFileName(path);
        foreach (var ch in _channels) ch.ColB = _logB.Role(ch.Role);
        BtnCompare.Content = "Remove comparison";
        DrawTrace(); UpdateReadout();
    }

    private void Scrub_Changed(object sender, System.Windows.RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _cursorT = e.NewValue;
        DrawCursorAndReadout();
    }

    private void TraceChart_SizeChanged(object sender, SizeChangedEventArgs e) { if (_ready) DrawTrace(); }

    private void TraceChart_MouseMove(object sender, MouseEventArgs e)
    {
        if (_log == null || TraceChart.ActualWidth < 20) return;
        double durMax = TimelineDuration();
        const double padL = 46, padR = 16;
        double x = e.GetPosition(TraceChart).X;
        double frac = Math.Clamp((x - padL) / Math.Max(1, TraceChart.ActualWidth - padL - padR), 0, 1);
        Scrub.Value = frac * durMax; // drives Scrub_Changed -> cursor + readout
    }

    private double TimelineDuration()
    {
        double a = _log != null && _log.RowCount > 0 ? _log.TimeS[^1] : 0;
        double b = _logB != null && _logB.RowCount > 0 ? _logB.TimeS[^1] : 0;
        return Math.Max(0.01, Math.Max(a, b));
    }

    private const double PadL = 46, PadR = 16, PadT = 14, PadB = 22;

    private void DrawTrace()
    {
        TraceChart.Children.Clear();
        if (_log == null) return;
        double w = TraceChart.ActualWidth, h = TraceChart.ActualHeight;
        if (w < 40 || h < 40) return;

        double x0 = PadL, x1 = w - PadR, y0 = h - PadB, y1 = PadT;
        double durMax = TimelineDuration();
        double XAt(double t) => x0 + t / durMax * (x1 - x0);

        var line = (Brush)FindResource("Line");
        var muted = (Brush)FindResource("Muted");

        // Horizontal gridlines (each channel is normalised to its own range, so these are just visual guides).
        for (int i = 0; i <= 4; i++)
        {
            double y = y0 + (y1 - y0) * i / 4;
            TraceChart.Children.Add(new Line { X1 = x0, X2 = x1, Y1 = y, Y2 = y, Stroke = line, StrokeThickness = 1, Opacity = 0.4 });
        }
        // Time axis labels.
        for (int i = 0; i <= 5; i++)
        {
            double t = durMax * i / 5;
            double x = XAt(t);
            TraceChart.Children.Add(new Line { X1 = x, X2 = x, Y1 = y0, Y2 = y0 + 3, Stroke = line, StrokeThickness = 1, Opacity = 0.6 });
            AddTrace($"{t:F1}s", x - 20, y0 + 4, muted, 10, 40, TextAlignment.Center);
        }

        foreach (var ch in _channels.Where(c => c.Selected))
        {
            // Share one scale across both logs for this channel, so A and B are directly comparable.
            var range = CombinedRange(ch);
            if (range is not ({ } min, { } max)) continue;
            double span = max > min ? max - min : 1;
            double YAt(double v) => y0 - (v - min) / span * (y0 - y1);

            AddTraceLine(_log, ch.ColA, XAt, YAt, ch.Colour, dashed: false);
            if (_logB != null && ch.ColB >= 0) AddTraceLine(_logB, ch.ColB, XAt, YAt, ch.Colour, dashed: true);
        }

        DrawCursor(XAt);
    }

    private (double? Min, double? Max) CombinedRange(Channel ch)
    {
        var ra = LogSeries.FiniteRange(_log!.Column(ch.ColA));
        double? min = ra?.Min, max = ra?.Max;
        if (_logB != null && ch.ColB >= 0)
        {
            var rb = LogSeries.FiniteRange(_logB.Column(ch.ColB));
            if (rb is { } r) { min = min is { } m ? Math.Min(m, r.Min) : r.Min; max = max is { } mx ? Math.Max(mx, r.Max) : r.Max; }
        }
        return (min, max);
    }

    private void AddTraceLine(LoggedData log, int col, Func<double, double> XAt, Func<double, double> YAt, Color colour, bool dashed)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            bool open = false;
            for (int r = 0; r < log.RowCount; r++)
            {
                double v = log.At(r, col);
                if (!double.IsFinite(v)) { open = false; continue; } // break the line across gaps
                var p = new Point(XAt(log.TimeS[r]), YAt(v));
                if (!open) { ctx.BeginFigure(p, false, false); open = true; }
                else ctx.LineTo(p, true, true);
            }
        }
        geo.Freeze();
        var path = new System.Windows.Shapes.Path
        {
            Data = geo,
            Stroke = new SolidColorBrush(colour),
            StrokeThickness = dashed ? 1.6 : 2,
            StrokeLineJoin = PenLineJoin.Round,
            Opacity = dashed ? 0.85 : 1.0,
        };
        if (dashed) path.StrokeDashArray = new DoubleCollection { 4, 3 };
        TraceChart.Children.Add(path);
    }

    private void AddTrace(string text, double x, double y, Brush brush, double size, double width, TextAlignment align)
    {
        var tb = new TextBlock { Text = text, Foreground = brush, FontSize = size, Width = width, TextAlignment = align };
        Canvas.SetLeft(tb, x);
        Canvas.SetTop(tb, y);
        TraceChart.Children.Add(tb);
    }

    private Line? _cursorLine;

    private void DrawCursor(Func<double, double> XAt)
    {
        double h = TraceChart.ActualHeight;
        double x = XAt(_cursorT);
        _cursorLine = new Line
        {
            X1 = x, X2 = x, Y1 = PadT, Y2 = h - PadB,
            Stroke = (Brush)FindResource("Text"), StrokeThickness = 1, Opacity = 0.7,
        };
        TraceChart.Children.Add(_cursorLine);
    }

    private void DrawCursorAndReadout()
    {
        if (_log == null || TraceChart.ActualWidth < 40) return;
        double durMax = TimelineDuration();
        double x = PadL + _cursorT / durMax * (TraceChart.ActualWidth - PadL - PadR);
        if (_cursorLine != null) { _cursorLine.X1 = _cursorLine.X2 = x; }
        else DrawTrace();
        UpdateReadout();
    }

    private void UpdateReadout()
    {
        Readout.Children.Clear();
        if (_log == null) return;

        int rowA = LogSeries.NearestRow(_log.TimeS, _cursorT);
        int rowB = _logB != null ? LogSeries.NearestRow(_logB.TimeS, _cursorT) : -1;
        TxtCursor.Text = $"At {_cursorT:F1} s";
        TxtCompareInfo.Text = _logB != null
            ? $"Solid = {_logAName}   ·   dashed = {_logBName}"
            : "";

        foreach (var ch in _channels.Where(c => c.Selected))
        {
            double va = rowA >= 0 ? _log.At(rowA, ch.ColA) : double.NaN;
            string txt = $"{ch.Name}  {Fmt(va)}";
            if (_logB != null && ch.ColB >= 0 && rowB >= 0)
                txt += $"  /  {Fmt(_logB.At(rowB, ch.ColB))}";
            if (ch.Unit.Length > 0) txt += $" {ch.Unit}";

            var swatch = new Border
            {
                Width = 11, Height = 11, CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(ch.Colour), Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var tb = new TextBlock { Text = txt, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
            var tile = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 20, 6), Children = { swatch, tb } };
            Readout.Children.Add(tile);
        }
    }

    private static string Fmt(double v)
    {
        if (!double.IsFinite(v)) return "—";
        double a = Math.Abs(v);
        return a >= 100 ? v.ToString("F0") : a >= 10 ? v.ToString("F1") : v.ToString("F2");
    }

    /// <summary>The unit in a "Name (Unit)" header, or "".</summary>
    private static string UnitOf(string header)
    {
        int open = header.LastIndexOf('(');
        int close = header.LastIndexOf(')');
        return open >= 0 && close > open ? header[(open + 1)..close] : "";
    }

    // ---------- what RayTuned found: automated insights ----------

    private void BuildInsights()
    {
        InsightList.Children.Clear();
        if (_log == null) { InsightsPanel.Visibility = Visibility.Collapsed; return; }
        InsightsPanel.Visibility = Visibility.Visible;

        var insights = LogAnalyzer.Analyze(_log);
        if (insights.Count == 0)
        {
            InsightList.Children.Add(new TextBlock
            {
                Text = "Nothing stood out — no knock, no lean or rich spots at wide-open throttle, fuel trims in range and boost tracking target. " +
                       "(RayTuned can only judge the channels present in the log.)",
                TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Ok"), FontSize = 13,
            });
            return;
        }

        foreach (var ins in insights)
        {
            var (strip, _) = SeverityBrushes(ins.Severity);
            var where = new List<string>();
            if (ins.Rpm is double rpm && rpm > 0) where.Add($"{rpm:0} rpm");
            if (ins.Load is double load && load > 0) where.Add($"{load:0.00} load");
            if (ins.TimeS is double t) where.Add($"at {t:0.0} s");
            string foot = (where.Count > 0 ? string.Join(" · ", where) : "")
                        + (ins.Table != null ? $"{(where.Count > 0 ? "   ·   " : "")}→ {ins.Table}" : "");

            var inner = new StackPanel { Margin = new Thickness(12, 2, 2, 2) };
            inner.Children.Add(new TextBlock { Text = ins.Title, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = strip });
            inner.Children.Add(new TextBlock { Text = ins.Detail, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Text"), Margin = new Thickness(0, 2, 0, 0) });
            if (foot.Length > 0)
                inner.Children.Add(new TextBlock { Text = foot, Foreground = (Brush)FindResource("Muted"), FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });

            var card = new Border
            {
                BorderBrush = strip, BorderThickness = new Thickness(4, 0, 0, 0),
                Background = (Brush)FindResource("Panel2"), CornerRadius = new CornerRadius(4),
                Padding = new Thickness(0, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8), Child = inner,
            };
            InsightList.Children.Add(card);
        }
    }

    private (Brush Strip, Brush Soft) SeverityBrushes(InsightSeverity s) => s switch
    {
        InsightSeverity.Warning => ((Brush)FindResource("Bad"), (Brush)FindResource("BadSoft")),
        InsightSeverity.Caution => ((Brush)FindResource("Warn"), (Brush)FindResource("WarnSoft")),
        _ => ((Brush)FindResource("Accent"), (Brush)FindResource("AccentSoft")),
    };

    // ---------- log analysis: stats, histogram, scatter, correlation ----------

    private sealed record ColItem(string Name, int Col) { public override string ToString() => Name; }
    private sealed record StatRow(string Name, string Count, string Min, string Max, string Mean, string Sd, string Median);

    private int _histCol = -1, _scatterXCol = -1, _scatterYCol = -1;

    private void BuildAnalysis()
    {
        if (_log == null) { AnalysisPanel.Visibility = Visibility.Collapsed; return; }
        AnalysisPanel.Visibility = Visibility.Visible;

        // Stats for every channel (skip the time column).
        var rows = new List<StatRow>();
        for (int c = 1; c < _log.ColCount; c++)
        {
            var s = LogStats.Describe(_log.Column(c));
            string name = _log.Headers[c];
            rows.Add(s == null
                ? new StatRow(name, "0", "—", "—", "—", "—", "—")
                : new StatRow(name, s.Count.ToString(), Fmt(s.Min), Fmt(s.Max), Fmt(s.Mean), Fmt(s.StdDev), Fmt(s.Median)));
        }
        StatsGrid.ItemsSource = rows;

        // Channel pickers for histogram and scatter (every non-time column).
        var cols = Enumerable.Range(1, _log.ColCount - 1).Select(c => new ColItem(_log.Headers[c], c)).ToList();
        CmbHist.ItemsSource = cols;
        CmbScatterX.ItemsSource = cols.ToList();
        CmbScatterY.ItemsSource = cols.ToList();

        _histCol = _log.Role("afr") is int a && a > 0 ? a : (_log.Role("boost") is int b && b > 0 ? b : 1);
        _scatterYCol = _log.Role("afr") is int ya && ya > 0 ? ya : _histCol;
        _scatterXCol = _log.Role("rpm") is int xr && xr > 0 ? xr : 1;
        CmbHist.SelectedItem = cols.FirstOrDefault(i => i.Col == _histCol) ?? cols.FirstOrDefault();
        CmbScatterY.SelectedItem = cols.FirstOrDefault(i => i.Col == _scatterYCol) ?? cols.FirstOrDefault();
        CmbScatterX.SelectedItem = cols.FirstOrDefault(i => i.Col == _scatterXCol) ?? cols.FirstOrDefault();

        DrawHistogram();
        DrawScatter();
        DrawCorrelation();
    }

    private void Hist_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loading) return;
        if (CmbHist.SelectedItem is ColItem c) { _histCol = c.Col; DrawHistogram(); }
    }
    private void Hist_SizeChanged(object sender, SizeChangedEventArgs e) { if (_ready) DrawHistogram(); }

    private void Scatter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loading) return;
        if (CmbScatterX.SelectedItem is ColItem cx) _scatterXCol = cx.Col;
        if (CmbScatterY.SelectedItem is ColItem cy) _scatterYCol = cy.Col;
        DrawScatter();
    }
    private void Scatter_SizeChanged(object sender, SizeChangedEventArgs e) { if (_ready) DrawScatter(); }
    private void Corr_SizeChanged(object sender, SizeChangedEventArgs e) { if (_ready) DrawCorrelation(); }

    private void DrawHistogram()
    {
        HistCanvas.Children.Clear();
        if (_log == null || _histCol < 1) return;
        double w = HistCanvas.ActualWidth, h = HistCanvas.ActualHeight;
        if (w < 40 || h < 40) return;

        var hist = LogStats.MakeHistogram(_log.Column(_histCol), bins: 28);
        if (hist == null) { TxtOn(HistCanvas, "No finite values in this channel.", 10, 10); return; }

        const double padL = 8, padR = 8, padT = 10, padB = 22;
        double x0 = padL, x1 = w - padR, y0 = h - padB, y1 = padT;
        int max = Math.Max(1, hist.Max);
        double bw = (x1 - x0) / hist.BinCount;
        var accent = (Brush)FindResource("Accent");
        var muted = (Brush)FindResource("Muted");

        for (int i = 0; i < hist.BinCount; i++)
        {
            double bh = (y0 - y1) * hist.Counts[i] / max;
            var bar = new System.Windows.Shapes.Rectangle { Width = Math.Max(1, bw - 1), Height = Math.Max(0, bh), Fill = accent };
            Canvas.SetLeft(bar, x0 + i * bw);
            Canvas.SetTop(bar, y0 - bh);
            HistCanvas.Children.Add(bar);
        }
        // Axis labels: value at the two ends and the peak count.
        var (lo, _) = hist.Edge(0);
        var (_, hi) = hist.Edge(hist.BinCount - 1);
        TxtOn(HistCanvas, Fmt(lo), x0 - 4, y0 + 3, muted, 10, 70, TextAlignment.Left);
        TxtOn(HistCanvas, Fmt(hi), x1 - 66, y0 + 3, muted, 10, 70, TextAlignment.Right);
        TxtOn(HistCanvas, $"peak {max} samples", x0, y1 - 2, muted, 10, 160, TextAlignment.Left);
    }

    private void DrawScatter()
    {
        ScatterCanvas.Children.Clear();
        if (_log == null || _scatterXCol < 1 || _scatterYCol < 1) return;
        double w = ScatterCanvas.ActualWidth, h = ScatterCanvas.ActualHeight;
        if (w < 40 || h < 40) return;

        var xs = _log.Column(_scatterXCol);
        var ys = _log.Column(_scatterYCol);
        var rx = LogSeries.FiniteRange(xs);
        var ry = LogSeries.FiniteRange(ys);
        if (rx is not ({ } xmin, { } xmax) || ry is not ({ } ymin, { } ymax)) { TxtOn(ScatterCanvas, "Not enough data to plot.", 10, 10); return; }

        const double padL = 46, padR = 12, padT = 10, padB = 24;
        double x0 = padL, x1 = w - padR, y0 = h - padB, y1 = padT;
        double xs0 = xmax > xmin ? xmax - xmin : 1, ys0 = ymax > ymin ? ymax - ymin : 1;
        double XAt(double v) => x0 + (v - xmin) / xs0 * (x1 - x0);
        double YAt(double v) => y0 - (v - ymin) / ys0 * (y0 - y1);

        var line = (Brush)FindResource("Line");
        var muted = (Brush)FindResource("Muted");
        for (int i = 0; i <= 4; i++)
        {
            double gy = y0 + (y1 - y0) * i / 4;
            ScatterCanvas.Children.Add(new System.Windows.Shapes.Line { X1 = x0, X2 = x1, Y1 = gy, Y2 = gy, Stroke = line, StrokeThickness = 1, Opacity = 0.4 });
            TxtOn(ScatterCanvas, Fmt(ymin + (ymax - ymin) * i / 4), x0 - 44, gy - 8, muted, 10, 40, TextAlignment.Right);
        }
        TxtOn(ScatterCanvas, Fmt(xmin), x0 - 4, y0 + 4, muted, 10, 70, TextAlignment.Left);
        TxtOn(ScatterCanvas, Fmt(xmax), x1 - 66, y0 + 4, muted, 10, 70, TextAlignment.Right);

        var dot = new SolidColorBrush(Color.FromArgb(0x9A, 0x3B, 0x82, 0xF6));
        dot.Freeze();
        int n = Math.Min(xs.Length, ys.Length);
        // Thin very dense logs so the canvas stays responsive (~2000 points is plenty to read the shape).
        int step = Math.Max(1, n / 2000);
        for (int i = 0; i < n; i += step)
        {
            if (!double.IsFinite(xs[i]) || !double.IsFinite(ys[i])) continue;
            var e = new System.Windows.Shapes.Ellipse { Width = 3, Height = 3, Fill = dot };
            Canvas.SetLeft(e, XAt(xs[i]) - 1.5);
            Canvas.SetTop(e, YAt(ys[i]) - 1.5);
            ScatterCanvas.Children.Add(e);
        }
        var r = LogStats.Correlation(xs, ys);
        TxtOn(ScatterCanvas, r is double rr ? $"r = {rr:+0.00;-0.00}" : "r = —", x0 + 4, y1 - 2, muted, 11, 120, TextAlignment.Left);
    }

    private void DrawCorrelation()
    {
        CorrCanvas.Children.Clear();
        if (_log == null) return;
        double w = CorrCanvas.ActualWidth, h = CorrCanvas.ActualHeight;
        if (w < 60 || h < 60) return;

        // Use the meaningful tuning channels that are present (the timeline's set), capped so the grid stays legible.
        var chans = _channels.Take(10).ToList();
        if (chans.Count < 2) { TxtOn(CorrCanvas, "Need at least two tuning channels for a correlation grid.", 10, 10); return; }

        var cols = chans.Select(c => (IReadOnlyList<double>)_log.Column(c.ColA)).ToList();
        var m = LogStats.CorrelationMatrix(cols);
        int n = chans.Count;

        double labelW = 64, labelH = 16;
        double gx0 = labelW, gy0 = labelH;
        double cell = Math.Min((w - gx0 - 6) / n, (h - gy0 - 6) / n);
        if (cell < 6) return;

        var muted = (Brush)FindResource("Muted");
        for (int i = 0; i < n; i++)
        {
            TxtOn(CorrCanvas, chans[i].Name, 0, gy0 + i * cell + cell / 2 - 7, muted, 10, labelW - 3, TextAlignment.Right);
            // Column labels rotated would be nicer; keep short horizontal initials above each column.
            TxtOn(CorrCanvas, Short(chans[i].Name), gx0 + i * cell, 0, muted, 9, cell, TextAlignment.Center);
        }
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double r = m[i, j];
                var rect = new System.Windows.Shapes.Rectangle { Width = cell - 1, Height = cell - 1, Fill = CorrBrush(r) };
                Canvas.SetLeft(rect, gx0 + j * cell);
                Canvas.SetTop(rect, gy0 + i * cell);
                CorrCanvas.Children.Add(rect);
                if (cell >= 30 && double.IsFinite(r))
                    TxtOn(CorrCanvas, $"{r:+0.0;-0.0;0.0}".Replace("+1.0", "1").Replace("-1.0", "-1"), gx0 + j * cell, gy0 + i * cell + cell / 2 - 7, Brushes.White, 9, cell, TextAlignment.Center);
            }
    }

    private static string Short(string name) => name.Length <= 4 ? name : name[..4];

    private static Brush CorrBrush(double r)
    {
        if (!double.IsFinite(r)) return new SolidColorBrush(Color.FromRgb(0x2A, 0x2E, 0x38));
        // Neutral grey at 0, towards blue for +1, towards red for -1.
        byte Lerp(byte from, byte to, double t) => (byte)(from + (to - from) * t);
        double a = Math.Min(1, Math.Abs(r));
        Color baseC = Color.FromRgb(0x33, 0x39, 0x45);
        Color target = r >= 0 ? Color.FromRgb(0x3B, 0x82, 0xF6) : Color.FromRgb(0xEF, 0x44, 0x44);
        var c = Color.FromRgb(Lerp(baseC.R, target.R, a), Lerp(baseC.G, target.G, a), Lerp(baseC.B, target.B, a));
        var b = new SolidColorBrush(c); b.Freeze();
        return b;
    }

    private void TxtOn(Canvas c, string text, double x, double y, Brush? brush = null, double size = 11, double width = 200, TextAlignment align = TextAlignment.Left)
    {
        var tb = new TextBlock { Text = text, Foreground = brush ?? (Brush)FindResource("Muted"), FontSize = size, Width = width, TextAlignment = align };
        Canvas.SetLeft(tb, x);
        Canvas.SetTop(tb, y);
        c.Children.Add(tb);
    }

    // ---------- auto-tune a table: fuel (AFR / trims) or timing (knock) ----------

    private sealed record AtRow(string Where, string Current, string Suggested, string Delta, string Detail, string Samples);

    private RomTable? _atTable;
    private IReadOnlyList<CellChange> _atChanges = Array.Empty<CellChange>();
    private bool _atTiming;

    private void BuildAutoTune()
    {
        if (_log == null) { AutoTunePanel.Visibility = Visibility.Collapsed; return; }
        AutoTunePanel.Visibility = Visibility.Visible;
        if (CmbAtMethod.Items.Count == 0)
        {
            CmbAtMethod.Items.Add("Fuel — from AFR / fuel trims");
            CmbAtMethod.Items.Add("Timing — from knock");
            CmbAtMethod.SelectedIndex = 0;
        }
        _atTable = null; _atChanges = Array.Empty<CellChange>();
        AtGrid.Visibility = Visibility.Collapsed;
        BtnAtCopy.IsEnabled = BtnAtSave.IsEnabled = false;
        TxtAtStatus.Text = _romDoc != null
            ? "Pick a method and table, then Preview changes."
            : "Load the ROM this log came from, pick a method and table, then Preview changes.";
        if (_romDoc != null) PopulateAtTables();
    }

    private bool AtMethodIsTiming => CmbAtMethod.SelectedIndex == 1;

    private void AtMethod_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (_romDoc != null) PopulateAtTables();
    }

    private void AtLoadRom_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open the ROM this log came from",
            Filter = "ROM files (*.bin;*.hex;*.rom)|*.bin;*.hex;*.rom|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(_main) != true) return;
        try
        {
            var rom = File.ReadAllBytes(dlg.FileName);
            MainWindow.Library.Refresh();
            var matches = MainWindow.Library.MatchesFor(rom);
            if (matches.Count == 0) { TxtAtStatus.Text = "No definition matched that ROM. Add its definition folder, or open it in the editor first."; return; }
            _romDoc = new TuneDocument(dlg.FileName, rom, MainWindow.Library.Resolve(matches[0]));
            PopulateAtTables();
            var loaded = $"Loaded {_romDoc.Definition.RomId.XmlId}.";
            // If the log recorded which calibration it came from, warn when this ROM isn't it — tuning the
            // wrong ROM off these corrections would move the wrong cells. Compare on cal ID only (the reliable
            // common identifier), so a missing or differently-formatted ROM ID never raises a false alarm.
            if (_logMeta?.MatchesRom(null, _romDoc.Definition.RomId.XmlId) == false)
                loaded += $" ⚠ This log came from {_logMeta.CalId}, not this ROM — corrections may not line up. Load the matching ROM to be safe.";
            TxtAtStatus.Text = loaded + " Pick a table and Preview changes.";
        }
        catch (Exception ex) { TxtAtStatus.Text = $"Couldn't read that ROM: {ex.Message}"; }
    }

    /// <summary>List the ROM's tables that suit the chosen method (fuel/airflow, or timing), biggest first.</summary>
    private void PopulateAtTables()
    {
        if (_romDoc is not { } doc) return;
        string[] want = AtMethodIsTiming
            ? new[] { "timing", "ignition", "spark advance", "advance (" }
            : new[] { "maf", "airflow", "fueling", "fuel", "load", "ve " };
        string[] avoid = AtMethodIsTiming
            ? new[] { "dwell", "knock" }
            : new[] { "rail", "injector", "trim", "latency", "target afr", "lambda" };

        var names = new List<string>();
        foreach (var def in doc.Definition.Tables)
        {
            var n = def.Name.ToLowerInvariant();
            if (!want.Any(n.Contains) || avoid.Any(n.Contains)) continue;
            RomTable? t;
            try { t = doc.Table(def.Name); } catch { continue; }
            if (t is { Rows: > 1 }) names.Add(def.Name); // a real map/curve, not a scalar
        }
        names = names.Distinct().OrderByDescending(n => doc.Table(n) is { } t ? t.Cells : 0).ToList();
        CmbAtTable.ItemsSource = names;
        CmbAtTable.SelectedItem = names.FirstOrDefault();
        if (names.Count == 0) TxtAtStatus.Text = AtMethodIsTiming
            ? "No ignition-timing table found in this ROM's definition."
            : "No fuel/airflow table found in this ROM's definition.";
    }

    private void AtPreview_Click(object sender, RoutedEventArgs e)
    {
        if (_log == null) return;
        if (_romDoc is not { } doc) { TxtAtStatus.Text = "Load the ROM this log came from first."; return; }
        if (CmbAtTable.SelectedItem is not string name) { TxtAtStatus.Text = "Pick a table to tune."; return; }

        RomTable? table;
        try { table = doc.Table(name); } catch (Exception ex) { TxtAtStatus.Text = $"Couldn't open that table: {ex.Message}"; return; }
        if (table == null) { TxtAtStatus.Text = "Couldn't open that table."; return; }

        _atTable = table;
        _atTiming = AtMethodIsTiming;
        var current = doc.Values(table);
        _atChanges = _atTiming
            ? KnockTimingAdvisor.Suggest(table, doc.Work, _log, current)
            : FuelTableTuner.Suggest(table, doc.Work, _log, current);

        if (_atChanges.Count == 0)
        {
            AtGrid.Visibility = Visibility.Collapsed;
            BtnAtCopy.IsEnabled = BtnAtSave.IsEnabled = false;
            TxtAtStatus.Text = _atTiming
                ? "This log shows no knock inside that table's cells — nothing to pull."
                : "This log has no usable fuel samples inside that table's cells (need AFR, commanded AFR or fuel trims).";
            return;
        }

        string[] xl = table.X?.Labels(doc.Work) ?? Array.Empty<string>();
        string[] yl = table.Y?.Labels(doc.Work) ?? Array.Empty<string>();
        string Where(CellChange c)
        {
            string xp = c.Col < xl.Length ? xl[c.Col] : "";
            string yp = c.Row < yl.Length ? yl[c.Row] : "";
            return xp.Length > 0 && yp.Length > 0 ? $"{xp} × {yp}" : xp + yp;
        }
        var f = table.Codec.Format;
        AtGrid.ItemsSource = _atChanges.OrderByDescending(c => Math.Abs(c.Delta)).Select(c => new AtRow(
            Where(c), f(c.Current), f(c.Suggested),
            c.Changed ? $"{(c.Delta >= 0 ? "+" : "")}{f(c.Delta)}" : "—",
            _atTiming ? $"knocked {c.Detail:0.0}°" : $"×{c.Detail:0.00}",
            c.Samples.ToString())).ToList();
        AtGrid.Visibility = Visibility.Visible;

        int changed = _atChanges.Count(c => c.Changed);
        int enough = _atChanges.Count(c => c.Changed || c.Samples >= 2);
        BtnAtCopy.IsEnabled = true;
        BtnAtSave.IsEnabled = changed > 0 && doc.CanEdit;
        TxtAtStatus.Text = _atTiming
            ? $"{table.Name}: {_atChanges.Count} cells knocked; {changed} would have timing pulled (capped per pass). Review every number, then re-log."
            : $"{table.Name}: {_atChanges.Count} cells had fuel data; {changed} would change (capped at 25% per pass). Review every number, then re-log."
            + (doc.CanEdit ? "" : " This ROM is view-only, so open it in the editor with “Edit anyway” to save.");
    }

    private void AtCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_atTable is not { } table) return;
        var f = table.Codec.Format;
        var sb = new StringBuilder("Row\tCol\tCurrent\tSuggested\tChange\tDetail\tSamples\n");
        foreach (var c in _atChanges)
            sb.Append($"{c.Row}\t{c.Col}\t{f(c.Current)}\t{f(c.Suggested)}\t{f(c.Delta)}\t{(_atTiming ? c.Detail.ToString("0.0", CultureInfo.InvariantCulture) : c.Detail.ToString("0.00", CultureInfo.InvariantCulture))}\t{c.Samples}\n");
        try { Clipboard.SetText(sb.ToString()); TxtAtStatus.Text = "Copied the changes to the clipboard."; }
        catch (Exception ex) { TxtAtStatus.Text = $"Couldn't copy: {ex.Message}"; }
    }

    private void AtSave_Click(object sender, RoutedEventArgs e)
    {
        if (_romDoc is not { } doc || _atTable is not { } table) return;
        if (!doc.CanEdit) { TxtAtStatus.Text = "That ROM is view-only — open it in the editor and use “Edit anyway”."; return; }

        var writes = _atChanges.Where(c => c.Changed).Select(c => (table.Index(c.Row, c.Col), c.Suggested)).ToList();
        if (writes.Count == 0) return;

        var confirm = MessageBox.Show(_main,
            $"Write {writes.Count} {(_atTiming ? "timing" : "fuel")} change{(writes.Count == 1 ? "" : "s")} into \"{table.Name}\" and save a new tune?\n\n" +
            "This is auto-tune output — review it in the editor and log again before you flash it.",
            "Save corrected tune", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.OK) return;

        try
        {
            doc.SetValues(table, writes, $"{(_atTiming ? "Knock timing" : "Fuel")} auto-tune ({writes.Count} cells in {table.Name})");
            var dlg = new SaveFileDialog
            {
                Title = "Save corrected tune",
                Filter = "ROM file (*.bin)|*.bin",
                FileName = $"{doc.Definition.RomId.XmlId}_{(_atTiming ? "timing" : "fuel")}tune_{DateTime.Now:yyyy-MM-dd_HHmm}.bin",
            };
            if (dlg.ShowDialog(_main) == true)
            {
                File.WriteAllBytes(dlg.FileName, doc.BuildTune());
                Settings.Current.AddRecent(dlg.FileName);
                TxtAtStatus.Text = $"Saved {System.IO.Path.GetFileName(dlg.FileName)}. Open it in the editor to review, then log again.";
            }
        }
        catch (Exception ex) { TxtAtStatus.Text = $"Couldn't save the tune: {ex.Message}"; }
    }
}
