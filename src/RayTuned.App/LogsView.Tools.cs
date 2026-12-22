using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App;

// Comparing two pulls, one channel against another, markers, math channels and acceleration times.
public sealed partial class LogsView
{
    // ------------------------------------------------------------ markers

    private readonly ListBox _markList = new() { BorderThickness = new Thickness(0), MaxHeight = 190 };
    private readonly TextBlock _noMarks = Ui.Text("None yet", "Faint", 11.5);
    private readonly TextBox _markText = new() { Height = 28, ToolTip = "What to call the marker. It goes at the line you clicked on the chart." };
    private List<LogMarker> _marks = new();

    private FrameworkElement MarkerPanel()
    {
        var p = new StackPanel { Margin = new Thickness(0, 6, 0, 8) };
        p.Children.Add(Ui.Text("Markers", "Muted", 11.5, true).With(12, 2, 0, 4));
        p.Children.Add(_noMarks.With(12, 0, 0, 4));
        p.Children.Add(_markList);
        var add = new Button { Content = "Add", Margin = new Thickness(6, 0, 0, 0), ToolTip = "Click the chart where it goes first" }; add.Click += (_, _) => AddMarker();
        var row = new DockPanel { Margin = new Thickness(10, 6, 10, 0) }; DockPanel.SetDock(add, Dock.Right); row.Children.Add(add); row.Children.Add(_markText);
        _markText.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { AddMarker(); e.Handled = true; } };
        p.Children.Add(row);
        return p;
    }

    private void AddMarker()
    {
        if (_log is not { } log || _path == null) return;
        if (_chart.CursorRow < 0) { Ui.Tell(_main, "Where should it go?", "Click the chart at the moment you want to mark, then add the marker."); return; }
        var text = _markText.Text.Trim();
        SaveMarks(_marks.Append(new(log.TimeS[_chart.CursorRow], text.Length > 0 ? text : $"Marker {_marks.Count + 1}")));
        _markText.Text = "";
    }

    private void SaveMarks(IEnumerable<LogMarker> marks)
    {
        var list = marks.OrderBy(m => m.TimeS).ToList();
        if (_main.Log.Recording && string.Equals(_path, _main.Log.RecordingPath, StringComparison.OrdinalIgnoreCase)) { Ui.Tell(_main, "Still recording", "This log is being recorded now. Press Ctrl+M to mark a moment, or stop the recording first."); return; }
        try { LogMeta.SaveMarkers(_path!, list); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Ui.Tell(_main, "The marker wasn't saved", ex.Message); return; }
        _marks = list;
        FillMarks();
        DrawChart(true);
    }

    private void FillMarks()
    {
        _markList.Items.Clear();
        foreach (var m in _marks)
        {
            var g = new DockPanel();
            var t = Ui.Text($"{TimeSpan.FromSeconds(m.TimeS):m\\:ss}", "Faint", 11.5).With(0, 0, 8); t.FontFamily = Ui.Mono;
            g.Children.Add(t); g.Children.Add(Ui.Text(m.Text, m.Alarm ? "Warn" : "Text", 12));
            var item = new ListBoxItem { Content = g, ToolTip = m.Text };
            item.PreviewMouseLeftButtonUp += (_, _) => ShowAt(m.TimeS);
            var menu = new ContextMenu(); var del = new MenuItem { Header = "Remove this marker" }; del.Click += (_, _) => SaveMarks(_marks.Where(x => !ReferenceEquals(x, m))); menu.Items.Add(del);
            item.ContextMenu = menu;
            _markList.Items.Add(item);
        }
        _noMarks.Show(_marks.Count == 0);
    }

    // ------------------------------------------------------------ math channels

    private void EditMath()
    {
        var w = new MathWindow(Settings.Current.MathChannels, _file) { Owner = _main };
        if (w.ShowDialog() != true) return;
        Settings.Current.MathChannels = w.Channels.ToList();
        Settings.Current.Save();
        ApplyMath();
    }

    /// <summary>Works the math channels out again for the open log and shows them everywhere channels are listed.</summary>
    private void ApplyMath()
    {
        if (_file == null) return;
        _log = _file.With(Settings.Current.MathChannels);
        FillChannels(); FillStats(); FillScatter(); DrawChart(true);
    }

    // ------------------------------------------------------------ acceleration times

    private readonly ListBox _times = new() { BorderThickness = new Thickness(0), MaxHeight = 260 };
    private readonly TextBlock _timesHead = Ui.Text("Acceleration", "Muted", 11.5, true);

    private void FillTimes()
    {
        _times.Items.Clear();
        double t0 = _log!.TimeS[0];
        foreach (var r in SpeedRuns.Find(_log).OrderBy(r => r.StartS).Take(60))
        {
            var g = new DockPanel { Margin = new Thickness(2, 1, 2, 1) };
            var v = Ui.Text($"{r.Seconds:0.0} s"); v.FontFamily = Ui.Mono; DockPanel.SetDock(v, Dock.Right); g.Children.Add(v);
            g.Children.Add(Ui.Text(r.Name));
            var item = new ListBoxItem { Content = g, HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = $"Starts at {TimeSpan.FromSeconds(r.StartS - t0):m\\:ss}" + (r.TrapMph is double m ? $", {m:0} mph at the end" : "") + ". From the car's own speed reading, so allow a tenth or two. Click to see it on the chart." };
            item.PreviewMouseLeftButtonUp += (_, _) => { _tabs.SelectedIndex = 1; DrawChart(false); _chart.Range(r.StartS - 2, r.StartS + r.Seconds + 2); _chart.SetCursor(r.StartS); };
            _times.Items.Add(item);
        }
        _timesHead.Show(_times.Items.Count > 0); _times.Show(_times.Items.Count > 0);
    }

    // ------------------------------------------------------------ comparing

    private sealed record Stretch(string Name, Pull? Pull) { public override string ToString() => Name; }
    private readonly ComboBox _cmpA = new() { Width = 236 }, _cmpLog = new() { Width = 236 }, _cmpB = new() { Width = 236 }, _cmpBy = new() { Width = 142 };
    private readonly CompareChart _cmpChart = new();
    private readonly ListBox _cmpLanes = new() { SelectionMode = SelectionMode.Multiple, BorderThickness = new Thickness(0) };
    private readonly StackPanel _cmpInfo = new();
    private readonly TextBlock _cmpNote = Ui.Text("", "Muted", 13, wrap: true);
    private readonly HashSet<string> _cmpHidden = new();
    private LoggedData? _bLog;
    private string? _bPath;
    private IReadOnlyList<Pull> _bPulls = Array.Empty<Pull>();
    private List<CompareLane> _lanes = new();

    private UIElement CompareTab()
    {
        var g = new DockPanel();
        var bar = new WrapPanel { Margin = new Thickness(12, 10, 12, 4) };
        void Add(string name, FrameworkElement e, double gap = 14) { bar.Children.Add(Ui.Text(name, "Muted").With(0, 0, 6)); e.Margin = new Thickness(0, 2, gap, 2); bar.Children.Add(e); }
        Add("A", _cmpA); Add("B", _cmpLog, 6); _cmpB.Margin = new Thickness(0, 2, 14, 2); bar.Children.Add(_cmpB); Add("Across", _cmpBy);
        _cmpBy.Items.Add("Engine speed"); _cmpBy.Items.Add("Time"); _cmpBy.SelectedIndex = 0;
        DockPanel.SetDock(bar, Dock.Top); g.Children.Add(bar);
        var left = new DockPanel(); var lh = Ui.Text("Channels in both", "Muted", 11.5, true).With(12, 8, 0, 4); DockPanel.SetDock(lh, Dock.Top); left.Children.Add(lh); left.Children.Add(_cmpLanes);
        var lb = new Border { Width = 190, Child = left, BorderBrush = Ui.B("Line"), BorderThickness = new Thickness(0, 0, 1, 0) }; DockPanel.SetDock(lb, Dock.Left); g.Children.Add(lb);
        var info = new ScrollViewer { Content = _cmpInfo, Width = 268, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6, 8, 14, 0) }; DockPanel.SetDock(info, Dock.Right); g.Children.Add(info);
        var mid = new Grid(); mid.Children.Add(_cmpChart.With(8, 4, 4, 6)); _cmpNote.HorizontalAlignment = HorizontalAlignment.Center; _cmpNote.TextAlignment = TextAlignment.Center; _cmpNote.MaxWidth = 380; mid.Children.Add(_cmpNote); g.Children.Add(mid);
        _cmpA.SelectionChanged += (_, _) => DrawCompare(); _cmpB.SelectionChanged += (_, _) => DrawCompare(); _cmpBy.SelectionChanged += (_, _) => DrawCompare();
        _cmpLog.SelectionChanged += async (_, _) => { if (!_loading) await PickBAsync(); };
        _cmpLanes.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            foreach (ListBoxItem i in _cmpLanes.Items) if (i.IsSelected) _cmpHidden.Remove((string)i.Tag); else _cmpHidden.Add((string)i.Tag);
            ShowLanes();
        };
        return g;
    }

    private static List<Stretch> Stretches(LoggedData log, IReadOnlyList<Pull> pulls) =>
        pulls.Select((p, i) => new Stretch($"Pull {i + 1}, {TimeSpan.FromSeconds(p.StartS - log.TimeS[0]):m\\:ss}, {p.RpmStart:0} to {p.RpmEnd:0} rpm", p)).Append(new("The whole log", null)).ToList();

    private void FillCompare()
    {
        _loading = true;
        _cmpA.ItemsSource = Stretches(_log!, _pulls); _cmpA.SelectedIndex = 0;
        _cmpLog.Items.Clear();
        _cmpLog.Items.Add(new ComboBoxItem { Content = "This log", Tag = _path });
        List<string> files; try { files = new DataLogger(DataLogger.DefaultDir).List(); } catch { files = new(); }
        if (_bPath != null && !files.Contains(_bPath, StringComparer.OrdinalIgnoreCase)) files.Insert(0, _bPath);
        foreach (var f in files.Where(f => !string.Equals(f, _path, StringComparison.OrdinalIgnoreCase)).Take(80)) _cmpLog.Items.Add(new ComboBoxItem { Content = Path.GetFileNameWithoutExtension(f), Tag = f, ToolTip = f });
        _cmpLog.Items.Add(new ComboBoxItem { Content = "Another file…" });
        // A log picked to compare against stays picked when another one is opened as A.
        _cmpLog.SelectedItem = _cmpLog.Items.Cast<ComboBoxItem>().Skip(1).FirstOrDefault(i => i.Tag is string t && string.Equals(t, _bPath, StringComparison.OrdinalIgnoreCase)) ?? _cmpLog.Items[0];
        if (_cmpLog.SelectedIndex == 0) SetB(_log!, _path!, _pulls);
        _loading = false;
        DrawCompare();
    }

    private void SetB(LoggedData log, string path, IReadOnlyList<Pull> pulls)
    {
        bool was = _loading; _loading = true;
        (_bLog, _bPath, _bPulls) = (log, path, pulls);
        _cmpB.ItemsSource = Stretches(log, pulls);
        // The next pull of the same log, or the first of another one.
        _cmpB.SelectedIndex = string.Equals(path, _path, StringComparison.OrdinalIgnoreCase) && pulls.Count > 1 ? 1 : 0;
        _loading = was;
    }

    private async Task PickBAsync()
    {
        var path = (_cmpLog.SelectedItem as ComboBoxItem)?.Tag as string;
        if (path == null)
        {
            var dlg = new OpenFileDialog { Title = "Compare with a log", Filter = LogFilter };
            path = dlg.ShowDialog(_main) == true ? dlg.FileName : _bPath ?? _path;
        }
        if (path != null) await CompareWithAsync(path);
    }

    /// <summary>Puts another log up as B.</summary>
    public async Task CompareWithAsync(string path)
    {
        if (_log == null) { await OpenAsync(path); return; }
        if (string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)) SetB(_log, path, _pulls);
        else
            try
            {
                var (log, pulls) = await Task.Run(() => { var l = LoggedData.Load(path); return (l, l.RowCount > 0 ? PullDetector.Find(l) : Array.Empty<Pull>()); });
                if (log.RowCount == 0) throw new InvalidDataException("It has no samples in it.");
                SetB(log, path, pulls);
            }
            catch (Exception ex) { Ui.Tell(_main, $"Couldn't open {Path.GetFileName(path)}", ex.Message); }
        FillCompare();
    }

    private void DrawCompare()
    {
        if (_loading || _log is not { } log || _bLog is not { } other || _cmpA.SelectedItem is not Stretch a || _cmpB.SelectedItem is not Stretch b) return;
        // Engine speed only makes a scale while it's climbing, so a whole log is laid out by time.
        bool whole = a.Pull == null || b.Pull == null;
        _cmpBy.IsEnabled = !whole; _cmpBy.ToolTip = whole ? "A whole log is always laid out by time" : null;
        bool byRpm = !whole && _cmpBy.SelectedIndex == 0;
        var sa = a.Pull != null ? LogStretch.Of(log, a.Pull) : LogStretch.All(log);
        var sb = b.Pull != null ? LogStretch.Of(other, b.Pull) : LogStretch.All(other);
        _lanes = LogCompare.Lanes(sa, sb, byRpm);
        _loading = true;
        _cmpLanes.Items.Clear();
        foreach (var l in _lanes) _cmpLanes.Items.Add(new ListBoxItem { Content = l.Name, Tag = l.Role, IsSelected = !_cmpHidden.Contains(l.Role) });
        // A first look at a pull that isn't twelve thin lanes.
        if (_cmpHidden.Count == 0 && _lanes.Count > 6) foreach (ListBoxItem i in _cmpLanes.Items) if (i.Tag is "targetBoost" or "flkc" or "dam" or "throttle" or "pedal" or "speed" or "iat" or "coolant" or "rail" or "load") { i.IsSelected = false; _cmpHidden.Add((string)i.Tag); }
        _loading = false;

        _cmpInfo.Children.Clear();
        bool same = string.Equals(_path, _bPath, StringComparison.OrdinalIgnoreCase);
        if (same && a.Pull == b.Pull) { _lanes = new(); _cmpNote.Text = "Pick another pull for B, or another log, to see the two over each other."; ShowLanes(); return; }
        _cmpNote.Text = _lanes.Count == 0 ? "These two have no channels in common." : "";
        if (!whole && LogCompare.TimeBetween(sa, sb) is { } t)
        {
            double d = t.SecondsB - t.SecondsA;
            _cmpInfo.Children.Add(Ui.Text($"{t.FromRpm:N0} to {t.ToRpm:N0} rpm", "Muted", 11.5, true).With(0, 0, 0, 4));
            _cmpInfo.Children.Add(Ui.Row("A", $"{t.SecondsA:0.00} s", nameWidth: 60)); _cmpInfo.Children.Add(Ui.Row("B", $"{t.SecondsB:0.00} s", nameWidth: 60));
            _cmpInfo.Children.Add(Ui.Text(Math.Abs(d) < 0.03 ? "No real difference." : $"{(d < 0 ? "B" : "A")} was {Math.Abs(d):0.00} s quicker.", bold: true, wrap: true).With(0, 4, 0, 4));
            _cmpInfo.Children.Add(Ui.Text("Only a fair race in the same gear, on the same road.", "Faint", 11.5, wrap: true).With(0, 0, 0, 12));
        }
        if (_lanes.Count > 0)
        {
            _cmpInfo.Children.Add(Peak("", "A", "B", true));
            foreach (var l in _lanes)
            {
                bool low = LogCompare.Roles.First(r => r.Role == l.Role).LowIsWorst;
                string F(double? v) => v?.ToString(l.Format) ?? "–";
                _cmpInfo.Children.Add(Peak($"{(low ? "Lowest" : "Highest")} {char.ToLowerInvariant(l.Name[0])}{l.Name[1..]}".Replace(" dAM", " DAM").Replace(" measured AFR", " AFR"), F(low ? l.MinA : l.MaxA), F(low ? l.MinB : l.MaxB), false));
            }
        }
        ShowLanes();
    }

    private static Grid Peak(string name, string a, string b, bool head)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        void Cell(string s, int c, string col) { var t = Ui.Text(s, col, head ? 11.5 : 12); t.ToolTip = s; if (c > 0) { t.TextAlignment = TextAlignment.Right; if (!head) t.FontFamily = Ui.Mono; } Grid.SetColumn(t, c); g.Children.Add(t); }
        Cell(name, 0, "Muted"); Cell(a, 1, head ? "Muted" : "Text"); Cell(b, 2, head ? "Muted" : "Text");
        return g;
    }

    private void ShowLanes()
    {
        bool byRpm = _cmpBy.IsEnabled && _cmpBy.SelectedIndex == 0;
        string Name(string letter, string? path, object? s) => $"{letter}: {(string.Equals(_path, _bPath, StringComparison.OrdinalIgnoreCase) ? "" : Path.GetFileNameWithoutExtension(path) + ", ")}{(s as Stretch)?.Name}";
        _cmpChart.Show(_lanes.Where(l => !_cmpHidden.Contains(l.Role)).ToList(), byRpm ? "Engine speed (rpm)" : "Seconds from the start", byRpm ? "0 rpm" : "0.0 s", Name("A", _path, _cmpA.SelectedItem), Name("B", _bPath, _cmpB.SelectedItem));
    }

    // ------------------------------------------------------------ one channel against another

    private readonly ComboBox _sx = new() { Width = 236 }, _sy = new() { Width = 236 }, _sc = new() { Width = 210 };
    private readonly CheckBox _sWot = new() { Content = "Full throttle only", VerticalAlignment = VerticalAlignment.Center }, _sAvg = new() { Content = "Average", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScatterChart _scatter = new();
    private readonly TextBlock _sNote = Ui.Text("", "Faint", 11.5);

    private UIElement ScatterTab()
    {
        var g = new DockPanel();
        var bar = new WrapPanel { Margin = new Thickness(12, 10, 12, 6) };
        void Add(string name, FrameworkElement e) { bar.Children.Add(Ui.Text(name, "Muted").With(0, 0, 6)); e.Margin = new Thickness(0, 2, 14, 2); bar.Children.Add(e); }
        Add("Up", _sy); Add("Across", _sx); Add("Color", _sc);
        bar.Children.Add(_sWot.With(0, 2, 14, 2)); bar.Children.Add(_sAvg.With(0, 2, 0, 2));
        DockPanel.SetDock(bar, Dock.Top); g.Children.Add(bar);
        DockPanel.SetDock(_sNote, Dock.Bottom); g.Children.Add(_sNote.With(14, 3, 0, 6));
        g.Children.Add(_scatter.With(8, 0, 8));
        foreach (var c in new[] { _sx, _sy, _sc }) c.SelectionChanged += (_, _) => DrawScatter();
        foreach (var c in new[] { _sWot, _sAvg }) c.Click += (_, _) => DrawScatter();
        _scatter.Picked += r => ShowAt(_log!.TimeS[r]);
        return g;
    }

    private void FillScatter()
    {
        _loading = true;
        var log = _log!;
        string? Keep(ComboBox c) => (c.SelectedItem as ComboBoxItem)?.Content as string;
        var (x, y, col) = (Keep(_sx), Keep(_sy), Keep(_sc));
        foreach (var c in new[] { _sx, _sy, _sc })
        {
            c.Items.Clear();
            if (c == _sc) c.Items.Add(new ComboBoxItem { Content = "None", Tag = -1 });
            for (int i = 1; i < log.ColCount; i++) c.Items.Add(new ComboBoxItem { Content = log.Headers[i], Tag = i });
        }
        void Pick(ComboBox c, string? keep, params string[] roles)
        {
            var items = c.Items.Cast<ComboBoxItem>().ToList();
            c.SelectedItem = items.FirstOrDefault(i => (string)i.Content == keep) ?? roles.Select(log.Role).Where(r => r > 0).Select(r => items.First(i => (int)i.Tag == r)).FirstOrDefault() ?? items.FirstOrDefault();
        }
        Pick(_sx, x, "rpm"); Pick(_sy, y, "boost", "afr", "timing", "maf"); Pick(_sc, col);
        _loading = false;
        DrawScatter();
    }

    private void DrawScatter()
    {
        if (_loading || _log is not { } log) return;
        ScatterChart.Axis? A(ComboBox c)
        {
            if ((c.SelectedItem as ComboBoxItem)?.Tag is not int i || i < 1) return null;
            var (n, u) = Channels.SplitHeader(log.Headers[i]);
            return new(n, u, log.Column(i));
        }
        bool wot = _sWot.IsChecked == true;
        _scatter.Show(A(_sx), A(_sy), A(_sc), r => !wot || log.IsWideOpen(r), _sAvg.IsChecked == true);
        _sNote.Text = _scatter.Count == 0 ? (wot ? "No full-throttle samples with both channels." : "No samples with both channels.") : $"{_scatter.Count:N0} samples. Click one to see that moment on the chart.";
    }
}

