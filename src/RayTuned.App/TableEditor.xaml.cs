using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>One open table: the grid, its tools, the graph, and the logged data over the cells. Lives in a tab or its own window.</summary>
public partial class TableEditor : UserControl
{
    private readonly TuneSession _s;
    private TuneDocument Doc => _s.Doc;
    public string TableName { get; }
    public TableDef Def { get; }
    public RomTable? Table { get; }
    public SwitchTable? Switch { get; }

    private CellLocator? _locator;
    private CellGrid? _log;
    private int _logRows;           // rows already pooled into _log
    private bool _ready;
    private OverlayChannel _lastOverlay;
    private readonly Stopwatch _sinceSuggest = Stopwatch.StartNew();
    private long _suggestCostMs;
    private int _suggestedAtRows = -1;

    /// <summary>Auto-tune's reading of the current log for this table.</summary>
    public AutoTuneResult? Suggestion { get; private set; }
    public bool SuggestionsOn { get; private set; } = true;
    public bool Traceable => _locator?.CanTrace == true;
    /// <summary>Channels the table's axes need that the current data doesn't have.</summary>
    public List<string> MissingChannels { get; private set; } = new();
    public int SamplesInTable => _log?.TotalSamples ?? 0;
    public OverlayChannel Overlay => CmbOverlay.SelectedItem as OverlayChannel ?? OverlayChannel.Off;

    /// <summary>The selection, the data or the suggestions changed.</summary>
    public event Action? InfoChanged;
    public event Action<TableEditor>? PopOut;
    public event Action? FavoritesChanged;

    public TableEditor(TuneSession session, string name)
    {
        _s = session;
        TableName = name;
        InitializeComponent();
        Def = Doc.Definition.Tables.First(t => t.Name == name);
        TxtName.Text = name;
        TxtDesc.Text = Def.Description ?? "";
        TxtDesc.ToolTip = Def.Description;
        TxtDesc.Show(!string.IsNullOrWhiteSpace(Def.Description));
        _lastOverlay = OverlayChannel.Off;
        ShowStar();

        if (Doc.IsSwitch(Def)) { Switch = Doc.Switch(name); TxtUnits.Text = "switch"; }
        else Table = Doc.Table(name);
        void Fit() { if (_graph is { On: true }) ShowGraph(true); }
        Main.SizeChanged += (_, e) => { Fit(); TxtDesc.Visibility = e.NewSize.Width < 640 ? Visibility.Hidden : Visibility.Visible; };
        Cells.SizeChanged += (_, _) => Fit();
        if (Table == null) { Bar.Show(false); ViewTools.Show(false); GridScroll.Show(false); ShowGraph(false); SwitchScroll.Show(true); }
        else
        {
            var t = Table;
            var size = t.Cells == 1 ? "single value" : t.Cols > 1 ? $"{t.Rows} × {t.Cols}" : $"{t.Rows} rows";
            TxtUnits.Text = (t.Codec.Units.Length > 0 ? t.Codec.Units + ", " : "") + size;
            _locator = new CellLocator(t, Doc.Work);
            CmbOverlay.ItemsSource = OverlayChannel.All.Select(o => o.Role == "dam" ? o with { Label = $"{Doc.DamWord}, lowest" } : o).ToArray();
            CmbOverlay.IsEnabled = _locator.CanTrace;
            _lastOverlay = OverlayChannel.For(t);
            CmbOverlay.SelectedItem = _locator.CanTrace ? _lastOverlay : OverlayChannel.Off;
            if (!_locator.CanTrace) CmbOverlay.ToolTip = "This table's axes aren't something a log records, so log data can't be placed on it.";
            EditTools.IsEnabled = Doc.CanEdit;
            TglGraph.IsChecked = Settings.Current.ShowGraph;
            Cells.SelectionChanged += () => { UpdateSelection(); InfoChanged?.Invoke(); };
            Cells.ValueTyped += s => { if (Number(s, out var v)) Apply(_ => TableTools.Set(t, Cells.Selection, v), $"Set to {s}"); };
            Cells.Nudge += Step;
            Cells.PreviewKeyDown += Cells_PreviewKeyDown;
            Cells.ContextMenu = BuildMenu();
        }
        Loaded += (_, _) => Attach(true);
        Unloaded += (_, _) => Attach(false);
        _ready = true;
        Refresh();
    }

