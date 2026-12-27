using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>Saved logs: what they show (checks), the raw traces, the full-throttle pulls, two pulls compared, one channel against another, and statistics.</summary>
public sealed partial class LogsView : Grid, IWorkspace
{
    private readonly MainWindow _main;
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0) };
    private readonly TextBlock _title = Ui.Text("", size: 15, bold: true), _sub = Ui.Text("", "Muted");
    private readonly TabControl _tabs = new();
    private readonly DockPanel _body = new();
    private readonly TextBlock _empty = Ui.Text("", "Muted", 13, wrap: true);
    private readonly ScrollViewer _checks = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TraceChart _chart = new();
    private readonly ListBox _channels = new() { SelectionMode = SelectionMode.Multiple, BorderThickness = new Thickness(0) };
    private readonly DynoChart _dyno = new();
    private readonly ListBox _pullList = new() { BorderThickness = new Thickness(0) };
    private readonly StackPanel _pullInfo = new();
    private readonly TextBox _weight = new() { Width = 72, Text = "3500" }, _tyre = new() { Width = 60, Text = "26" }, _ratio = new() { Width = 60 };
    private readonly TextBlock _dynoNote = Ui.Text("", "Muted", 12, wrap: true);
    private readonly DataGrid _stats = new();
    internal const string LogFilter = "Logs (*.csv;*.csv.gz;*.txt;*.log)|*.csv;*.gz;*.txt;*.log|All files (*.*)|*.*";
    /// <summary>The open log as the file has it, and with the math channels added.</summary>
    private LoggedData? _file, _log;
    private string? _path;
    private IReadOnlyList<Pull> _pulls = Array.Empty<Pull>();
    private bool _loading;

    public LogsView(MainWindow main)
    {
        _main = main;
        Background = Ui.B("Bg");
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280), MinWidth = 200, MaxWidth = 460 });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        ColumnDefinitions.Add(new ColumnDefinition());

        var left = new DockPanel { Background = Ui.B("Panel") };
        var lb = new WrapPanel { Margin = new Thickness(10, 10, 10, 6) };
        Button B(string text, Action act, string tip = "") { var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0) }; if (tip.Length > 0) b.ToolTip = tip; b.Click += (_, _) => act(); return b; }
        lb.Children.Add(B("Open a log…", OpenOther, "Open a log from anywhere: the Android app, a COBB Accessport, EcuTek, RomRaider"));
        lb.Children.Add(B("Show folder", () => MainWindow.Reveal(DataLogger.DefaultDir)));
        DockPanel.SetDock(lb, Dock.Top);
        left.Children.Add(lb);
        left.Children.Add(_list);
        Children.Add(left);
        var sp = new GridSplitter { ResizeBehavior = GridResizeBehavior.PreviousAndNext }; SetColumn(sp, 1); Children.Add(sp);

        var head = new DockPanel { Margin = new Thickness(16, 11, 14, 4) };
        var use = new Button { Content = "Use on tables", Style = Ui.S("Primary"), VerticalAlignment = VerticalAlignment.Top, ToolTip = "Show this log's values and suggestions in the open tune's cells" }; use.Click += (_, _) => { if (_path != null) _main.UseLogOnTables(_path); };
        DockPanel.SetDock(use, Dock.Right); head.Children.Add(use);
        var ask = new Button { Content = "Ask AI", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Have the AI helper go through this log" }; ask.Click += (_, _) => { if (_path != null) _main.AskAi($"Check the log {Path.GetFileName(_path)}."); };
        DockPanel.SetDock(ask, Dock.Right); head.Children.Add(ask);
        var hs = new StackPanel(); hs.Children.Add(_title); hs.Children.Add(_sub.With(0, 2)); head.Children.Add(hs);
        DockPanel.SetDock(head, Dock.Top); _body.Children.Add(head);

        TabItem Tab(string h, UIElement c) { var t = new TabItem { Header = h, Content = c }; _tabs.Items.Add(t); return t; }
        Tab("Checks", _checks);
        var cg = new DockPanel(); var cl = new DockPanel(); var mk = MarkerPanel(); DockPanel.SetDock(mk, Dock.Bottom); cl.Children.Add(mk);
        var mb = new Button { Content = "Math channels…", ToolTip = "Channels worked out from others, like boost less target boost", Margin = new Thickness(10, 6, 10, 2) }; mb.Click += (_, _) => EditMath(); DockPanel.SetDock(mb, Dock.Bottom); cl.Children.Add(mb); cl.Children.Add(_channels);
        var ch = new Border { Width = 236, Child = cl, BorderBrush = Ui.B("Line"), BorderThickness = new Thickness(0, 0, 1, 0) }; DockPanel.SetDock(ch, Dock.Left); cg.Children.Add(ch);
        var hint = Ui.Text("Scroll to zoom, drag to move, click to place the line, double-click to see it all. Shaded areas are full-throttle pulls.", "Faint", 11.5).With(12, 3, 0, 5); DockPanel.SetDock(hint, Dock.Bottom); cg.Children.Add(hint);
        cg.Children.Add(_chart.With(8, 8, 8)); Tab("Chart", cg);
        Tab("Pulls and power", PullsTab());
        Tab("Compare", CompareTab());
        Tab("Scatter", ScatterTab());
        _stats.IsReadOnly = true;
        void Col(string h, string path, double w, bool star = false) { var c = new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(path), Width = star ? new DataGridLength(w, DataGridLengthUnitType.Star) : new DataGridLength(w), MinWidth = star ? 200 : 60 }; _stats.Columns.Add(c); }
        Col("Channel", "Name", 1, true); Col("Lowest", "Min", 90); Col("Highest", "Max", 90); Col("Average", "Mean", 90); Col("Middle", "Median", 90); Col("Readings", "Count", 84);
        Tab("Statistics", _stats);
        _tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.OriginalSource, _tabs) && _tabs.SelectedIndex == 1) DrawChart(false); };
        _body.Children.Add(_tabs);
        SetColumn(_body, 2); Children.Add(_body);
        _empty.VerticalAlignment = VerticalAlignment.Center; _empty.HorizontalAlignment = HorizontalAlignment.Center; _empty.TextAlignment = TextAlignment.Center; _empty.MaxWidth = 380;
        SetColumn(_empty, 2); Children.Add(_empty);

        _list.SelectionChanged += (_, _) => { if (!_loading && (_list.SelectedItem as ListBoxItem)?.Tag is string p) Open(p); };
        _channels.SelectionChanged += (_, _) => { if (!_loading) DrawChart(true); };
        _pullList.SelectionChanged += (_, _) => DrawPull();
        foreach (var t in new[] { _weight, _tyre, _ratio }) t.TextChanged += (_, _) => DrawPull();
        main.Log.Saved += _ => { if (IsVisible) RefreshList(); };
        ShowBody(false);
    }

    private void ShowBody(bool on)
    {
        _body.Show(on); _empty.Show(!on);
        _empty.Text = _list.Items.Count == 0 ? "No logs yet. Connect to the car and press Record, or open a CSV log." : "Pick a log on the left.";
    }

    public void Shown() { RefreshList(); if (_path == null) ShowBody(false); }

    private void RefreshList()
    {
        _loading = true;
        _list.Items.Clear();
        List<string> files;
        try { files = new DataLogger(DataLogger.DefaultDir).List(); } catch { files = new(); }
        if (_path != null && !files.Contains(_path, StringComparer.OrdinalIgnoreCase)) files.Insert(0, _path);
        foreach (var f in files)
        {
            FileInfo i; try { i = new FileInfo(f); if (!i.Exists) continue; } catch { continue; }
            var s = new StackPanel { Margin = new Thickness(2, 3, 2, 3) };
            s.Children.Add(Ui.Text(DataLogger.NameOf(f)));
            s.Children.Add(Ui.Text($"{i.LastWriteTime:d MMM yyyy, HH:mm}   {(i.Length < 1048576 ? $"{Math.Max(1, i.Length / 1024)} KB" : $"{i.Length / 1048576.0:0.0} MB")}", "Faint", 11.5));
            var it = new ListBoxItem { Content = s, Tag = f, ToolTip = f, IsSelected = string.Equals(f, _path, StringComparison.OrdinalIgnoreCase) };
            var m = new ContextMenu(); var cw = new MenuItem { Header = "Compare the open log with this one" }; cw.Click += async (_, _) => { _tabs.SelectedIndex = 3; await CompareWithAsync(f); }; m.Items.Add(cw); var r = new MenuItem { Header = "Show in folder" }; r.Click += (_, _) => MainWindow.Reveal(f); m.Items.Add(r); it.ContextMenu = m;
            _list.Items.Add(it);
        }
        _loading = false;
    }

    private void OpenOther()
    {
        var dlg = new OpenFileDialog { Title = "Open a log", Filter = LogFilter };
        if (dlg.ShowDialog(_main) == true) { Open(dlg.FileName); RefreshList(); }
    }

    private int _loadId;

    /// <summary>The log that's open here, or null.</summary>
    public string? OpenLog => _path;

    /// <summary>The logs opened here since RayTuned started, wherever they are.</summary>
    public List<string> Opened { get; } = new();

    public async void Open(string path) => await OpenAsync(path);

    public async Task OpenAsync(string path)
    {
        int id = ++_loadId;
        try
        {
            var (log, report, pulls) = await Task.Run(() => { var l = LoggedData.Load(path); return (l, LogAnalyzer.Analyze(l), l.RowCount > 0 ? PullDetector.Find(l) : Array.Empty<Pull>()); });
            if (id != _loadId) return;   // another log was picked meanwhile
            if (log.RowCount == 0) throw new InvalidDataException("It has no samples in it.");
            _file = log; _path = path; _pulls = pulls;
            if (!Opened.Contains(path, StringComparer.OrdinalIgnoreCase)) Opened.Add(path);
            _log = log.With(Settings.Current.MathChannels);
            ShowBody(true);
            _title.Text = Path.GetFileName(path);
            _title.ToolTip = path;
            var meta = LogMeta.ForCsv(path);
            double dur = log.TimeS[^1] - log.TimeS[0];
            _sub.Text = string.Join("   ", new[] { TimeSpan.FromSeconds(Math.Max(0, dur)).ToString(@"h\:mm\:ss"), $"{log.RowCount:N0} samples", log.CutShort ? "the file was cut short" : "", dur > 1 ? $"{(log.RowCount - 1) / dur:0} per second" : "", meta?.CalId is { Length: > 0 } c ? "calibration " + c : "", log.Source.ToString(), pulls.Count > 0 ? $"{pulls.Count} full-throttle pull{(pulls.Count == 1 ? "" : "s")}" : "" }.Where(x => x.Length > 0));
            _marks = meta?.Markers.ToList() ?? new();
            FillChecks(report);
            FillChannels();
            FillMarks();
            FillPulls();
            FillTimes();
            FillStats();
            FillCompare();
            FillScatter();
            DrawChart(false);
        }
        catch (Exception ex) { if (id == _loadId) Ui.Tell(_main, $"Couldn't open {Path.GetFileName(path)}", ex.Message); }
    }

    // ------------------------------------------------------------ checks

    private void FillChecks(LogReport r)
    {
        var p = new StackPanel { Margin = new Thickness(18, 14, 18, 18), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
        p.Children.Add(Ui.Text(r.Summary, size: 14, bold: true, wrap: true).With(0, 0, 0, 12));
        foreach (var i in r.Insights.OrderByDescending(i => i.Severity))
        {
            string tone = i.Severity switch { InsightSeverity.Warning => "Bad", InsightSeverity.Caution => "Warn", _ => "Accent" };
            var s = new StackPanel();
            var h = new DockPanel();
            var tag = new Border { Background = Ui.B(tone + "Soft"), CornerRadius = new CornerRadius(3), Padding = new Thickness(7, 1, 7, 1), VerticalAlignment = VerticalAlignment.Top, Child = Ui.Text(i.Severity switch { InsightSeverity.Warning => "Fix first", InsightSeverity.Caution => "Look into it", _ => "Note" }, tone, 11.5, true) };
            DockPanel.SetDock(tag, Dock.Right); h.Children.Add(tag);
            h.Children.Add(Ui.Text(i.Title, size: 13, bold: true, wrap: true));
            s.Children.Add(h);
            s.Children.Add(Ui.Text(i.Detail, "Muted", wrap: true).With(0, 4));
            var w = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            string where = string.Join("   ", new[] { i.TimeS is double t ? $"at {TimeSpan.FromSeconds(t):m\\:ss}" : "", i.Rpm is double rp ? $"{rp:0} rpm" : "", i.Load is double l ? $"{l:0.00} g/rev" : "" }.Where(x => x.Length > 0));
            if (where.Length > 0) w.Children.Add(Ui.Text(where, "Text").With(0, 4, 14));
            if (i.TimeS is double at) { var b = new Button { Content = "Show on chart", Margin = new Thickness(0, 4, 6, 0) }; b.Click += (_, _) => ShowAt(at); w.Children.Add(b); }
            // The main timing map is "Primary Ignition" on a WRX and "Base Timing" on an FR-S / BRZ / 86.
            TableDef? Named(string n) => _main.Tune.Session?.Doc.Definition.Tables.FirstOrDefault(x => x.Name.Contains(n, StringComparison.OrdinalIgnoreCase));
            if (i.Table is { Length: > 0 } table && (Named(table) ?? (table == "Primary Ignition" ? Named("Base Timing A") ?? Named("Base Timing") : null)) is { } def)
            { var b = new Button { Content = "Open " + def.Name, Margin = new Thickness(0, 4, 6, 0) }; b.Click += (_, _) => { _main.UseLogOnTables(_path!); _main.Tune.OpenTable(def.Name); }; w.Children.Add(b); }
            else if (i.Table is { Length: > 0 } tn) w.Children.Add(Ui.Text("Table to look at: " + tn, "Muted").With(0, 4, 8));
            if (i.Severity != InsightSeverity.Info)
            {
                var b = new Button { Content = "Ask AI about this", Margin = new Thickness(0, 4, 0, 0) };
                b.Click += (_, _) => _main.AskAi($"RayTuned's check of {Path.GetFileName(_path)} says: \"{i.Title}\"{(where.Length > 0 ? $" ({where.Replace("   ", ", ")})" : "")}. What does that mean here, and what should I do about it?");
                w.Children.Add(b);
            }
            if (w.Children.Count > 0) s.Children.Add(w);
            p.Children.Add(new Border { Style = Ui.S("CardBox"), Child = s, Margin = new Thickness(0, 0, 0, 8) });
        }
        p.Children.Add(Ui.Text("What was checked", "Muted", 11.5, true).With(0, 10, 0, 6));
        foreach (var c in r.Checks)
        {
            (string g, string col) = c.State switch { CheckState.Passed => ("\uE73E", "Ok"), CheckState.Found => ("\uE7BA", "Warn"), _ => ("\uE738", "Faint") };
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) }); row.ColumnDefinitions.Add(new ColumnDefinition());
            var ic = Ui.Icon(g, col); ic.VerticalAlignment = VerticalAlignment.Top; ic.Margin = new Thickness(0, 2, 0, 0); row.Children.Add(ic);
            var n = Ui.Text(c.Name); n.VerticalAlignment = VerticalAlignment.Top; SetColumn(n, 1); row.Children.Add(n);
            var note = Ui.Text((c.State == CheckState.Skipped ? "Not checked. " : "") + c.Note, "Muted", wrap: true); SetColumn(note, 2); row.Children.Add(note);
            p.Children.Add(row);
        }
        _checks.Content = p;
        _checks.ScrollToTop();
    }

    private void ShowAt(double t)
    {
        _tabs.SelectedIndex = 1;
        DrawChart(false);
        _chart.Range(t - 5, t + 5);
        _chart.SetCursor(t);
    }

    // ------------------------------------------------------------ chart

    private static bool IsTimeColumn(string h) => h.StartsWith("Time", StringComparison.OrdinalIgnoreCase);

    private void FillChannels()
    {
        _loading = true;
        var keep = _channels.SelectedItems.Cast<ListBoxItem>().Select(i => (string)i.ToolTip).ToHashSet();
        _channels.Items.Clear();
        var log = _log!;
        var auto = new[] { "rpm", "boost", "afr", "timing", "fbkc", "flkc" }.Select(log.Role).Where(c => c >= 0).ToHashSet();
        bool reuse = log.Headers.Any(keep.Contains);
        for (int c = 0; c < log.ColCount; c++)
        {
            if (IsTimeColumn(log.Headers[c])) continue;
            _channels.Items.Add(new ListBoxItem { Content = log.Headers[c], Tag = c, ToolTip = log.Headers[c], IsSelected = reuse ? keep.Contains(log.Headers[c]) : auto.Contains(c) });
        }
        _loading = false;
    }

    private void DrawChart(bool keepRange)
    {
        if (_log is not { } log) return;
        var traces = _channels.SelectedItems.Cast<ListBoxItem>().Select(i => (int)i.Tag).OrderBy(c => c).Take(10).Select(c =>
        {
            var (name, unit) = Channels.SplitHeader(log.Headers[c]);
            var col = log.Column(c);
            var s = LogStats.Describe(col);
            int d = s == null || s.Range > 200 ? 0 : s.Range > 20 ? 1 : 2;
            return new Trace(name, unit, r => col[r], v => v.ToString("F" + d));
        }).ToList();
        double t0 = log.TimeS[0];
        _chart.Show(traces, log.RowCount, r => log.TimeS[r] - t0, _pulls.Select(p => (p.StartS - t0, p.EndS - t0)).ToList(), keepRange: keepRange, markers: _marks.Select(m => (m.TimeS - t0, m.Text, m.Alarm)).ToList());
    }

    // ------------------------------------------------------------ pulls

    private UIElement PullsTab()
    {
        var g = new DockPanel();
        var pl = new DockPanel(); DockPanel.SetDock(_times, Dock.Bottom); pl.Children.Add(_times); var th = _timesHead.With(12, 8, 0, 4); DockPanel.SetDock(th, Dock.Bottom); pl.Children.Add(th); pl.Children.Add(_pullList);
        var l = new Border { Width = 236, Child = pl, BorderBrush = Ui.B("Line"), BorderThickness = new Thickness(0, 0, 1, 0) }; DockPanel.SetDock(l, Dock.Left); g.Children.Add(l);
        var bar = new WrapPanel { Margin = new Thickness(14, 12, 14, 4) };
        void Field(string name, TextBox t, string unit, string tip) { bar.Children.Add(Ui.Text(name, "Muted").With(0, 0, 6)); t.ToolTip = tip; t.Height = 28; bar.Children.Add(t); bar.Children.Add(Ui.Text(unit, "Faint").With(5, 0, 18)); }
        Field("Weight", _weight, "lb", "Car, driver and fuel");
        Field("Tire diameter", _tyre, "in", "Overall diameter, about 26 in on a WRX");
        Field("Total gear ratio", _ratio, "", "Gear × final drive. Only needed when the log has no vehicle speed.");
        DockPanel.SetDock(bar, Dock.Top); g.Children.Add(bar);
        DockPanel.SetDock(_dynoNote, Dock.Bottom); g.Children.Add(_dynoNote.With(14, 4, 14, 10));
        var info = new Border { Child = _pullInfo, Width = 250, Padding = new Thickness(6, 8, 14, 0) }; DockPanel.SetDock(info, Dock.Right); g.Children.Add(info);
        g.Children.Add(_dyno.With(8, 4, 4));
        return g;
    }

    private void FillPulls()
    {
        _pullList.Items.Clear();
        double t0 = _log!.TimeS[0];
        for (int i = 0; i < _pulls.Count; i++)
        {
            var p = _pulls[i];
            var s = new StackPanel { Margin = new Thickness(2, 3, 2, 3) };
            s.Children.Add(Ui.Text($"Pull {i + 1}, at {TimeSpan.FromSeconds(p.StartS - t0):m\\:ss}"));
            s.Children.Add(Ui.Text($"{p.RpmStart:0} to {p.RpmEnd:0} rpm in {p.DurationS:0.0} s", "Faint", 11.5));
            _pullList.Items.Add(new ListBoxItem { Content = s });
        }
        if (_pulls.Count > 0) _pullList.SelectedIndex = 0; else DrawPull();
    }

    private void DrawPull()
    {
        _pullInfo.Children.Clear();
        if (_log is not { } log || _pullList.SelectedIndex < 0 || _pullList.SelectedIndex >= _pulls.Count)
        {
            _dyno.Show(null);
            _dynoNote.Text = "No full-throttle pull in this log. A pull is at least 1.5 seconds of full throttle across 1,500 rpm.";
            return;
        }
        var p = _pulls[_pullList.SelectedIndex];
        static double? N(TextBox t) => double.TryParse(t.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 && double.IsFinite(v) ? v : null;
        double? weight = N(_weight), tyre = N(_tyre), ratio = N(_ratio);
        bool speed = log.Has("speed");
        if (weight is null or < 500 || (!speed && (ratio == null || tyre == null)))
        {
            _dyno.Show(null);
            _dynoNote.Text = weight is null or < 500 ? "Enter the car's weight in pounds." : "This log has no vehicle speed. Enter the total gear ratio (gear × final drive) and tire diameter to work it out from engine speed.";
        }
        else
        {
            var r = VirtualDyno.ForPull(log, p, new DynoParams { WeightLb = weight.Value }, speed ? null : ratio, tyre ?? 26);
            _dyno.Show(r);
            _dynoNote.Text = r.HasData ? "An estimate from how fast the car sped up, on a flat road with 15% drivetrain loss. Use it to compare pulls on the same road, not as a dyno number." : "The speed readings in this pull are too coarse to work out power.";
        }
        // The highest and lowest value of the channels that matter in a pull.
        _pullInfo.Children.Add(Ui.Text("In this pull", "Muted", 11.5, true).With(0, 0, 0, 6));
        void Row(string role, string name, string fmt, bool max, Func<double, bool>? bad = null)
        {
            if (!log.Has(role)) return;
            var v = Enumerable.Range(p.StartRow, p.Rows).Select(i => log.Get(role, i)).OfType<double>().ToList();
            if (v.Count == 0) return;
            double x = max ? v.Max() : v.Min();
            _pullInfo.Children.Add(Ui.Row(name, x.ToString(fmt), bad?.Invoke(x) == true ? "Bad" : "Text", 150));
        }
        Row("boost", "Highest boost (psi)", "0.0", true); Row("maf", "Highest airflow (g/s)", "0", true); Row("load", "Highest load (g/rev)", "0.00", true);
        Row("afr", "Leanest lambda", "0.00", true, v => v > 0.80); Row("afr", "Richest lambda", "0.00", false, v => v < 0.73);
        Row("fbkc", "Worst feedback knock (°)", "0.0", false, v => v <= -2.05); Row("flkc", "Worst fine knock (°)", "0.0", false, v => v <= -2.05); Row("dam", $"Lowest {log.DamWord}", "0.00", false, v => v < 0.995);
        Row("iat", "Highest intake air (°F)", "0", true);
    }

    // ------------------------------------------------------------ statistics

    private sealed record StatRow(string Name, string Min, string Max, string Mean, string Median, string Count);

    private void FillStats()
    {
        var log = _log!;
        var rows = new List<StatRow>();
        for (int c = 0; c < log.ColCount; c++)
        {
            if (IsTimeColumn(log.Headers[c]) || LogStats.Describe(log.Column(c)) is not { } s) continue;
            string f = s.Range > 200 ? "N0" : s.Range > 20 ? "0.0" : "0.00";
            rows.Add(new(log.Headers[c], s.Min.ToString(f), s.Max.ToString(f), s.Mean.ToString(f), s.Median.ToString(f), s.Count.ToString("N0")));
        }
        _stats.ItemsSource = rows;
    }
}