/// <summary>Makes and changes math channels, trying each formula on the open log as it's typed.</summary>
public sealed class MathWindow : RtDialog
{
    private readonly LoggedData? _log;
    private readonly ListBox _list = new() { Height = 130 };
    private readonly TextBox _name = new() { Width = 200, Height = 28 }, _unit = new() { Width = 80, Height = 28 }, _formula = new() { Height = 30, FontFamily = Ui.Mono };
    private readonly TextBlock _state = Ui.Text("", "Muted", wrap: true);
    private readonly Button _add = new() { Content = "Add" };
    private int _editing = -1;

    public List<MathChannel> Channels { get; }

    public MathWindow(IEnumerable<MathChannel> now, LoggedData? log) : base("Math channels", 640)
    {
        Channels = now.ToList();
        _log = log;
        Para("Channels worked out from the ones in a log. They show up in every log that has what they need.");
        Body.Children.Add(_list);
        var rowN = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 6) };
        rowN.Children.Add(Ui.Text("Name", "Muted").With(0, 0, 6)); rowN.Children.Add(_name); rowN.Children.Add(Ui.Text("Unit", "Muted").With(14, 0, 6)); rowN.Children.Add(_unit);
        Body.Children.Add(rowN);
        Body.Children.Add(Ui.Text("Formula", "Muted").With(0, 0, 0, 3)); Body.Children.Add(_formula);
        Body.Children.Add(_state.With(0, 6, 0, 8));
        var rowB = new StackPanel { Orientation = Orientation.Horizontal };
        var neu = new Button { Content = "New" }; var del = new Button { Content = "Remove" };
        rowB.Children.Add(_add); rowB.Children.Add(neu.With(6)); rowB.Children.Add(del.With(6)); Body.Children.Add(rowB);
        Body.Children.Add(Ui.Text("Names you can use: " + string.Join(", ", MathFormula.Names.Select(n => n.Name)) + ". Any other channel goes in square brackets by its full name, like [Fuel Rail Pressure].\nFunctions: " + MathFormula.Functions + ".", "Faint", 11.5, wrap: true).With(0, 12));

        _add.Click += (_, _) => Keep();
        neu.Click += (_, _) => { _list.SelectedIndex = -1; Load(-1); _name.Focus(); };
        del.Click += (_, _) => { if (_editing < 0) return; Channels.RemoveAt(_editing); Fill(-1); Load(-1); };
        _list.SelectionChanged += (_, _) => { if (_list.SelectedIndex >= 0) Load(_list.SelectedIndex); };
        _formula.TextChanged += (_, _) => Try(); _name.TextChanged += (_, _) => Try();
        AddButton("Cancel", () => DialogResult = false).IsCancel = true;
        AddButton("Save", () => { if (Unkept() && !Keep()) return; DialogResult = true; }, primary: true);
        Fill(-1);
        Load(-1);
    }

    private void Fill(int select)
    {
        _list.Items.Clear();
        foreach (var c in Channels)
        {
            var d = new DockPanel(); var f = Ui.Text(c.Formula, "Muted", 12); f.FontFamily = Ui.Mono;
            var n = Ui.Text(c.Unit.Length > 0 ? $"{c.Name} ({c.Unit})" : c.Name); n.Width = 210; d.Children.Add(n); d.Children.Add(f);
            _list.Items.Add(new ListBoxItem { Content = d });
        }
        _list.SelectedIndex = select;
    }

    private void Load(int i)
    {
        _editing = i;
        var c = i >= 0 ? Channels[i] : new MathChannel("", "", "");
        (_name.Text, _unit.Text, _formula.Text) = (c.Name, c.Unit, c.Formula);
        _add.Content = i >= 0 ? "Change" : "Add";
        Try();
    }

    private bool Unkept() => _formula.Text.Trim().Length > 0 && (_editing < 0 || Channels[_editing] != Now());
    private MathChannel Now() => new(_name.Text.Trim().Replace("(", "").Replace(")", ""), _unit.Text.Trim().Trim('(', ')'), _formula.Text.Trim());

    private bool Try()
    {
        _add.IsEnabled = false;
        if (_formula.Text.Trim().Length == 0) { _state.Say("For example: boost - targetboost", "Faint"); return false; }
        try
        {
            var f = MathFormula.Parse(_formula.Text);
            if (_log == null) _state.Say("The formula is fine.", "Ok");
            else if (f.Evaluate(_log.With(Channels.Take(_editing >= 0 ? _editing : Channels.Count))) is not { } v) _state.Say("The formula is fine, but the open log doesn't have a channel it uses.", "Warn");
            else if (LogStats.Describe(v) is not { } s) _state.Say("The formula is fine, but it has no result anywhere in the open log.", "Warn");
            else _state.Say($"In the open log: {s.Min:0.##} to {s.Max:0.##}, average {s.Mean:0.##}.", "Ok");
        }
        catch (FormatException ex) { _state.Say(ex.Message, "Warn"); return false; }
        if (Now().Name.Length == 0) return false;
        _add.IsEnabled = true;
        return true;
    }

    private bool Keep()
    {
        if (!Try()) { if (Now().Name.Length == 0) _state.Say("Give it a name.", "Warn"); return false; }
        if (_editing >= 0) Channels[_editing] = Now(); else { Channels.Add(Now()); _editing = Channels.Count - 1; }
        Fill(_editing);
        return true;
    }
}