    private bool _attached;
    private void Attach(bool on)
    {
        if (on == _attached) return;
        _attached = on;
        if (on)
        {
            Doc.Changed += Refresh; _s.ReferenceChanged += Refresh; _s.DataChanged += RebuildData; _s.Live.Tick += OnTick; _s.Live.Changed += OnLiveChanged;
            Refresh();
            RebuildData();
        }
        else { Doc.Changed -= Refresh; _s.ReferenceChanged -= Refresh; _s.DataChanged -= RebuildData; _s.Live.Tick -= OnTick; _s.Live.Changed -= OnLiveChanged; }
    }

    public CellRange Selection => Cells.Selection;
    public void Select(int r1, int c1, int r2, int c2) => Cells.Select(r1, c1, r2, c2);
    public void FocusGrid() => Cells.Focus();
    public void Say(string text, bool good = false) { TxtMsg.Text = text; TxtMsg.ToolTip = text; TxtMsg.Foreground = Ui.B(good ? "Ok" : "Warn"); }

    // ------------------------------------------------------------ drawing

    private GridView View => SegRef.IsChecked == true ? GridView.Reference : SegDiff.IsChecked == true ? GridView.Difference : GridView.Tune;

    private void View_Checked(object sender, RoutedEventArgs e) { if (_ready) Refresh(); }

    public static string AxisName(TableAxis? a) => a == null ? "" : a.Units.Length > 0 && !a.Name.Contains(a.Units) ? $"{a.Name} ({a.Units})" : a.Name;

    private void Refresh()
    {
        if (!_ready) return;
        if (Table == null) { RenderSwitch(); return; }
        var t = Table;
        var v = Doc.Values(t);
        var rf = _s.Reference(t);
        SegRef.Content = _s.RefName;
        SegRef.IsEnabled = SegDiff.IsEnabled = rf != null;
        if (rf == null && SegTune.IsChecked != true) { SegTune.IsChecked = true; return; }
        BtnReset.ToolTip = _s.Compare == null ? "Put the selected cells back to stock (R)" : "Copy the other ROM's values into the selected cells (R)";
        BtnReset.Content = _s.Compare == null ? "Reset" : "Copy in";
        var refv = rf ?? v;
        var changed = Enumerable.Range(0, t.Cells).Select(i => rf != null && Math.Abs(v[i] - refv[i]) > 1e-9).ToArray();
        string[] xl = t.X?.Labels(Doc.Work) ?? new[] { t.Codec.Units.Length > 0 ? t.Codec.Units : "Value" };
        string[] yl = t.Y?.Labels(Doc.Work) ?? Enumerable.Range(1, t.Rows).Select(i => t.Rows == 1 ? "" : i.ToString()).ToArray();
        Cells.Show(new GridModel(t, v, refv, changed, xl, yl, AxisName(t.X), AxisName(t.Y), _s.RefName, View, !Doc.CanEdit || View != GridView.Tune));
        EditTools.IsEnabled = Doc.CanEdit && View == GridView.Tune;
        DrawGraph(v, refv, xl, yl);
        UpdateSelection();
        if (_attached && Suggestion != null) Suggest();   // current values moved, so what's left to suggest did too
        InfoChanged?.Invoke();
    }

