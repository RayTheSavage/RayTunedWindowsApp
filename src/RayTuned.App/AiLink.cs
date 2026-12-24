using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// Joins the AI helper to the window: tells it what's open, answers the line an AI app asks on while it's turned on, and shows a notice
/// when a change comes in. Nothing goes into the tune from here; that takes the review window.
/// </summary>
public sealed class AiLink
{
    private readonly MainWindow _main;
    private readonly TextBlock _title = Ui.Text("", bold: true, size: 13.5), _text = Ui.Text("", "Muted", wrap: true);
    private AiPipe.Server? _server;
    private AiReviewWindow? _window;

    public AiHelper Helper { get; }
    /// <summary>The chat inside RayTuned, on the user's own Antigravity.</summary>
    public AiChat Chat { get; }
    /// <summary>The notice in the corner of the main window.</summary>
    public Border Notice { get; }
    /// <summary>Why it can't be used though it's turned on, or null.</summary>
    public string? Problem { get; private set; }
    public bool Running => _server != null;
    /// <summary>Raised on the window's thread when it's turned on or off or something was asked for or answered.</summary>
    public event Action? Changed;

    public AiLink(MainWindow main)
    {
        _main = main;
        Helper = new AiHelper(() => main.Dispatcher.Invoke(Look, DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(20)) ?? throw new TimeoutException());
        Helper.Changed += () => main.Dispatcher.BeginInvoke(Show);
        Helper.Asked += () => main.Dispatcher.BeginInvoke(() => Changed?.Invoke());
        var folder = Path.Combine(AppPaths.DataRoot, "ai-chat");
        Chat = new AiChat((args, _) => Agent != null ? Agent(args, folder) : AgentProcess.Find() is { } agy ? AgentProcess.Start(agy, args, folder, Exe) : null, folder, Exe, App.Version);

        var review = new Button { Content = "Review", Style = Ui.S("Primary"), MinWidth = 84 }; review.Click += (_, _) => Review();
        var skip = new Button { Content = "Skip", MinWidth = 70, ToolTip = "Leaves the tune as it is and tells the AI you skipped it" }; skip.Click += (_, _) => { if (Helper.Waiting is { } p) Helper.Skip(p); };
        var hide = new Button { Content = "\uE711", Style = Ui.S("IconBtn"), ToolTip = "Hide. It stays in the bar at the bottom.", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top }; hide.Click += (_, _) => Notice!.Show(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 11, 0, 0) };
        buttons.Children.Add(review); buttons.Children.Add(skip.With(6));
        var s = new StackPanel { Margin = new Thickness(16, 13, 16, 14) };
        s.Children.Add(_title.With(0, 0, 26, 4)); s.Children.Add(_text); s.Children.Add(buttons);
        var g = new Grid(); g.Children.Add(s); g.Children.Add(hide.With(0, 6, 6));
        Notice = new Border
        {
            Child = g, Width = 390, Background = Ui.B("Panel2"), BorderBrush = Ui.B("Accent"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 18, 18), Visibility = Visibility.Collapsed,
        };
    }

    private AiState Look()
    {
        var s = Settings.Current.Ai;
        var logs = new List<string>();
        if (_main.Tune.Session?.LogPath is { } on) logs.Add(on);
        logs.AddRange(_main.Logs.Opened);
        try { logs.AddRange(new DataLogger(DataLogger.DefaultDir).List()); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(_main.Tune.Session?.Doc.Copy(), logs.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToList(), _main.Tune.Session?.LogPath,
            s.Car with { }, s.NotesFile, _main.History, StockStore.Default, _main.Connection.Writing);
    }

    /// <summary>Starts answering, if it's turned on.</summary>
    public void Start()
    {
        Stop();
        if (Settings.Current.Ai.On)
            try { _server = new AiPipe.Server(AiPipe.NameFor(AppPaths.DataRoot), (client, tool, args) => Chat.Answer(Helper, client, tool, args)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Problem = "Another RayTuned window has the AI helper. Close that one, then turn this off and on again."; }
        if (!Running) Chat.Stop();
        Changed?.Invoke();
    }

    public void Stop() { _server?.Dispose(); _server = null; Problem = null; }

    /// <summary>The window is closing: ends the line and the program behind the chat.</summary>
    public void Close() { Stop(); Chat.Dispose(); }

    /// <summary>RayTuned.exe, which is also the connector and the guard.</summary>
    public static string Exe { get; set; } = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "RayTuned.exe");
    /// <summary>For the screen checks: what to start in place of Antigravity's program, with its arguments and its folder.</summary>
    public static Func<IReadOnlyList<string>, string, IAgentLink?>? Agent { get; set; }

    /// <summary>Puts the notice in step with what's waiting. The chat shows its own suggestions, so while it's open they need no notice.</summary>
    public void Tell() => Show();

    private void Show()
    {
        var p = Helper.Waiting;
        _main.StAi.Show(p != null);
        if (Notice.Show(p != null && !(_main.ChatOpen && p.FromChat)))
        {
            _title.Text = $"Your AI suggests a {AiLimits.Name(p!.Kind)} change";
            _text.Text = p.Summary.Length > 260 ? p.Summary[..257] + "…" : p.Summary;
        }
        if (_window is { } w && w.Proposal != p) w.Close();
        Changed?.Invoke();
    }

    /// <summary>Opens the review window on the change that's waiting.</summary>
    public void Review()
    {
        if (Helper.Waiting is not { } p || _window != null) return;
        if (_main.Tune.Session is not { } s) { Ui.Tell(_main, "No tune is open", "Open the tune this change was made for first."); return; }
        Notice.Show(false);
        _window = new AiReviewWindow(this, p, s.Doc) { Owner = _main };
        BeforeShow?.Invoke(_window);
        _window.ShowDialog();
        var done = _window.Applied;
        _window = null;
        if (done.Count == 0) return;
        _main.Go("tune");
        foreach (var t in done.Reverse()) _main.Tune.OpenTable(t);
    }

    /// <summary>For the screen checks: places the window before it appears.</summary>
    public static Action<AiReviewWindow>? BeforeShow { get; set; }
}

