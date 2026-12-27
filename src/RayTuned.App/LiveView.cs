using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>Live values from the car: a tile per channel, rolling traces of the ones you pick, and a knock watch.</summary>
public sealed class LiveView : Grid, IWorkspace
{
    private sealed class Tile
    {
        public required LogParam P; public required int Index; public required Border Box; public required TextBlock Value, Peak; public required Border Mark;
        public double Min = double.NaN, Max = double.NaN;
        // Shown in the units a US tuner reads; the log file keeps the ECU's own.
        public bool Celsius => Channels.IsCelsius(P.Unit);
        public double Shown(double v) => Celsius ? v * 1.8 + 32 : v;
        public string Unit => P.Id == EthanolChannels.StatusId ? "" : Celsius || P.Unit == "F" ? "°F" : P.Unit is "degrees" or "deg" ? "°" : P.Unit;
        public string Text(double v) => P.Id == EthanolChannels.StatusId && EthanolChannels.Word(v) is { } word ? word : Celsius || P.Unit.Equals("rpm", StringComparison.OrdinalIgnoreCase) ? Shown(v).ToString("0") : P.Format(v);
    }

    private readonly MainWindow _main;
    private LogSession Log => _main.Log;
    private readonly WrapPanel _tiles = new();
    private readonly List<Tile> _all = new();
    private readonly HashSet<string> _traced = new();
    private readonly TraceChart _chart = new() { Interactive = false };
    private readonly ComboBox _span = new() { Width = 104 };
    private readonly DockPanel _body = new();
    private readonly StackPanel _empty = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Width = 440 };
    private readonly TextBlock _emptyHead = Ui.Text("", size: 20, bold: true), _emptyText = Ui.Text("", "Muted", wrap: true);
    private readonly Button _emptyBtn = new() { Content = "Connect", Style = Ui.S("Primary"), Padding = new Thickness(16, 7, 16, 7), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _source = Ui.Text("", "Muted"), _hint = Ui.Text("Click a value to add it to the graph", "Faint", 12);
    private readonly Button _mark = new() { Content = "Add marker", ToolTip = "Mark this moment in the log being recorded (Ctrl+M)" };
    private LiveBuffer? _buffer;
    private long _seen;   // samples looked at since the buffer was made, dropped ones included
    private static readonly double[] Spans = { 15, 30, 60, 180 };

    // Knock watch
    private KnockMonitor _knock = NewMonitor();
    private readonly Border _knockHead = new() { CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 9, 12, 9) };
    private readonly TextBlock _knockText = Ui.Text("", bold: true, size: 14), _knockWhy = Ui.Text("", "Muted", 12, wrap: true);
    private readonly TextBlock[] _kNow = new TextBlock[3], _kWorst = new TextBlock[3];
    private readonly ListBox _events = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private int _eventsShown = -1;
    private readonly TextBlock _damName = Ui.Text("DAM", "Muted");

    // One correction step (-1.4°) is normal; -2.1° or more is the line the log check uses too.
    private static KnockMonitor NewMonitor() => new(new KnockThresholds { CautionCorrection = -1.35, KnockCorrection = -2.05 });

    public LiveView(MainWindow main)
    {
        _main = main;
        Background = Ui.B("Bg");

        var bar = new DockPanel { Margin = new Thickness(14, 10, 14, 8) };
        var channels = new Button { Content = "Channels…", ToolTip = "Choose what to read and log" };
        channels.Click += async (_, _) => await PickChannels();
        var reset = new Button { Content = "Reset peaks", ToolTip = "Clear the lowest and highest values and the knock list" }.With(6);
        reset.Click += (_, _) => ResetPeaks();
        var alarms = new Button { Content = "Alarms…", ToolTip = "Sounds for knock, lean fuel, high boost, heat and the ethanol sensor" }.With(6);
        alarms.Click += (_, _) => PickAlarms();
        _mark.Click += (_, _) => Log.MarkNow();
        bar.Children.Add(channels); bar.Children.Add(alarms); bar.Children.Add(reset); bar.Children.Add(_mark.With(6));
        foreach (var s in new[] { "Last 15 s", "Last 30 s", "Last 60 s", "Last 3 min" }) _span.Items.Add(s);
        _span.SelectedIndex = 1;
        DockPanel.SetDock(_span, Dock.Right);
        bar.Children.Add(_span);
        DockPanel.SetDock(_hint, Dock.Right); bar.Children.Add(_hint.With(0, 0, 10));
        _source.TextTrimming = TextTrimming.CharacterEllipsis;
        bar.Children.Add(_source.With(14)); // last, so it gets the room that's left
        DockPanel.SetDock(bar, Dock.Top);
        _body.Children.Add(bar);

        var knock = KnockPanel();
        DockPanel.SetDock(knock, Dock.Right);
        _body.Children.Add(knock);

        var mid = new Grid { Margin = new Thickness(10, 0, 6, 8) };
        // The tiles take what they need, up to 60%, and the graph gets the rest.
        mid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mid.RowDefinitions.Add(new RowDefinition());
        var scroll = new ScrollViewer { Content = _tiles, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 0, 0, 6) };
        mid.SizeChanged += (_, e) => scroll.MaxHeight = Math.Max(90, e.NewSize.Height * 0.6);
        mid.Children.Add(scroll);
        Grid.SetRow(_chart, 1); mid.Children.Add(_chart);
        _body.Children.Add(mid);

        _empty.Children.Add(_emptyHead); _empty.Children.Add(_emptyText.With(0, 4, 0, 14)); _empty.Children.Add(_emptyBtn);
        _emptyBtn.Click += async (_, _) => await _main.ConnectAsync();
        Children.Add(_body);
        Children.Add(_empty);

        Log.Changed += Update;
        _main.Connection.Changed += Update;
        Log.Tick += OnTick;
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };   // redraw at a steady pace whatever the read rate
        t.Tick += (_, _) => { if (IsVisible && _dirty) { _dirty = false; Draw(); } };
        t.Start();
        Update();
    }

    public void Shown() { Update(); _dirty = true; }

    private void Update()
    {
        bool has = _all.Count > 0 && _main.Connection.IsConnected;
        if (Log.Buffer is { } b && !ReferenceEquals(b, _buffer)) { BuildTiles(b); has = true; }
        if (!_main.Connection.IsConnected) has = false;
        _body.Show(has);
        _empty.Show(!has);
        _emptyHead.Text = _main.Connection.State switch { ConnState.Connected when Log.Error != null => "No live data", ConnState.Connected => "Starting…", ConnState.Connecting => "Connecting…", _ => "Not connected" };
        _emptyText.Text = Log.Error ?? "Pick your cable at the top right and connect with the ignition on. Values appear here, on the tables, and in any log you record.";
        _emptyBtn.Show(_main.Connection.State == ConnState.Disconnected);
        _source.Text = !Log.Running ? "" : Log.UsesSubUds ? $"{Log.Params.Count} channels from the ECU's own values{(Log.Match.Note is { Length: > 0 } note ? ", " + note : "")}" : $"{Log.Params.Count} standard OBD-II channels. {Log.Match.WhyStandard}";
        _source.ToolTip = Log.Running ? Log.Match.Explain : null;
        bool standard = Log.Running && !Log.UsesSubUds;
        _source.Foreground = Ui.B(standard ? "Warn" : "Muted");
        _hint.Show(!standard); // that text is longer, and matters more
        _mark.IsEnabled = Log.Recording;
    }

    private void BuildTiles(LiveBuffer b)
    {
        _buffer = b;
        _seen = 0;
        _tiles.Children.Clear();
        _all.Clear();
        for (int i = 0; i < b.Params.Count; i++)
        {
            var p = b.Params[i];
            var mark = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 10) };
            var val = new TextBlock { FontFamily = Ui.Mono, FontSize = 25, FontWeight = FontWeights.SemiBold, Text = "–" };
            var peak = Ui.Text("", "Faint", 11); peak.FontFamily = Ui.Mono;
            var unit = Ui.Text("", "Muted", 11.5).With(5, 0, 0, 4); unit.VerticalAlignment = VerticalAlignment.Bottom;
            var line = new StackPanel { Orientation = Orientation.Horizontal }; line.Children.Add(val); line.Children.Add(unit);
            var s = new StackPanel { Margin = new Thickness(13, 7, 8, 7) };
            var name = Ui.Text(p.Name, "Muted", 11.5); name.ToolTip = p.Name;
            s.Children.Add(name); s.Children.Add(line); s.Children.Add(peak);
            var g = new Grid(); g.Children.Add(mark); g.Children.Add(s);
            var box = new Border { Width = 176, Margin = new Thickness(4), Background = Ui.B("Panel"), BorderBrush = Ui.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = g, Cursor = Cursors.Hand };
            var tile = new Tile { P = p, Index = i, Box = box, Value = val, Peak = peak, Mark = mark };
            unit.Text = tile.Unit;
            box.MouseLeftButtonDown += (_, _) => { if (!_traced.Remove(p.Id) && _traced.Count < 8) _traced.Add(p.Id); MarkTraced(); _dirty = true; };
            _all.Add(tile);
            _tiles.Children.Add(box);
        }
        if (!_all.Any(t => _traced.Contains(t.P.Id)))
            foreach (var r in new[] { "rpm", "boost", "afr", "fbkc", "flkc" }) { int c = b.Channels.Col(r); if (c >= 0) _traced.Add(b.Params[c].Id); }
        MarkTraced();
        ResetPeaks();
    }

    private void MarkTraced() { foreach (var t in _all) t.Mark.Background = _traced.Contains(t.P.Id) ? Ui.B("Accent") : Brushes.Transparent; }

    private void ResetPeaks()
    {
        foreach (var t in _all) { t.Min = t.Max = double.NaN; t.Peak.Text = ""; }
        _knock = NewMonitor();
        _main.Alarms.Clear();
        _eventsShown = -1;
        _dirty = true;
    }

    private bool _dirty;

    // Peaks and knock look at every sample, even while another screen is in front; only drawing is skipped.
    private void OnTick()
    {
        if (_buffer is not { } b) return;
        // The buffer sheds its oldest rows when it's full. Counting from the start keeps the rest from being read, and their knock counted, twice.
        for (_seen = Math.Max(_seen, b.Dropped); _seen < b.Dropped + b.RowCount; _seen++)
        {
            int row = (int)(_seen - b.Dropped);
            foreach (var t in _all)
            {
                double v = b.Raw(t.Index, row);
                if (!double.IsFinite(v)) continue;
                if (!(v >= t.Min)) t.Min = v;
                if (!(v <= t.Max)) t.Max = v;
            }
            _knock.Push(new KnockReading(b.TimeOf(row), b.Get("rpm", row), b.Get("load", row), b.Get("dam", row), b.Get("fbkc", row), b.Get("flkc", row)));
        }
        _dirty = true;
    }

    private void Draw()
    {
        if (_buffer is not { RowCount: > 0 } b) return;
        int last = b.RowCount - 1;
        var hot = new HashSet<int>();
        void Hot(string role, Func<double, bool> bad) { int c = b.Channels.Col(role); if (c >= 0 && b.Get(role, last) is double v && bad(v)) hot.Add(c); }
        Hot("fbkc", v => v <= -1.35); Hot("flkc", v => v <= -2.05); Hot("dam", v => v < 0.995); Hot("coolant", v => v >= 225); Hot("ethanolStatus", v => v >= 2);
        // Without a good reading the ECU keeps the last ethanol content. Shown faint, so it doesn't look like a live one.
        int kept = b.Get("ethanolStatus", last) is 0 or 2 ? b.Channels.Col("ethanol") : -1;
        foreach (var t in _all)
        {
            double v = b.Raw(t.Index, last);
            t.Value.Text = double.IsFinite(v) ? t.Text(v) : "–";
            t.Value.Foreground = Ui.B(hot.Contains(t.Index) ? "Bad" : t.Index == kept ? "Faint" : "Text");
            t.Box.BorderBrush = Ui.B(hot.Contains(t.Index) ? "Bad" : "Line");
            t.Peak.Text = t.Index == kept ? "not a live reading" : !double.IsFinite(t.Min) || t.P.Id == EthanolChannels.StatusId ? "" : $"{t.Text(t.Min)} to {t.Text(t.Max)}";
        }
        var traces = _all.Where(t => _traced.Contains(t.P.Id)).Select(t => new Trace(t.P.Name, t.Unit, r => b.Raw(t.Index, r), t.Text)).ToList();
        double end = b.TimeOf(last), from = Math.Max(b.TimeOf(0), end - Spans[Math.Max(0, _span.SelectedIndex)]);
        _chart.Show(traces, b.RowCount, b.TimeOf, from: from);
        DrawKnock(b);
    }

    private FrameworkElement KnockPanel()
    {
        var p = new DockPanel { Width = 286, Background = Ui.B("Panel") };
        var top = new StackPanel { Margin = new Thickness(14, 12, 14, 0) };
        DockPanel.SetDock(top, Dock.Top);
        top.Children.Add(Ui.Text("Knock", "Muted", 11.5, true).With(0, 0, 0, 7));
        var h = new StackPanel(); h.Children.Add(_knockText); h.Children.Add(_knockWhy); _knockHead.Child = h;
        top.Children.Add(_knockHead);
        var g = new Grid { Margin = new Thickness(0, 12, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
        void Cell(TextBlock t, int r, int c) { while (g.RowDefinitions.Count <= r) g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) }); Grid.SetRow(t, r); Grid.SetColumn(t, c); if (c > 0) t.TextAlignment = TextAlignment.Right; g.Children.Add(t); }
        Cell(Ui.Text("Now", "Faint", 11.5), 0, 1); Cell(Ui.Text("Worst", "Faint", 11.5), 0, 2);
        var names = new[] { "DAM", "Feedback knock", "Fine knock" };
        for (int i = 0; i < 3; i++)
        {
            Cell(i == 0 ? _damName : Ui.Text(names[i], "Muted"), i + 1, 0);
            _kNow[i] = Ui.Text("–"); _kWorst[i] = Ui.Text("–");
            _kNow[i].FontFamily = _kWorst[i].FontFamily = Ui.Mono;
            Cell(_kNow[i], i + 1, 1); Cell(_kWorst[i], i + 1, 2);
        }
        top.Children.Add(g);
        top.Children.Add(Ui.Text("Events", "Muted", 11.5, true).With(0, 4, 0, 4));
        p.Children.Add(top);
        p.Children.Add(_events.With(6, 0, 4, 8));
        return new Border { BorderBrush = Ui.B("Line"), BorderThickness = new Thickness(1, 0, 0, 0), Child = p };
    }

    private void DrawKnock(LiveBuffer b)
    {
        bool any = b.Has("fbkc") || b.Has("flkc") || b.Has("dam");
        var k = _knock;
        // A channel that isn't being read still says in the list what this car calls it.
        var dam = Log.Catalog.Any(p => Channels.SaysIam(p.Name)) ? "IAM" : b.DamWord;
        _damName.Text = dam;
        (string head, string why, string tone) = !any ? ("Not being logged", $"Add {dam}, feedback knock and fine knock under Channels to watch for knock.", "Warn")
            : k.Level == KnockLevel.Knock ? ("Knock", "The ECU is pulling timing now. Lift off and look at the log before the next pull.", "Bad")
            : k.Level == KnockLevel.Caution ? ("Watch it", $"A small correction, or {dam} is below 1.00.{(dam == "IAM" ? " It starts at 0.70 after a reset or a write." : "")}", "Warn")
            : k.EventCount > 0 ? ("Clear now", $"{k.EventCount} knock event{(k.EventCount == 1 ? "" : "s")} since the last reset.", "Warn")
            : ("Clear", "No knock since the last reset.", "Ok");
        _knockText.Text = head; _knockText.Foreground = Ui.B(tone); _knockWhy.Text = why; _knockHead.Background = Ui.B(tone + "Soft");
        void Set(int i, double? now, double? worst, string f, Func<double, bool> bad)
        {
            _kNow[i].Text = now?.ToString(f) ?? "–"; _kWorst[i].Text = worst?.ToString(f) ?? "–";
            _kNow[i].Foreground = Ui.B(now is double a && bad(a) ? "Bad" : "Text"); _kWorst[i].Foreground = Ui.B(worst is double w && bad(w) ? "Bad" : "Text");
        }
        Set(0, k.LatestDam, k.MinDam, "0.00", v => v < 0.995);
        Set(1, k.LatestFbkc, k.WorstFbkc, "0.0", v => v <= -1.35);
        Set(2, k.LatestFlkc, k.WorstFlkc, "0.0", v => v <= -2.05);
        int rev = k.Revision * 100_003 + _main.Alarms.Revision;
        if (_eventsShown == rev) return;
        _eventsShown = rev;
        _events.Items.Clear();
        // Knock is listed with where it happened; the other alarms say it themselves.
        var all = k.Events.Select(e => (e.TimeS, Head: e.Channel, Value: $"{e.Degrees:0.0}°", Where: $"{e.Rpm:0} rpm   {e.Load:0.00} g/rev"))
            .Concat(_main.Alarms.History.Where(a => a.Kind != AlarmKind.Knock).Select(a => (a.TimeS, Head: a.Text, Value: "", Where: "")));
        foreach (var e in all.OrderByDescending(e => e.TimeS).Take(200))
        {
            var row = new StackPanel { Margin = new Thickness(2) };
            var l = new DockPanel(); var deg = Ui.Text(e.Value, "Bad", bold: true); deg.FontFamily = Ui.Mono; DockPanel.SetDock(deg, Dock.Right); l.Children.Add(deg); l.Children.Add(Ui.Text(e.Head));
            row.Children.Add(l);
            row.Children.Add(Ui.Text($"{TimeSpan.FromSeconds(e.TimeS):m\\:ss}   {e.Where}", "Muted", 11.5));
            _events.Items.Add(new ListBoxItem { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Focusable = false });
        }
    }

    private void PickAlarms()
    {
        var w = new AlarmsWindow(Settings.Current.Alarms) { Owner = _main };
        if (w.ShowDialog() != true) return;
        Settings.Current.Alarms = w.Result;
        Settings.Current.Save();
    }

    private async Task PickChannels()
    {
        if (Log.Catalog.Count == 0) return;
        if (Log.Recording && !Ui.Ask(_main, "Stop recording?", "The log's channels can't change while it's being recorded. The log so far will be saved.", "Stop and choose")) return;
        Log.StopRecording();
        var auto = LogSession.Automatic(Log.Catalog).Select(p => p.Id).ToList();
        var w = new ChannelPickerWindow(Log.Catalog, LogSession.Selected(Log.Catalog).Select(p => p.Id), auto) { Owner = _main };
        if (w.ShowDialog() != true) return;
        Settings.Current.LogChannelIds = w.UseAutomatic ? new() : w.ChosenIds;
        if (Log.Catalog.Any(EthanolChannels.Is)) Settings.Current.NoEthanol = !w.UseAutomatic && !Log.Catalog.Any(p => EthanolChannels.Is(p) && w.ChosenIds.Contains(p.Id));
        Settings.Current.Save();
        await Log.RestartAsync();
    }
}