    private void DrawGraph(double[] v, double[] refv, string[] xl, string[] yl)
    {
        var t = Table!;
        bool surface = t.Rows > 1 && t.Cols > 1, curve = !surface && t.Cells > 1;
        ShowGraph((surface || curve) && TglGraph.IsChecked == true);
        TglGraph.IsEnabled = surface || curve;
        Surface.Show(surface);
        Curve.Show(curve);
        var shown = View == GridView.Reference ? refv : View == GridView.Difference ? v.Zip(refv, (a, b) => a - b).ToArray() : v;
        if (surface) Surface.Show(shown, t.Rows, t.Cols, xl, yl, AxisName(t.X), AxisName(t.Y), t.Codec.Units, View == GridView.Difference);
        else if (curve)
        {
            var axis = t.Rows > 1 ? t.Y : t.X;
            var named = axis?.Values(Doc.Work) == null && axis?.FixedLabels is { } l && l.Length == t.Cells ? l : null;
            var x = axis?.Values(Doc.Work) is { } av && av.Length == t.Cells ? av : Enumerable.Range(1, t.Cells).Select(i => (double)i).ToArray();
            double[]? sug = null;
            if (Suggestion?.HasChanges == true && SuggestionsOn) { sug = (double[])v.Clone(); foreach (var c in Suggestion.Changes) sug[t.Index(c.Row, c.Col)] = c.Suggested; }
            Curve.Show(x, shown, View == GridView.Tune ? refv : null, View == GridView.Tune ? sug : null, AxisName(axis), t.Codec.Units, _s.RefName, t.Codec.Format, named);
        }
    }

    private (bool On, bool Side)? _graph;

    private void ShowGraph(bool on)
    {
        // A one-column table is tall and narrow, so its graph goes beside it when there's room.
        bool side = Table is { Cols: 1 } && (Main.ActualWidth <= 0 || Main.ActualWidth - Cells.DesiredSize.Width > 340);
        if (_graph == (on, side)) return;
        _graph = (on, side);
        GraphHost.Show(on);
        GraphSplit.Show(on && !side);
        SplitRow.Height = new GridLength(on && !side ? 5 : 0);
        GraphRow.Height = on && !side ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        CellCol.Width = on && side ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        SideCol.Width = on && side ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(GraphHost, side ? 0 : 2);
        Grid.SetColumn(GraphHost, side ? 1 : 0);
        GraphHost.Margin = side ? new Thickness(6, 0, 10, 10) : default;
    }

    private void Graph_Click(object sender, RoutedEventArgs e) { Settings.Current.ShowGraph = TglGraph.IsChecked == true; Refresh(); }

    private void RenderSwitch()
    {
        SwitchPanel.Children.Clear();
        if (Switch is not { } s)
        {
            SwitchPanel.Children.Add(Ui.Text("This table can't be opened: " + (Doc.TableError(TableName) ?? "unknown reason") + "\n\nThat's usually a gap in the definition file, not a problem with your ROM.", "Warn", wrap: true));
            return;
        }
        int cur = s.Current(Doc.Work), stock = s.Current(Doc.Stock);
        for (int i = 0; i < s.Options.Count; i++)
        {
            int idx = i;
            var rb = new RadioButton { Content = s.Options[i].Name + (i == stock ? "   (stock)" : ""), IsChecked = i == cur, IsEnabled = Doc.CanEdit, Margin = new Thickness(0, 5, 0, 5), FontSize = 13.5 };
            rb.Checked += (_, _) => { if (s.Current(Doc.Work) == idx) return; try { Doc.SetSwitch(s, idx); } catch (Exception ex) { Say(ex.Message); RenderSwitch(); } };
            SwitchPanel.Children.Add(rb);
        }
        if (cur < 0) SwitchPanel.Children.Add(Ui.Text($"The ROM holds {Convert.ToHexString(Doc.Work, s.Address, s.Length)}, which isn't one of the listed options. Leave it unless you know why.", "Warn", wrap: true).With(0, 8));
        TxtSel.Text = cur == stock ? "Same as stock" : "Changed from stock";
    }