/// <summary>A change an AI put forward: every table before and after, why, and what it's based on. The user picks what goes in.</summary>
public sealed class AiReviewWindow : Window
{
    private readonly AiLink _link;
    private readonly TuneDocument _doc;
    private readonly List<(AiTableChange Change, CheckBox Box)> _boxes = new();
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
    private readonly TableGrid _cells = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly RadioButton _after = new() { Content = "After", IsChecked = true }, _before = new() { Content = "Before" }, _diff = new() { Content = "Change" };
    private readonly TextBlock _name = Ui.Text("", size: 15, bold: true), _reason = Ui.Text("", "Text", wrap: true), _problem = Ui.Text("", "Warn", wrap: true);
    private readonly Button _apply = new() { Style = Ui.S("Primary"), MinWidth = 120 };

    public AiProposal Proposal { get; }
    /// <summary>The tables that went into the tune.</summary>
    public IReadOnlyList<string> Applied { get; private set; } = Array.Empty<string>();

    public AiReviewWindow(AiLink link, AiProposal p, TuneDocument doc)
    {
        (_link, Proposal, _doc) = (link, p, doc);
        Title = "Review a change from your AI"; MinWidth = 820; MinHeight = 520;
        // Wide enough for a whole 16-column table, if the screen is.
        Width = Math.Clamp(1350, MinWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width - 40)); Height = Math.Clamp(910, MinHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 40));
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        Style = Ui.S("RtWindow");
        DarkTitle.Apply(this);

        var top = new StackPanel { Margin = new Thickness(22, 16, 22, 12) };
        var kind = AiLimits.Name(p.Kind);
        top.Children.Add(new TextBlock { Text = $"{char.ToUpperInvariant(kind[0])}{kind[1..]} change", Style = Ui.S("H2") }.With(0, 0, 0, 6));
        top.Children.Add(Ui.Text(p.Summary, wrap: true).With(0, 0, 0, 8));
        top.Children.Add(Ui.Text((p.Adds ? "This adds power. " : "This doesn't add power. ") + (p.Evidence.Count == 0 ? "" : "Based on " + string.Join("; ", p.Evidence.Select(l => $"{l.Name} ({l.Verdict.Title})")) + ". ") + "It's within RayTuned's limits, which can't tell whether it's right for your car.", "Muted", wrap: true));
        foreach (var w in p.Warnings) top.Children.Add(Ui.Text(w, "Warn", wrap: true).With(0, 6));
        var head = new ScrollViewer { Content = top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 250 };

        foreach (var c in p.Changes)
        {
            var box = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Put this table in the tune" };
            box.Click += (_, _) => Judge();
            var by = c.Cells.Select(x => x.New - x.Old).ToList();
            string units = doc.Table(c.Table)?.Codec.Units ?? "";
            string Num(double v) => v.ToString("+0.##;−0.##;0", System.Globalization.CultureInfo.InvariantCulture);
            var text = new StackPanel { Margin = new Thickness(9, 4, 0, 4), Width = 218 };
            var name = Ui.Text(c.Table, wrap: true); text.Children.Add(name);
            text.Children.Add(Ui.Text($"{c.Cells.Count} cell{(c.Cells.Count == 1 ? "" : "s")}, {(by.Max() - by.Min() < 0.005 ? Num(by[0]) : $"{Num(by.Min())} to {Num(by.Max())}")} {units}", "Faint", 11.5));
            var row = new StackPanel { Orientation = Orientation.Horizontal }; row.Children.Add(box); row.Children.Add(text);
            _list.Items.Add(new ListBoxItem { Content = row, Tag = c });
            _boxes.Add((c, box));
        }
        _list.SelectionChanged += (_, _) => { Draw(); if (_list.SelectedItem is ListBoxItem { Tag: AiTableChange { Cells: { Count: > 0 } x } c } && _doc.Table(c.Table) is { } t) _cells.Select(x[0].Index / t.Cols, x[0].Index % t.Cols, x[0].Index / t.Cols, x[0].Index % t.Cols); };

        var seg = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var r in new[] { _after, _before, _diff }) { r.Style = Ui.S("Seg"); r.Padding = new Thickness(11, 2, 11, 2); r.GroupName = "AiReview"; r.Checked += (_, _) => Draw(); seg.Children.Add(r); }
        var title = new DockPanel();
        var segBox = new Border { Background = Ui.B("Panel2"), BorderBrush = Ui.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(1), Height = 28, Child = seg, VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(segBox, Dock.Right); title.Children.Add(segBox); title.Children.Add(_name);
        var right = new DockPanel { Margin = new Thickness(16, 12, 12, 8) };
        DockPanel.SetDock(title, Dock.Top); right.Children.Add(title);
        _reason.With(0, 6, 0, 10); DockPanel.SetDock(_reason, Dock.Top); right.Children.Add(_reason);
        right.Children.Add(new ScrollViewer { Content = _cells, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });

        var skip = new Button { Content = "Skip it all", MinWidth = 90, ToolTip = "Leaves the tune as it is and tells the AI you skipped it" }; skip.Click += (_, _) => { _link.Helper.Skip(Proposal); Close(); };
        var later = new Button { Content = "Later", MinWidth = 80, IsCancel = true }; later.Click += (_, _) => Close();
        _apply.Click += (_, _) => Apply();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal }; buttons.Children.Add(skip); buttons.Children.Add(later.With(8)); buttons.Children.Add(_apply.With(8));
        var foot = new DockPanel { Margin = new Thickness(22, 12, 22, 14) };
        DockPanel.SetDock(buttons, Dock.Right); foot.Children.Add(buttons); foot.Children.Add(_problem.With(0, 0, 18));

        var root = new DockPanel();
        void Dock_(UIElement e, Dock d, Thickness line) { var b = new Border { Child = e, Background = Ui.B("Panel"), BorderBrush = Ui.B("Line"), BorderThickness = line }; DockPanel.SetDock(b, d); root.Children.Add(b); }
        Dock_(head, Dock.Top, new Thickness(0, 0, 0, 1));
        Dock_(foot, Dock.Bottom, new Thickness(0, 1, 0, 0));
        Dock_(new ScrollViewer { Content = _list, Width = 286, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Dock.Left, new Thickness(0, 0, 1, 0));
        root.Children.Add(right);
        Content = root;
        _list.SelectedIndex = 0;
        Judge();
    }

    private List<string> Chosen => _boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Change.Table).ToList();

    /// <summary>Ticks or unticks a table, as a click does.</summary>
    public void Pick(string table, bool on) { _boxes.First(b => b.Change.Table == table).Box.IsChecked = on; Judge(); }

    /// <summary>What's ticked is checked by itself: a cut that makes room for a raise can't be left out.</summary>
    private void Judge()
    {
        var use = Chosen;
        _apply.Content = use.Count == _boxes.Count ? "Put it in the tune" : $"Put {use.Count} of {_boxes.Count} in";
        var r = use.Count == 0 ? null : _link.Helper.Check(Proposal, _doc, use);
        _apply.IsEnabled = r?.Ok == true;
        _problem.Text = r == null ? "Tick the tables you want." : r.Ok ? "Nothing is written to the car. One undo takes it all back out." : string.Join("\n", r.Problems.Take(3));
        _problem.Foreground = Ui.B(r?.Ok == false ? "Warn" : "Muted");
    }

    private void Draw()
    {
        if (_list.SelectedItem is not ListBoxItem { Tag: AiTableChange c }) return;
        _name.Text = c.Table;
        _reason.Text = c.Reason;
        if (_doc.Table(c.Table) is not { } t) return;
        var before = _doc.Values(t);
        var after = (double[])before.Clone();
        var changed = new bool[before.Length];
        foreach (var x in c.Cells.Where(x => x.Index < after.Length)) { after[x.Index] = x.New; changed[x.Index] = true; }
        string[] xl = t.X?.Labels(_doc.Work) ?? new[] { t.Codec.Units.Length > 0 ? t.Codec.Units : "Value" };
        string[] yl = t.Y?.Labels(_doc.Work) ?? Enumerable.Range(1, t.Rows).Select(i => t.Rows == 1 ? "" : i.ToString()).ToArray();
        _cells.Show(new GridModel(t, after, before, changed, xl, yl, TableEditor.AxisName(t.X), TableEditor.AxisName(t.Y), "Before", _before.IsChecked == true ? GridView.Reference : _diff.IsChecked == true ? GridView.Difference : GridView.Tune, true));
    }

    /// <summary>Shows the change itself instead of the new values.</summary>
    public void ShowChange() => _diff.IsChecked = true;

    public void Apply()
    {
        var use = Chosen;
        try { _link.Helper.Apply(Proposal, _doc, use); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { _problem.Say(e.Message, "Warn"); return; }
        Applied = use;
        Close();
    }
}