    /// <summary>Axis position of a cell, e.g. "2,400 rpm, 1.20 g/rev".</summary>
    public string Where(int r, int c)
    {
        if (Table is not { } t) return "";
        // Some definitions keep the unit in the axis name: "MAF Sensor Voltage (V)".
        string One(TableAxis? a, int i) => a?.Labels(Doc.Work) is { } l && i < l.Length ? $"{l[i]} {(a.Units.Length > 0 ? a.Units : Channels.SplitHeader(a.Name).Unit)}".Trim() : "";
        return string.Join(", ", new[] { t.Cols > 1 ? One(t.X, c) : "", t.Rows > 1 ? One(t.Y, r) : "" }.Where(x => x.Length > 0));
    }

    private void UpdateSelection()
    {
        if (Table is not { } t) return;
        var sel = Cells.Selection;
        var v = Doc.Values(t);
        var f = t.Codec.Format;
        if (sel.Count == 1) TxtSel.Text = $"{Where(sel.Top, sel.Left)}:  {f(v[t.Index(sel.Top, sel.Left)])} {t.Codec.Units}";
        else
        {
            var x = sel.Cells().Select(c => v[t.Index(c.Row, c.Col)]).ToList();
            TxtSel.Text = $"{sel.Count} cells ({sel.Rows} × {sel.Cols})   min {f(x.Min())}   max {f(x.Max())}   average {f(x.Average())}";
        }
        Surface.SetSelection(sel.Top, sel.Left, sel.Bottom, sel.Right);
    }

    // ------------------------------------------------------------ logged data

    private void OnLiveChanged() { if (_s.IsLive) RebuildData(); }

    private void RebuildData()
    {
        if (Table is not { } t || _locator is not { CanTrace: true } loc) return;
        _log = null;
        _logRows = 0;
        Suggestion = null;
        _suggestedAtRows = -1;
        Cells.SetTrack(null); Surface.SetMark(null); Curve.SetMark(null);
        var rows = _s.Rows;
        // Needs() names roles; check the source can give them before promising anything.
        MissingChannels = rows == null || rows.RowCount == 0 ? new() : loc.Needs().Where(n => !rows.Has(n)).Select(Channels.Label).ToList();
        PoolNewRows();
        Suggest();
        InfoChanged?.Invoke();
    }

    private void PoolNewRows()
    {
        if (Table is not { } t || _locator is not { CanTrace: true } loc || _s.Rows is not { } rows) return;
        if (rows.RowCount < _logRows) { _log = null; _logRows = 0; }   // the live buffer was cleared or trimmed
        if (rows.RowCount == _logRows) return;
        _log ??= new CellGrid(t.Rows, t.Cols);
        var read = Overlay.Reader;
        for (; _logRows < rows.RowCount; _logRows++)
        {
            int row = _logRows;
            if (loc.Locate(role => rows.Get(role, row)) is { } c) _log.Add(c.Row, c.Col, read(rows, row));
        }
    }

    private DateTime _lastDraw = DateTime.MinValue;

    private void OnTick()
    {
        if (!_s.IsLive || Table == null || _locator is not { CanTrace: true } loc || _s.Rows is not { RowCount: > 0 } rows || !IsVisible) return;
        if (MissingChannels.Count == 0 && _logRows == 0) MissingChannels = loc.Needs().Where(n => !rows.Has(n)).Select(Channels.Label).ToList();
        PoolNewRows();
        int last = rows.RowCount - 1;
        bool on = Overlay != OverlayChannel.Off;
        var cell = on ? loc.Locate(role => rows.Get(role, last)) : null;
        Cells.SetTrack(cell);
        Surface.SetMark(cell);
        if (cell is { } m && Table.Cols == 1 && Table.Y?.Values(Doc.Work) is { } ax && m.Row < ax.Length) Curve.SetMark(ax[m.Row]);
        // The numbers in the cells don't need redrawing 25 times a second.
        if ((DateTime.UtcNow - _lastDraw).TotalMilliseconds < 300) return;
        _lastDraw = DateTime.UtcNow;
        if (_sinceSuggest.ElapsedMilliseconds > Math.Max(1500, _suggestCostMs * 25) && rows.RowCount != _suggestedAtRows) Suggest();
        else DrawOverlay();
        InfoChanged?.Invoke();
    }

    private void Suggest()
    {
        if (Table is not { } t) return;
        var sw = Stopwatch.StartNew();
        if (AutoTune.KindOf(t) != AutoTuneKind.None && _s.Rows is { RowCount: > 0 } rows && Overlay != OverlayChannel.Off)
        {
            var r = AutoTune.Suggest(t, Doc.Work, rows);
            var now = Doc.Values(t);
            var open = r.Changes.Where(c => !_s.IsApplied(TableName, t.Index(c.Row, c.Col), now[t.Index(c.Row, c.Col)])).ToList();
            AlreadyApplied = open.Count < r.Changes.Count && !open.Any(c => c.Changed);
            Suggestion = AlreadyApplied ? r with { Changes = open, Message = "These suggestions are already in the tune. Flash it and log again before the next pass." } : r with { Changes = open };
            _suggestedAtRows = rows.RowCount;
        }
        else Suggestion = null;
        _suggestCostMs = sw.ElapsedMilliseconds;
        _sinceSuggest.Restart();
        DrawOverlay();
        if (Table.Cols == 1) DrawGraph(Doc.Values(t), _s.Reference(t) ?? Doc.Values(t), t.X?.Labels(Doc.Work) ?? Array.Empty<string>(), t.Y?.Labels(Doc.Work) ?? Array.Empty<string>());
    }

    private void DrawOverlay()
    {
        var o = Overlay;
        bool on = o != OverlayChannel.Off && _log is { TotalSamples: > 0 };
        Cells.SetOverlay(on ? _log : null, o.Role == null ? null : o.Text, o.Worst, on && SuggestionsOn && Suggestion?.HasChanges == true ? Suggestion.Changes : null);
    }

    private void Overlay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (Overlay != OverlayChannel.Off) _lastOverlay = Overlay;
        RebuildData();
    }

    public void ToggleOverlay() { if (CmbOverlay.IsEnabled) CmbOverlay.SelectedItem = Overlay == OverlayChannel.Off ? _lastOverlay : OverlayChannel.Off; }
    public void ShowSuggestions(bool on) { SuggestionsOn = on; DrawOverlay(); Refresh(); }

    /// <summary>What a cell holds from the log: samples and average, lowest, highest of the shown channel.</summary>
    public (int Samples, double Mean, double Min, double Max)? LoggedAt(int r, int c) => _log is { } g && g.Count(r, c) > 0 ? (g.Count(r, c), g.Mean(r, c), g.Min(r, c), g.Max(r, c)) : null;
    public CellChange? SuggestedAt(int r, int c) => Suggestion?.Changes.FirstOrDefault(x => x.Row == r && x.Col == c && x.Changed);

    public void ApplySuggestions(bool selectionOnly)
    {
        if (Suggestion is not { HasChanges: true } sug || Table is not { } t) return;
        var pick = sug.Changes.Where(c => c.Changed && (!selectionOnly || Cells.Selection.Contains(c.Row, c.Col))).ToList();
        if (pick.Count == 0) { Say("No suggestions in the selected cells."); return; }
        try
        {
            var cells = pick.Select(c => (Index: t.Index(c.Row, c.Col), Value: t.Codec.Quantize(c.Suggested))).ToList();
            _s.MarkApplied(TableName, cells);   // before the edit, so redrawing doesn't offer them again
            Doc.SetValues(t, cells, $"{TableName}: auto-tune, {pick.Count} cells");
            Say($"Applied {pick.Count} suggested change{(pick.Count == 1 ? "" : "s")}. Ctrl+Z undoes it.", true);
        }
        catch (Exception ex) { Say(ex.Message); }
    }

    /// <summary>Everything this log suggests for the table is already in the tune.</summary>
    public bool AlreadyApplied { get; private set; }

    // ------------------------------------------------------------ editing

    private void Apply(Func<double[], List<(int, double)>> make, string what)
    {
        if (Table is not { } t) return;
        if (!Doc.CanEdit) { Say("This ROM is view only."); return; }
        if (View != GridView.Tune) { Say("Switch the view to Tune to edit."); return; }
        try { Doc.SetValues(t, make(Doc.Values(t)), $"{TableName}: {what}"); TxtMsg.Text = ""; }
        catch (Exception ex) { Say(ex.Message); }
    }

    private bool Number(string s, out double v)
    {
        // Accept the local decimal comma too, but never read "1,234" as 1234 by accident.
        if (double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v)) return true;
        Say($"\"{s}\" isn't a number.");
        return false;
    }

    private bool Box(out double v) { if (ValueBox.Text.Trim().Length > 0) return Number(ValueBox.Text, out v); v = 0; Say("Type a value first."); ValueBox.Focus(); return false; }

    private void Step(int n) => Apply(v => TableTools.Nudge(Table!, v, Cells.Selection, n), n > 0 ? "Step up" : "Step down");
    private static int Steps => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
    private void Up_Click(object s, RoutedEventArgs e) => Step(Steps);
    private void Down_Click(object s, RoutedEventArgs e) => Step(-Steps);
    private void Set_Click(object s, RoutedEventArgs e) { if (Box(out var v)) Apply(_ => TableTools.Set(Table!, Cells.Selection, v), $"Set to {ValueBox.Text.Trim()}"); }
    private void Add_Click(object s, RoutedEventArgs e) { if (Box(out var v)) Apply(x => TableTools.Add(Table!, x, Cells.Selection, v), $"Add {ValueBox.Text.Trim()}"); }
    private void Percent_Click(object s, RoutedEventArgs e) { if (Box(out var v)) Apply(x => TableTools.Percent(Table!, x, Cells.Selection, v), $"Change by {ValueBox.Text.Trim()}%"); }
    private void Multiply_Click(object s, RoutedEventArgs e) { if (Box(out var v)) Apply(x => TableTools.Percent(Table!, x, Cells.Selection, (v - 1) * 100), $"Multiply by {ValueBox.Text.Trim()}"); }
    private void Smooth_Click(object s, RoutedEventArgs e) => Apply(x => TableTools.Smooth(Table!, x, Cells.Selection), "Smooth");
    private void Across_Click(object s, RoutedEventArgs e) { if (Cells.Selection.Cols < 3) { Say("Select at least three columns to interpolate across."); return; } Apply(x => TableTools.InterpolateAcross(Table!, x, Cells.Selection, Table!.X?.Values(Doc.Work)), "Interpolate across"); }
    private void DownCols_Click(object s, RoutedEventArgs e) { if (Cells.Selection.Rows < 3) { Say("Select at least three rows to interpolate down."); return; } Apply(x => TableTools.InterpolateDown(Table!, x, Cells.Selection, Table!.Y?.Values(Doc.Work)), "Interpolate down"); }
    private void Reset_Click(object s, RoutedEventArgs e)
    {
        if (Table is not { } t || _s.Reference(t) is not { } rf) return;
        Apply(_ => Cells.Selection.Cells().Select(c => (t.Index(c.Row, c.Col), rf[t.Index(c.Row, c.Col)])).ToList(), _s.Compare == null ? "Back to stock" : "Copy from the other ROM");
    }

    private void ValueBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { Set_Click(sender, e); Cells.Focus(); e.Handled = true; } else if (e.Key == Key.Escape) { Cells.Focus(); e.Handled = true; } }

    private void Copy() { if (Table is { } t) { try { Clipboard.SetText(TableTools.Copy(t, View == GridView.Reference ? _s.Reference(t)! : Doc.Values(t), Cells.Selection)); Say("Copied.", true); } catch (Exception ex) { Say("Couldn't copy: " + ex.Message); } } }
    private void Paste()
    {
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; } catch { return; }
        if (text.Length > 0) Apply(_ => TableTools.Paste(Table!, Cells.Selection, text), "Paste");
    }

    private void Cells_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control, none = Keyboard.Modifiers == ModifierKeys.None;
        if (ctrl && e.Key == Key.C) Copy();
        else if (ctrl && e.Key == Key.V) Paste();
        else if (none && e.Key == Key.H) Across_Click(this, e);
        else if (none && e.Key == Key.V) DownCols_Click(this, e);
        else if (none && e.Key == Key.R) Reset_Click(this, e);
        else if (none && e.Key == Key.S) Smooth_Click(this, e);
        else if (none && e.Key == Key.M) { ValueBox.Focus(); ValueBox.SelectAll(); Say("Type a factor, then press × to multiply.", true); }
        else return;
        e.Handled = true;
    }

    private ContextMenu BuildMenu()
    {
        var m = new ContextMenu();
        void Item(string text, string keys, Action act, bool edit = true)
        {
            var i = new MenuItem { Header = text, InputGestureText = keys };
            i.Click += (_, _) => act();
            if (edit) m.Opened += (_, _) => i.IsEnabled = Doc.CanEdit && View == GridView.Tune;
            m.Items.Add(i);
        }
        Item("Copy", "Ctrl+C", Copy, false);
        Item("Paste", "Ctrl+V", Paste);
        m.Items.Add(new Separator());
        Item("Interpolate across", "H", () => Across_Click(this, new()));
        Item("Interpolate down", "V", () => DownCols_Click(this, new()));
        Item("Smooth", "S", () => Smooth_Click(this, new()));
        m.Items.Add(new Separator());
        Item("Reset selected cells", "R", () => Reset_Click(this, new()));
        Item("Reset whole table to stock", "", () => { if (Table is { } t) Doc.RevertTable(t); });
        m.Items.Add(new Separator());
        Item("Export table as CSV…", "", Export, false);
        return m;
    }

    private void Export()
    {
        if (Table is not { } t) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Export table", Filter = "CSV (*.csv)|*.csv", FileName = string.Concat(TableName.Split(Path.GetInvalidFileNameChars())) + ".csv" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        var v = Doc.Values(t);
        var yl = t.Y?.Labels(Doc.Work);
        var lines = new List<string> { "," + string.Join(",", t.X?.Labels(Doc.Work) ?? new[] { t.Codec.Units }) };
        for (int r = 0; r < t.Rows; r++) lines.Add((yl != null && r < yl.Length ? yl[r] : "") + "," + string.Join(",", Enumerable.Range(0, t.Cols).Select(c => t.Codec.Format(v[t.Index(r, c)]))));
        try { File.WriteAllLines(dlg.FileName, lines); Say($"Saved {Path.GetFileName(dlg.FileName)}.", true); } catch (Exception ex) { Say(ex.Message); }
    }

    // ------------------------------------------------------------ favorites and windows

    private void ShowStar() { bool on = Settings.Current.Starred.Contains(TableName); BtnStar.Content = on ? "\uE735" : "\uE734"; BtnStar.Foreground = Ui.B(on ? "Warn" : "Muted"); BtnStar.ToolTip = on ? "Remove from favorites" : "Add to favorites"; }
    private void Star_Click(object sender, RoutedEventArgs e)
    {
        var s = Settings.Current.Starred;
        if (!s.Remove(TableName)) s.Add(TableName);
        Settings.Current.Save();
        ShowStar();
        FavoritesChanged?.Invoke();
    }

    public bool Detached { set { BtnPop.Content = value ? "\uE73F" : "\uE8A7"; BtnPop.ToolTip = value ? "Put back in the main window" : "Open in its own window"; } }
    private void Pop_Click(object sender, RoutedEventArgs e) => PopOut?.Invoke(this);
}
