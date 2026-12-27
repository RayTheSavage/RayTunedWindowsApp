using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>A category or a table in the tree.</summary>
public sealed class TreeNode : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public TableDef? Def { get; init; }
    public string Path { get; init; } = "";
    public string Info { get; init; } = "";
    public List<TreeNode> Children { get; } = new();
    public Action<TreeNode>? Expanded { get; init; }
    private bool _open, _changed;
    public bool IsExpanded { get => _open; set { if (_open == value) return; _open = value; Raise(nameof(IsExpanded)); Expanded?.Invoke(this); } }
    public bool Changed { get => _changed; set { if (_changed == value) return; _changed = value; Raise(nameof(ChangedVisibility)); Raise(nameof(Weight)); } }
    public Visibility ChangedVisibility => _changed ? Visibility.Visible : Visibility.Collapsed;
    public FontWeight Weight => _changed ? FontWeights.SemiBold : FontWeights.Normal;
    public string Star { get; init; } = "";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string p) => PropertyChanged?.Invoke(this, new(p));
    public override string ToString() => Name;
}

/// <summary>The tuning workspace: the table tree, the open tables in tabs, and the inspector.</summary>
public partial class TuneView : UserControl
{
    private readonly MainWindow _main;
    public TuneSession? Session { get; private set; }
    private TuneDocument? Doc => Session?.Doc;

    private sealed record OpenTab(string Key, FrameworkElement View, Border Head, TextBlock Title);
    private readonly List<OpenTab> _tabs = new();
    private readonly Dictionary<string, Window> _windows = new();
    private OpenTab? _active;
    private readonly HashSet<string> _openPaths = new();
    private HashSet<string> _changed = new();
    private List<TreeNode> _leaves = new();
    private bool _building;
    private readonly DispatcherTimer _afterEdit = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(120) };

    public static readonly string[] Levels = { "Beginner", "Intermediate", "Advanced", "Expert", "Debug" };
    public int ChangedCount => _changed.Count;
    public event Action? DocStateChanged;

    public TuneView(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        TreeCol.Width = new GridLength(Math.Clamp(Settings.Current.TreeWidth, 220, 520));
        ShowInspector(Settings.Current.ShowInspector);
        SizeChanged += (_, _) => { if (Room != _room) ShowInspector(Settings.Current.ShowInspector); };
        foreach (var l in Levels) CmbLevel.Items.Add(l == "Beginner" ? "Beginner tables" : l == "Debug" ? "All tables" : $"Up to {l}");
        CmbLevel.SelectedIndex = Math.Clamp(Settings.Current.TableLevel, 1, 5) - 1;
        _afterEdit.Tick += (_, _) => { _afterEdit.Stop(); RefreshChanged(); };
        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); BuildTree(); };
        _main.Connection.Changed += () => { if (Doc == null) ShowEmpty(); else RenderInspector(); };
        _main.Log.Changed += RenderInspector;
        ShowEmpty();
    }

    public void SaveLayout()
    {
        Settings.Current.TreeWidth = TreeCol.ActualWidth;
        if (InspCol.ActualWidth > 100) Settings.Current.InspectorWidth = InspCol.ActualWidth;
    }

    /// <summary>Whether the table still has room with the details beside it. With the chat open in a small window it doesn't, and the details give way.</summary>
    private bool Room => !IsLoaded || ActualWidth >= TreeCol.ActualWidth + 360 + 240 + 8;
    private bool _room = true;

    public void ShowInspector(bool on)
    {
        Settings.Current.ShowInspector = on;
        if (InspCol.ActualWidth > 100) Settings.Current.InspectorWidth = InspCol.ActualWidth;
        on &= _room = Room;
        InspScroll.Show(on); InspSplit.Show(on);
        SplitCol.Width = new GridLength(on ? 4 : 0);
        InspCol.Width = on ? new GridLength(Math.Clamp(Settings.Current.InspectorWidth, 240, 460)) : new GridLength(0);
        RenderInspector();
    }

    // ------------------------------------------------------------ opening a tune

    public void Open(TuneSession session)
    {
        CloseAll();
        Session = session;
        _shown = session.Doc.Definition;
        session.Doc.Changed += () => { if (!ReferenceEquals(_shown, session.Doc.Definition)) TablesChanged(); _preview = null; _afterEdit.Stop(); _afterEdit.Start(); DocStateChanged?.Invoke(); };
        session.ReferenceChanged += RenderInspector;
        session.DataChanged += RenderInspector;
        _openPaths.Clear();
        _changed = new(session.Doc.ChangedTables());
        Search.Text = "";
        TglChanged.IsChecked = TglStar.IsChecked = false;
        BuildTree();
        RenderRomDetails();
        ShowEmpty();
        RenderInspector();
        DocStateChanged?.Invoke();
    }

    private ResolvedDefinition? _shown;

    /// <summary>Map switching, launch control or rolling launch was turned on or off, or that was undone: its tables come and go with it.</summary>
    private void TablesChanged()
    {
        if (Doc == null) return;
        // They all have a table called Launch RPM, in different places, so the name alone doesn't make it the same table.
        var before = (_shown?.Tables ?? new()).ToHashSet(ReferenceEqualityComparer.Instance);
        _shown = Doc.Definition;
        var have = Doc.Definition.Tables.Where(before.Contains).Select(t => t.Name).ToHashSet();
        foreach (var t in _tabs.Where(t => t.Key != CompareKey && !have.Contains(t.Key)).ToList()) Close(t);
        foreach (var (n, w) in _windows.Where(k => !have.Contains(k.Key)).ToList()) w.Close();
        _changed = new(Doc.ChangedTables());
        BuildTree();
        ShowEmpty();
    }

    /// <summary>Opens the map switching dialog, and its first table once it's been turned on.</summary>
    public void OpenMapSwitching()
    {
        if (Doc?.MapSwitching == null) return;
        var w = new MapSwitchingWindow(Doc) { Owner = _main };
        w.ShowDialog();
        if (w.TurnedOn) ShowAdded();
    }

    /// <summary>The same for launch control on its own.</summary>
    public void OpenLaunchControl()
    {
        if (Doc?.Launch == null) return;
        var w = new LaunchControlWindow(Doc) { Owner = _main };
        w.ShowDialog();
        if (w.TurnedOn) ShowAdded();
    }

    /// <summary>And for rolling launch.</summary>
    public void OpenRollingLaunch()
    {
        if (Doc?.Rolling == null) return;
        var w = new RollingLaunchWindow(Doc) { Owner = _main };
        w.ShowDialog();
        if (w.TurnedOn) ShowAdded();
    }

    /// <summary>Where a car without a turbo has the most to gain from ethanol.</summary>
    private const string EthanolFirst = "Base Timing";

    /// <summary>And for flex fuel, which goes to the ethanol map's boost targets once it's on, or its timing without a turbo.</summary>
    public void OpenFlexFuel()
    {
        if (Doc?.MapSwitching is not { } m) return;
        var w = new FlexFuelWindow(Doc) { Owner = _main };
        w.ShowDialog();
        if (!w.TurnedOn) return;
        _openPaths.Add("/" + MapSwitching.FlexFolder);
        BuildTree();
        OpenTable(Doc.NameIn(m.Turbo ? "Target Boost" : EthanolFirst, m.Maps));
    }

    public void OpenBoostByGear()
    {
        if (Doc?.GearLimits is not { } t) return;
        if (new BoostByGearWindow(Doc) { Owner = _main }.ShowDialog() == true) OpenTable(t.Name);
    }

    public void OpenPops()
    {
        if (Doc?.Pops != null) new PopsAndBangsWindow(Doc) { Owner = _main }.ShowDialog();
    }

    /// <summary>The DAM warning light. If the tune doesn't start DAM at 1.00, the table where that's set is what the user needs next.</summary>
    public void OpenDamLight()
    {
        if (Doc?.Light == null) return;
        var w = new DamLightWindow(Doc) { Owner = _main };
        w.ShowDialog();
        if (w.ToStart || (w.TurnedOn && DamLight.StartIn(Doc) < 1)) OpenTable(DamLight.StartTableIn(Doc));
    }

    /// <summary>Opens the folder with the launch settings, and the launch rpm. A car with a CVT or an automatic has none, so there it's map 2's boost targets, or its timing without a turbo.</summary>
    public void ShowAdded()
    {
        if (Doc?.Added is not { } added) return;
        _openPaths.Add("/" + added.Folder);
        BuildTree();
        OpenTable(added is MapSwitching { Automatic: true } ? Doc.NameIn(added.Turbo ? "Target Boost" : "Base Timing", 2) : LaunchControl.FirstTable);
    }

    public void Close() { CloseAll(); Session = null; _changed = new(); _leaves = new(); _roots = new(); BuildTree(); ShowEmpty(); RenderInspector(); }

    private void CloseAll()
    {
        foreach (var w in _windows.Values.ToList()) w.Close();
        _windows.Clear();
        _tabs.Clear();
        Tabs.Children.Clear();
        Host.Children.Clear();
        _active = null;
    }

    // ------------------------------------------------------------ the tree

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || Doc == null) return;
        if (ReferenceEquals(sender, CmbLevel)) Settings.Current.TableLevel = CmbLevel.SelectedIndex + 1;
        if (ReferenceEquals(sender, Search)) { _searchDelay.Stop(); _searchDelay.Start(); } else BuildTree();
    }

    private string SizeOf(TableDef t)
    {
        if (Doc!.IsSwitch(t)) return "switch";
        int x = t.SizeX ?? 0, y = t.SizeY ?? 0;
        if (t.Type == "3D" && x > 0 && y > 0) return $"{y}×{x}";
        int n = Math.Max(t.Elements ?? 0, Math.Max(x, y));
        return n > 1 ? $"{n}" : "";
    }

    private void BuildTree()
    {
        if (Doc == null) { Tree.ItemsSource = null; TreeFoot.Text = ""; return; }
        var words = Search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool searching = words.Length > 0, onlyChanged = TglChanged.IsChecked == true, onlyStar = TglStar.IsChecked == true;
        int level = CmbLevel.SelectedIndex + 1;
        var stars = Settings.Current.Starred.ToHashSet();
        // Searching, favorites and changes look through every level, so nothing seems to be missing.
        bool any = searching || onlyChanged || onlyStar;
        var defs = Doc.Definition.Tables.GroupBy(t => t.Name).Select(g => g.First()).ToList();
        var pick = defs.Where(t => (any || (t.Level ?? 1) <= level)
            && (!onlyChanged || _changed.Contains(t.Name)) && (!onlyStar || stars.Contains(t.Name))
            && words.All(w => t.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || (t.Category ?? "").Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();

        _building = true;
        var roots = new List<TreeNode>();
        _leaves = new();
        TreeNode Folder(List<TreeNode> into, string name, string path)
        {
            var n = into.FirstOrDefault(x => x.Def == null && x.Name == name);
            if (n != null) return n;
            n = new TreeNode { Name = name, Path = path, Expanded = x => { if (_building || any) return; if (x.IsExpanded) _openPaths.Add(x.Path); else _openPaths.Remove(x.Path); } };
            n.IsExpanded = any ? pick.Count <= 150 : _openPaths.Contains(path);
            into.Add(n);
            return n;
        }
        // The definition's own folders and order, so new definitions sort themselves. What map switching, launch control or rolling launch adds comes first, where it's seen.
        foreach (var t in Doc.Added != null ? pick.OrderBy(t => !AddedCode.Adds(t)) : pick.AsEnumerable())
        {
            var parts = (string.IsNullOrWhiteSpace(t.Category) ? "Other" : t.Category!).Split("//", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var into = roots;
            string path = "";
            foreach (var p in parts) { path += "/" + p; into = Folder(into, p, path).Children; }
            var leaf = new TreeNode { Name = t.Name, Def = t, Info = SizeOf(t), Star = stars.Contains(t.Name) ? "\uE735" : "", Changed = _changed.Contains(t.Name) };
            into.Add(leaf);
            _leaves.Add(leaf);
        }
        _roots = roots;
        MarkFolders();
        Tree.ItemsSource = roots;
        _building = false;
        TreeEmpty.Show(pick.Count == 0);
        TreeEmpty.Text = onlyChanged && !searching ? "Nothing is changed from stock yet." : onlyStar && !searching ? "No favorites yet. Use the star on a table to add it." : "No tables match.";
        TreeFoot.Text = any ? $"{pick.Count:N0} of {defs.Count:N0} tables" : $"{pick.Count:N0} of {defs.Count:N0} tables at this level";
    }

    private List<TreeNode> _roots = new();

    private void MarkFolders()
    {
        static bool Walk(TreeNode n) { if (n.Def != null) return n.Changed; bool c = false; foreach (var k in n.Children) c |= Walk(k); n.Changed = c; return c; }
        foreach (var r in _roots) Walk(r);
    }

    private void RefreshChanged()
    {
        if (Doc == null) return;
        _changed = new(Doc.ChangedTables());
        if (TglChanged.IsChecked == true) BuildTree();
        else { foreach (var l in _leaves) l.Changed = _changed.Contains(l.Name); MarkFolders(); }
        foreach (var t in _tabs) StyleTab(t);
        RenderRomDetails();
        DocStateChanged?.Invoke();
    }

    public void FocusSearch() { Search.Focus(); Search.SelectAll(); }

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _searchDelay.IsEnabled) { _searchDelay.Stop(); BuildTree(); }
        if (e.Key == Key.Enter && _leaves.Count > 0) { OpenTable(_leaves[0].Name); e.Handled = true; }
        else if (e.Key == Key.Escape) { Search.Text = ""; e.Handled = true; }
        else if (e.Key == Key.Down) { Tree.Focus(); e.Handled = true; }
    }

    // One click opens a table (folders just toggle); arrow keys move without opening, Enter opens.
    private bool _byKey;
    private void Tree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End) { _byKey = true; Dispatcher.BeginInvoke(() => _byKey = false, DispatcherPriority.Input); }
        if (e.Key == Key.Enter && Tree.SelectedItem is TreeNode { Def: not null } n) { OpenTable(n.Name); e.Handled = true; }
    }

    private void Tree_Selected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_byKey || _building || e.NewValue is not TreeNode n || Mouse.LeftButton != MouseButtonState.Pressed) return;
        // Clicking the arrow only opens the folder; clicking its name does too.
        if (n.Def != null) Dispatcher.BeginInvoke(() => OpenTable(n.Name, preview: true), DispatcherPriority.Background);
        else if (e.OldValue != e.NewValue && Mouse.DirectlyOver is TextBlock) n.IsExpanded = !n.IsExpanded;
    }

    private void Tree_DoubleClick(object sender, MouseButtonEventArgs e) { if (Tree.SelectedItem is TreeNode { Def: not null } n) { OpenTable(n.Name); e.Handled = true; } }

    // ------------------------------------------------------------ tabs and windows

    private string? _preview;   // the one tab a single click reuses, so browsing doesn't pile up tabs. An edited table keeps its tab.

    public TableEditor? OpenTable(string name, bool preview = false)
    {
        if (Session == null || Doc!.Definition.Tables.All(t => t.Name != name)) return null;
        if (_windows.TryGetValue(name, out var w)) { w.Activate(); return w.Content as TableEditor; }
        var open = _tabs.FirstOrDefault(t => t.Key == name);
        if (open == null)
        {
            if (preview && _preview != null && _tabs.FirstOrDefault(t => t.Key == _preview) is { } old) Close(old, false);
            var ed = NewEditor(name);
            open = AddTab(name, name, ed);
            _preview = preview ? name : _preview == name ? null : _preview;
        }
        else if (!preview && _preview == name) _preview = null;
        Activate(open);
        return open.View as TableEditor;
    }

    private TableEditor NewEditor(string name)
    {
        var ed = new TableEditor(Session!, name);
        ed.InfoChanged += () => { if (ReferenceEquals(ed, Active)) RenderInspector(); };
        ed.PopOut += Pop;
        ed.FavoritesChanged += BuildTree;
        return ed;
    }

    private OpenTab AddTab(string key, string title, FrameworkElement view)
    {
        var text = Ui.Text(title, "Muted").With(12, 0, 4);
        text.MaxWidth = 210;
        var x = new Button { Style = Ui.S("Ghost"), FontFamily = Ui.Icons, Content = "\uE711", FontSize = 9, Padding = new Thickness(5), Margin = new Thickness(0, 0, 5, 0), ToolTip = "Close (Ctrl+W)", Focusable = false };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(text);
        row.Children.Add(x);
        var head = new Border { Child = row, BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Ui.B("Line"), Background = Ui.B("Panel"), ToolTip = title };
        var tab = new OpenTab(key, view, head, text);
        x.Click += (_, _) => Close(tab);
        head.MouseLeftButtonDown += (_, _) => Activate(tab);
        head.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) Close(tab); };
        _tabs.Add(tab);
        Tabs.Children.Add(head);
        view.Visibility = Visibility.Collapsed;
        Host.Children.Add(view);
        return tab;
    }

    public TableEditor? Active => _active?.View as TableEditor;

    private void Activate(OpenTab? tab)
    {
        _active = tab;
        if (tab != null && _empty != null) { Host.Children.Remove(_empty); _empty = null; }
        foreach (var t in _tabs) { t.View.Show(t == tab); StyleTab(t); }
        tab?.Head.BringIntoView();
        if (tab == null) ShowEmpty();
        else if (tab.View is TableEditor e) Dispatcher.BeginInvoke(e.FocusGrid, DispatcherPriority.Input);
        RenderInspector();
    }

    private void StyleTab(OpenTab t)
    {
        bool on = t == _active;
        t.Head.Background = Ui.B(on ? "Bg" : "Panel");
        t.Title.Foreground = Ui.B(on ? "Text" : "Muted");
        t.Title.FontWeight = _changed.Contains(t.Key) ? FontWeights.SemiBold : FontWeights.Normal;
        t.Title.Text = (_changed.Contains(t.Key) ? "● " : "") + (t.Key == CompareKey ? "Compare" : t.Key);
        t.Head.BorderThickness = on ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 1, 0);
        t.Head.BorderBrush = Ui.B(on ? "Accent" : "Line");
    }

    private void Close(OpenTab t, bool activate = true)
    {
        int i = _tabs.IndexOf(t);
        if (i < 0) return;
        _tabs.RemoveAt(i);
        Tabs.Children.Remove(t.Head);
        Host.Children.Remove(t.View);
        if (_preview == t.Key) _preview = null;
        if (t.Key == CompareKey) Session?.SetCompare(null);
        if (_active == t) { _active = null; if (activate) Activate(_tabs.Count > 0 ? _tabs[Math.Min(i, _tabs.Count - 1)] : null); }
    }

    public void CloseActive() { if (_active != null) Close(_active); }
    public void Cycle(int by) { if (_tabs.Count > 0) Activate(_tabs[((_active == null ? 0 : _tabs.IndexOf(_active)) + by + _tabs.Count) % _tabs.Count]); }
    private void Tabs_Wheel(object sender, MouseWheelEventArgs e) { TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - e.Delta); e.Handled = true; }

    /// <summary>Moves a table between a tab and its own window.</summary>
    private void Pop(TableEditor ed)
    {
        var name = ed.TableName;
        if (_windows.TryGetValue(name, out var w)) { w.Close(); OpenTable(name); return; }
        if (_tabs.FirstOrDefault(t => t.View == ed) is { } tab) Close(tab);
        ed.Detached = true;
        var win = new Window { Title = name + " - RayTuned", Width = 900, Height = 640, MinWidth = 560, MinHeight = 320, Style = Ui.S("RtWindow"), Icon = _main.Icon, Content = ed, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = _main.Left + 60 + 30 * _windows.Count, Top = _main.Top + 80 + 30 * _windows.Count };
        DarkTitle.Apply(win);
        win.PreviewKeyDown += (_, e) => { if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control) { win.Close(); e.Handled = true; } else _main.HandleKey(e); };
        win.Closed += (_, _) => _windows.Remove(name);
        _windows[name] = win;
        win.Show();
    }

    public void CloseWindows() { foreach (var w in _windows.Values.ToList()) w.Close(); }

    // ------------------------------------------------------------ compare

    private const string CompareKey = "\0compare";

    public void OpenCompare(TuneDocument other)
    {
        if (Session == null) return;
        if (_tabs.FirstOrDefault(t => t.Key == CompareKey) is { } old) Close(old, false);
        Session.SetCompare(other);
        var v = new ComparePanel(Session, n => { if (OpenTable(n) == null) { if (DamLight.Is(n)) OpenDamLight(); else if (n == PopsAndBangs.Name) OpenPops(); else if (n == Doc?.Launch?.Name) OpenLaunchControl(); else if (n == Doc?.Rolling?.Name) OpenRollingLaunch(); else OpenMapSwitching(); } });
        Activate(AddTab(CompareKey, "Compare with " + Path.GetFileName(other.FilePath), v));
    }

    // ------------------------------------------------------------ nothing open

    public void RefreshEmpty() => ShowEmpty();

    private FrameworkElement? _empty;

    private void ShowEmpty()
    {
        if (_active != null) return;
        if (_empty != null) Host.Children.Remove(_empty);
        TabStrip.Show(_tabs.Count > 0 || Doc != null);
        var p = new StackPanel { Width = 470, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        _empty = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Host.Children.Add(_empty);
        Button Link(string text, string sub, Action act)
        {
            var s = new StackPanel();
            s.Children.Add(Ui.Text(text));
            if (sub.Length > 0) s.Children.Add(Ui.Text(sub, "Faint", 11.5));
            var b = new Button { Style = Ui.S("Ghost"), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 5, 10, 5), Content = s };
            b.Click += (_, _) => act();
            return b;
        }
        if (Doc == null)
        {
            RomDetails.Children.Clear();
            RomBox.Show(false);
            TreeEmpty.Show(true);
            TreeEmpty.Text = "Open a ROM to see its tables.";
            p.Children.Add(Ui.Text("No ROM open", size: 20, bold: true).With(0, 0, 0, 4));
            p.Children.Add(Ui.Text("Open a file, or read the ROM from your car. You can also drop a file here.", "Muted", wrap: true).With(0, 0, 0, 14));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 22) };
            var open = new Button { Content = "Open ROM…", Style = Ui.S("Primary"), Padding = new Thickness(16, 7, 16, 7) }; open.Click += (_, _) => _main.PickRom();
            var read = new Button { Content = "Read from car", Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(8, 0, 0, 0) }; read.Click += (_, _) => _main.Go("flash");
            row.Children.Add(open); row.Children.Add(read);
            p.Children.Add(row);
            if (!_main.HasDefinitions)
            {
                var b = new Button { Content = "Download definitions", Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left }; b.Click += (_, _) => { _main.Go("options"); _main.Options.UpdateDefinitions(); };
                var s = new StackPanel();
                s.Children.Add(Ui.Text("Table definitions are needed first", bold: true));
                s.Children.Add(Ui.Text("They tell RayTuned where each table is in a ROM. The open set by Jengacat covers the turbo and non-turbo Subarus from about 2011 on, and the FR-S, 86 and GR86. It's one download.", "Muted", wrap: true).With(0, 4));
                s.Children.Add(b);
                p.Children.Add(new Border { Style = Ui.S("CardBox"), Child = s });
            }
            var recent = Settings.Current.RecentFiles.Where(File.Exists).Take(6).ToList();
            if (recent.Count > 0)
            {
                p.Children.Add(Ui.Text("Recent", "Muted", 11.5, true).With(0, 0, 0, 4));
                foreach (var f in recent) p.Children.Add(Link(Path.GetFileName(f), Path.GetDirectoryName(f) ?? "", () => _main.OpenRom(f)).With(-10));
            }
        }
        else
        {
            RomBox.Show(true);
            p.Children.Add(Ui.Text("Pick a table to start", size: 20, bold: true).With(0, 0, 0, 4));
            p.Children.Add(Ui.Text("Click one in the list, or search by name with Ctrl+F.", "Muted", wrap: true).With(0, 0, 0, 16));
            var have = Doc.Definition.Tables.Select(t => t.Name).ToHashSet();
            void List(string title, IEnumerable<string> names)
            {
                var l = names.Where(have.Contains).Take(8).ToList();
                if (l.Count == 0) return;
                p.Children.Add(Ui.Text(title, "Muted", 11.5, true).With(0, 6, 0, 4));
                foreach (var n in l) { var b = Link(n, "", () => OpenTable(n)).With(-10); p.Children.Add(b); }
            }
            List("Changed in this tune", _changed.OrderBy(x => x));
            List("Main tables", TuningEssentials.Starters(Doc.Definition.Tables));
        }
    }

    // ------------------------------------------------------------ ROM details

    public (string Label, string Tone, string Why) StatusText()
    {
        var st = Doc!.Status;
        if (!Doc.CanEdit)
        {
            string why = Doc.Definition.IsForTunerRom ? "This definition is for a ROM changed by another tuner, so on a factory-layout ROM its tables point at the wrong places." : st.Reason ?? (st.Kind == RomKind.RayTune ? "The factory ROM can't be rebuilt from this file." : "This kind of ROM can't be edited.");
            return ("View only", "Bad", why);
        }
        return st.Kind switch
        {
            RomKind.Stock when _changed.Count > 0 || Doc.Added != null || Doc.Damaged != null || Doc.LightState != FeatureState.Off || (Doc.Pops != null && Doc.PopsNow != PopsLevel.Off) => ("Tune", "Accent", $"Based on the factory {st.Stock!.RomId}."),
            RomKind.Stock => ("Factory ROM", "Ok", $"Matches the factory {st.Stock!.RomId}."),
            RomKind.RayTune => ("Tune", "Accent", $"Built on factory {st.Block!.BaseRomId}."),
            RomKind.Tuned => ("Tune", "Accent", $"A tune of factory {st.Stock!.RomId}, compared with the factory copy on this PC."),
            _ => ("Unlisted ROM", "Warn", "The checksums are right, but this isn't on the factory list and there's no factory copy of it here. \"Stock\" means this file as you opened it."),
        };
    }

    private void RenderRomDetails()
    {
        RomDetails.Children.Clear();
        if (Doc == null) return;
        var st = Doc.Status;
        var (label, tone, why) = StatusText();
        var cal = st.CalId ?? Doc.Definition.RomId.XmlId;
        void Add(string n, string v, string c = "Text", string? tip = null) { var r = Ui.Row(n, v, c, 82); if (tip != null) r.ToolTip = tip; RomDetails.Children.Add(r); }
        var car = Doc.Definition.RomId.CarText;
        Add("Car", car.Length > 0 ? car : st.Layout?.Car ?? "Unknown");
        Add("Calibration", cal);
        Add("ECU", st.Layout?.Name ?? "Unknown");
        Add("Type", label, tone, why);
        Add("Checksum", st.Kind switch { RomKind.Damaged => "Doesn't match", RomKind.Partial => "Can't be checked", RomKind.Unsupported => "Unknown", _ => Doc.HasUnsavedEdits ? "Fixed when you save" : "Valid" }, st.Kind is RomKind.Damaged ? "Bad" : st.Kind is RomKind.Partial or RomKind.Unsupported ? "Warn" : "Text");
        Add("Changed", _changed.Count == 0 ? "Nothing" : $"{_changed.Count} table{(_changed.Count == 1 ? "" : "s")}", _changed.Count > 0 ? "Warn" : "Text");
        Add("Definition", Path.GetFileName(Doc.Definition.SourceFile ?? "") is { Length: > 0 } f ? f : Doc.Definition.RomId.XmlId);
        if (label == "View only" || label == "Unlisted ROM") RomDetails.Children.Add(Ui.Text(why, label == "View only" ? "Warn" : "Muted", 11.5, wrap: true).With(0, 5));
        if (Doc.Definition.MissingIncludes.Count > 0) RomDetails.Children.Add(Ui.Text("Missing base definition: " + string.Join(", ", Doc.Definition.MissingIncludes) + ". Some tables won't open.", "Warn", 11.5, wrap: true).With(0, 5));

        RomDetails.Children.Add(Ui.Text("ROM features", "Muted", 11.5, true).With(0, 9, 0, 2));
        var feats = RomFeatures.ForRom(null, cal);
        if (Doc.Launch is { } launch)
            RomDetails.Children.Add(Doc.MapsOn ? AddedRow(launch.Name, "With maps", "Accent", "Manage…", "Map switching has launch control of its own", OpenMapSwitching)
                : Doc.RollingOn ? AddedRow(launch.Name, "With rolling", "Accent", "Manage…", "Rolling launch has launch control of its own", OpenRollingLaunch)
                : AddedRow(Doc, launch, "Holds an rpm you pick for a launch", OpenLaunchControl));
        if (Doc.Rolling is { } rolling)
            RomDetails.Children.Add(Doc.MapsOn ? AddedRow(rolling.Name, Doc.RollingWorks ? "With maps" : "Off", Doc.RollingWorks ? "Accent" : "Text", "Manage…", "Map switching has rolling launch of its own", OpenMapSwitching) : AddedRow(Doc, rolling, "Holds the engine in gear and builds boost while you hold cruise Cancel", OpenRollingLaunch));
        if (Doc.MapSwitching is { } maps) RomDetails.Children.Add(AddedRow(Doc, maps, maps.Automatic ? $"{maps.Maps} maps in the ECU, picked with cruise Cancel" : $"Map switching, launch control{(maps.CanRoll ? ", rolling launch" : "")} and flat-foot shift", OpenMapSwitching));
        if (Doc.MapSwitching?.CanHaveFlex == true)
            RomDetails.Children.Add(AddedRow("Flex fuel", Doc.FlexOn ? "On" : "Off", Doc.FlexOn ? "Accent" : "Text", Doc.FlexOn ? "Manage…" : "Set up…", "Fuel and an ethanol map that follow an ethanol sensor", OpenFlexFuel));
        if (Doc.GearLimits is { } gears)
        {
            bool on = _changed.Contains(gears.Name);
            RomDetails.Children.Add(AddedRow(GearTorque.Name, on ? "On" : "Off", on ? "Accent" : "Text", on ? "Manage…" : "Set up…", "Less boost in the gears you pick, with a table the ECU already has", OpenBoostByGear));
        }
        if (Doc.Pops != null)
        {
            var now = Doc.PopsNow;
            RomDetails.Children.Add(AddedRow(PopsAndBangs.Name, now?.ToString() ?? "Custom", Doc.PopsOn ? "Accent" : "Text", Doc.PopsOn ? "Manage…" : "Set up…", "Pops from the exhaust when you lift off the gas, from mild to extreme", OpenPops));
        }
        if (Doc.Light != null)
            RomDetails.Children.Add(AddedRow(Doc.LightState, Doc.Light!.Name, $"Flashes the check engine light while {Doc.DamWord} is under 1.00", OpenDamLight));
        if (Doc.Launch == null && Doc.Rolling == null && Doc.MapSwitching == null && Doc.Light == null && Doc.Pops == null && Doc.GearLimits == null && feats.Count == 0)
        {
            var none = Ui.Text("None available for this ROM", "Faint");
            none.ToolTip = $"Map switching, launch control and rolling launch have to be worked out for each calibration. So far that's {string.Join(", ", MapSwitching.All.SelectMany(m => m.CalIds).Union(LaunchControl.All.SelectMany(l => l.CalIds)).Union(RollingLaunch.All.SelectMany(l => l.CalIds)).OrderBy(id => id, StringComparer.Ordinal))}.";
            RomDetails.Children.Add(none);
        }
        foreach (var x in feats) { var r = Ui.Row(x.Name, x.IsEnabled(Doc.Work) switch { true => "On", false => "Off", _ => "Unknown" }, "Text", 180); r.ToolTip = x.Description; RomDetails.Children.Add(r); }
    }

    private static DockPanel AddedRow(TuneDocument doc, AddedCode code, string tip, Action open) => AddedRow(doc.StateOf(code), code.Name, tip, open);

    private static DockPanel AddedRow(FeatureState state, string name, string tip, Action open)
    {
        var (text, tone) = state switch { FeatureState.On => ("On", "Accent"), FeatureState.Damaged => ("Damaged", "Bad"), _ => ("Off", "Text") };
        return AddedRow(name, text, tone, state == FeatureState.On ? "Manage…" : "Set up…", tip, open);
    }

    private static DockPanel AddedRow(string name, string text, string tone, string button, string tip, Action act)
    {
        var open = new Button { Content = button, Tag = name, Padding = new Thickness(8, 2, 8, 2), ToolTip = tip };
        open.Click += (_, _) => act();
        DockPanel.SetDock(open, Dock.Right);
        var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
        row.Children.Add(open);
        row.Children.Add(Ui.Row(name, text, tone, 118));
        return row;
    }

    // ------------------------------------------------------------ inspector: selection, log data, auto-tune

    private readonly Dictionary<string, TextBlock> _live = new();

    private static Border Rule() => new() { Height = 1, Background = Ui.B("Line"), Margin = new Thickness(-14, 12, -12, 12) };
    private static TextBlock Head(string s) => Ui.Text(s, "Muted", 11.5, true).With(0, 0, 0, 6);

    private void RenderInspector()
    {
        if (!Settings.Current.ShowInspector || !IsInitialized) return;
        if (Insp.IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed) return;   // don't pull a button out from under a click
        Insp.Children.Clear();
        _live.Clear();
        if (Session is not { } s) { Insp.Children.Add(Head("Selected cell")); Insp.Children.Add(Ui.Text("Open a ROM to begin.", "Faint")); return; }
        if (Active is { Table: { } t } ed) { SelectionCard(s, ed, t); Insp.Children.Add(Rule()); DataCard(s, ed); if (AutoTune.KindOf(t) != AutoTuneKind.None) { Insp.Children.Add(Rule()); TuneCard(ed); } }
        else if (Active is { } sw) DataCard(s, sw);
        else { Insp.Children.Add(Head("Selected cell")); Insp.Children.Add(Ui.Text("Open a table to see its cells here.", "Faint", wrap: true)); Insp.Children.Add(Rule()); DataCard(s, null); }
        if (_main.Log.Running) { Insp.Children.Add(Rule()); LiveCard(); }
    }

    private void SelectionCard(TuneSession s, TableEditor ed, RomTable t)
    {
        var sel = ed.Selection;
        var doc = s.Doc;
        var v = doc.Values(t);
        var rf = s.Reference(t);
        var f = t.Codec.Format;
        if (sel.Count == 1)
        {
            int i = t.Index(sel.Top, sel.Left);
            Insp.Children.Add(Head("Selected cell"));
            if (ed.Where(sel.Top, sel.Left) is { Length: > 0 } where) Insp.Children.Add(Ui.Text(where, "Muted", wrap: true));
            var big = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
            big.Children.Add(new TextBlock { Text = f(v[i]), FontFamily = Ui.Mono, FontSize = 24, FontWeight = FontWeights.SemiBold });
            big.Children.Add(Ui.Text(t.Codec.Units, "Muted").With(7, 8));
            Insp.Children.Add(big);
            if (rf != null)
            {
                double d = v[i] - rf[i];
                Insp.Children.Add(Ui.Row(s.RefName, f(rf[i])));
                Insp.Children.Add(Ui.Row("Change", Math.Abs(d) < 1e-9 ? "None" : $"{(d > 0 ? "+" : "")}{f(d)}{(rf[i] != 0 ? $"  ({d / Math.Abs(rf[i]) * 100:+0.0;-0.0}%)" : "")}", Math.Abs(d) < 1e-9 ? "Muted" : "Warn"));
            }
            if (ed.LoggedAt(sel.Top, sel.Left) is { } g)
            {
                var o = ed.Overlay;
                if (o.Role is not null and not "off" && double.IsFinite(g.Mean))
                {
                    Insp.Children.Add(Ui.Row("Logged", o.Label));
                    Insp.Children.Add(Ui.Row("Average", o.Text(g.Mean)));
                    Insp.Children.Add(Ui.Row("Range", $"{o.Text(g.Min)} to {o.Text(g.Max)}"));
                }
                Insp.Children.Add(Ui.Row("Samples", g.Samples.ToString("N0")));
            }
            if (ed.SuggestedAt(sel.Top, sel.Left) is { } c)
                Insp.Children.Add(Ui.Row("Suggested", $"{f(c.Suggested)}  ({(c.Delta > 0 ? "+" : "")}{f(c.Delta)})", "Ok"));
        }
        else
        {
            var x = sel.Cells().Select(c => v[t.Index(c.Row, c.Col)]).ToList();
            Insp.Children.Add(Head($"{sel.Count} selected cells"));
            Insp.Children.Add(Ui.Row("Lowest", f(x.Min()))); Insp.Children.Add(Ui.Row("Highest", f(x.Max()))); Insp.Children.Add(Ui.Row("Average", f(x.Average())));
            if (rf != null) { int n = sel.Cells().Count(c => Math.Abs(v[t.Index(c.Row, c.Col)] - rf[t.Index(c.Row, c.Col)]) > 1e-9); Insp.Children.Add(Ui.Row("Changed", n == 0 ? "None" : $"{n} cells", n > 0 ? "Warn" : "Muted")); }
        }
        var ask = Small(sel.Count == 1 ? "Ask AI about this cell" : "Ask AI about these cells", () => _main.AskAi($"Look at {MainWindow.Selected(ed)} in {t.Name}. What do my logs show there, and is there anything to change?"));
        var sc = t.Codec.Scaling;
        if (sc.Min != null || sc.Max != null) Insp.Children.Add(Ui.Row("Allowed", $"{sc.Min?.ToString("0.###") ?? "any"} to {sc.Max?.ToString("0.###") ?? "any"}", "Muted"));
        ask.HorizontalAlignment = HorizontalAlignment.Left;
        Insp.Children.Add(ask.With(0, 8));
    }

    private Button Small(string text, Action act, bool primary = false, bool on = true)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), IsEnabled = on, Padding = new Thickness(10, 4, 10, 4) };
        if (primary) b.Style = Ui.S("Primary");
        b.Click += (_, _) => act();
        return b;
    }

    private void DataCard(TuneSession s, TableEditor? ed)
    {
        Insp.Children.Add(Head("Log data"));
        string name = s.LogPath != null ? Path.GetFileName(s.LogPath) : _main.Log.Running ? "Live from the car" : "None loaded";
        int rows = s.Rows?.RowCount ?? 0;
        Insp.Children.Add(Ui.Row("Source", name, s.LogPath != null || _main.Log.Running ? "Text" : "Muted", 62));
        if (rows > 0) Insp.Children.Add(Ui.Row("Samples", rows.ToString("N0") + (ed is { Traceable: true } ? $", {ed.SamplesInTable:N0} in this table" : ""), nameWidth: 62));
        if (s.LogWarning != null) Insp.Children.Add(Ui.Text(s.LogWarning, "Warn", 12, wrap: true).With(0, 4));
        if (ed is { Traceable: true } && ed.MissingChannels.Count > 0) Insp.Children.Add(Ui.Text($"To place data on this table the log also needs: {string.Join(", ", ed.MissingChannels)}.", "Warn", 12, wrap: true).With(0, 4));
        else if (ed is { Traceable: false }) Insp.Children.Add(Ui.Text("This table's axes aren't logged values, so data can't be placed on it.", "Faint", 12, wrap: true).With(0, 4));
        else if (rows == 0 && !_main.Log.Running) Insp.Children.Add(Ui.Text("Connect to the car, or load a saved log, to see logged values in the cells.", "Faint", 12, wrap: true).With(0, 4));
        var w = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        w.Children.Add(Small("Load log…", _main.PickLogForTables));
        if (s.LogPath != null) w.Children.Add(Small("Use live data", () => s.UseLog(null)));
        else if (rows > 0) w.Children.Add(Small("Clear", s.ClearLive));
        Insp.Children.Add(w);
    }

    private void TuneCard(TableEditor ed)
    {
        Insp.Children.Add(Head("Auto-tune"));
        var r = ed.Suggestion;
        if (ed.Overlay == OverlayChannel.Off) { Insp.Children.Add(Ui.Text("Turn on Log in the toolbar to get suggestions.", "Muted", 12, wrap: true)); return; }
        if (r == null) { Insp.Children.Add(Ui.Text("Suggestions appear here once there's log data. " + (AutoTune.IsMafScaling(ed.Table!) ? "For this curve, log 20 to 30 minutes of steady warm cruising." : "For ignition timing, log full-throttle pulls with the knock channels on."), "Muted", 12, wrap: true)); return; }
        Insp.Children.Add(Ui.Text(r.Message, "Muted", 12, wrap: true));
        int n = r.Changes.Count(c => c.Changed);
        if (n == 0) return;
        // A log doesn't say which map the car was on, and only the timing tables differ between maps.
        if (Doc!.MapsOn && AutoTune.KindOf(ed.Table!) == AutoTuneKind.IgnitionTiming) Insp.Children.Add(Ui.Text("A log doesn't say which map was in use. Apply this only if the whole log was driven on this table's map.", "Warn", 12, wrap: true).With(0, 6, 0, 2));
        Insp.Children.Add(Ui.Row("Cells", $"{n} would change").With(0, 6));
        var ch = r.Changes.Where(c => c.Changed).ToList();
        var f = ed.Table!.Codec.Format;
        Insp.Children.Add(Ui.Row("Largest", ch.MaxBy(c => Math.Abs(c.Delta)) is { } m ? $"{(m.Delta > 0 ? "+" : "")}{f(m.Delta)} {ed.Table.Codec.Units}" : ""));
        var show = new CheckBox { Content = "Show in the cells", IsChecked = ed.SuggestionsOn, Margin = new Thickness(0, 6, 0, 8) };
        show.Click += (_, _) => ed.ShowSuggestions(show.IsChecked == true);
        Insp.Children.Add(show);
        bool can = Doc!.CanEdit && Session!.LogWarning == null;
        var w = new WrapPanel();
        w.Children.Add(Small($"Apply all {n}", () => ed.ApplySuggestions(false), true, can));
        w.Children.Add(Small("Apply to selected", () => ed.ApplySuggestions(true), false, can));
        Insp.Children.Add(w);
        Insp.Children.Add(Ui.Text("Nothing reaches the car until you save the tune and flash it.", "Faint", 11.5, wrap: true));
    }

    private static readonly (string Role, string Name, string Unit, string Fmt)[] LiveRoles =
    { ("rpm", "Engine speed", "rpm", "0"), ("load", "Load", "g/rev", "0.00"), ("boost", "Boost", "psi", "0.0"), ("afrRatio", "AFR", "", "0.0"), ("timing", "Timing", "°", "0.0"), ("fbkc", "Feedback knock", "°", "0.0"), ("flkc", "Fine knock", "°", "0.0"), ("dam", "DAM", "", "0.00"), ("coolant", "Coolant", "°F", "0") };

    private void LiveCard()
    {
        Insp.Children.Add(Head("Live"));
        if (_main.Log.Buffer is not { } b || b.RowCount == 0) { Insp.Children.Add(Ui.Text(_main.Log.Stalled ? "The ECU isn't answering." : "Waiting for data…", "Faint")); return; }
        int last = b.RowCount - 1;
        foreach (var (role, name, unit, fmt) in LiveRoles)
        {
            if (!b.Has(role)) continue;
            var v = b.Get(role, last);
            bool bad = v is double d && ((role == "fbkc" && d <= -1.4) || (role == "flkc" && d <= -2.1) || (role == "dam" && d < 0.99));
            var row = Ui.Row(role == "dam" ? b.DamWord : name, v is double x ? $"{x.ToString(fmt)} {unit}" : "–", bad ? "Bad" : "Text", 116);
            ((TextBlock)row.Children[1]).FontFamily = Ui.Mono;
            Insp.Children.Add(row);
        }
    }

    /// <summary>Refreshes the inspector's live numbers when no table tab is doing it.</summary>
    public void LiveTick() { if (Active == null || !Session!.IsLive || Active.Table == null) RenderInspector(); }
}

/// <summary>Two ROMs side by side: every table that differs, with a way to open it or copy it into the open tune.</summary>
public sealed class ComparePanel : DockPanel
{
    private readonly TuneSession _s;
    private readonly DataGrid _grid = new() { SelectionMode = DataGridSelectionMode.Extended };
    private readonly TextBlock _sum = Ui.Text("", "Muted", wrap: true);
    private readonly TextBox _filter = new() { Tag = "Filter by name or category", Width = 240, Height = 28 };
    private List<TableDifference> _all = new();

    public ComparePanel(TuneSession s, Action<string> open)
    {
        _s = s;
        Background = Ui.B("Bg");
        var head = new StackPanel { Margin = new Thickness(14, 12, 14, 10) };
        head.Children.Add(Ui.Text("Compare with " + Path.GetFileName(s.Compare!.FilePath), size: 15, bold: true));
        head.Children.Add(_sum.With(0, 3, 0, 10));
        var bar = new DockPanel { LastChildFill = false };
        bar.Children.Add(_filter);
        var openB = new Button { Content = "Open table" }.With(8);
        var copy = new Button { Content = "Copy into this tune", ToolTip = "Copies the other ROM's values for the selected tables. Ctrl+Z undoes it." }.With(8);
        bar.Children.Add(openB); bar.Children.Add(copy);
        head.Children.Add(bar);
        SetDock(head, Dock.Top);
        Children.Add(head);
        void Col(string h, string path, double w, bool star = false) => _grid.Columns.Add(new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(path), Width = star ? new DataGridLength(w, DataGridLengthUnitType.Star) : new DataGridLength(w) });
        Col("Table", "Name", 3, true); Col("Category", "Category", 2, true); Col("Cells different", "Count", 120); Col("Largest difference", "Most", 150); Col("Note", "Note", 2, true);
        Children.Add(_grid);
        _filter.TextChanged += (_, _) => Fill();
        _grid.SelectionChanged += (_, _) => { openB.IsEnabled = _grid.SelectedItems.Count == 1; copy.IsEnabled = s.Doc.CanEdit && _grid.SelectedItems.Cast<Row>().Any(r => r.D.CanCopy); };
        void Open() { if (_grid.SelectedItem is Row r) open(r.Name); }
        openB.Click += (_, _) => Open();
        _grid.MouseDoubleClick += (_, e) => { if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(_grid, d) is DataGridRow) Open(); };
        copy.Click += (_, _) =>
        {
            var pick = _grid.SelectedItems.Cast<Row>().Where(r => r.D.CanCopy).ToList();
            var problems = new List<string>();
            foreach (var r in pick) try { RomCompare.CopyInto(s.Doc, s.Compare!, r.Name); } catch (Exception ex) { problems.Add($"{r.Name}: {ex.Message}"); }
            if (problems.Count > 0) Ui.Tell(Window.GetWindow(this)!, "Some tables weren't copied", string.Join("\n", problems.Take(8)));
        };
        openB.IsEnabled = copy.IsEnabled = false;
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        t.Tick += (_, _) => { t.Stop(); Load(); };
        void Changed() { t.Stop(); t.Start(); }
        Loaded += (_, _) => { s.Doc.Changed -= Changed; s.Doc.Changed += Changed; };
        Unloaded += (_, _) => s.Doc.Changed -= Changed;
        Load();
    }

    private sealed record Row(TableDifference D)
    {
        public string Name => D.Name;
        public string Category => (D.Category ?? "").Replace("//", " / ");
        public string Count => D.IsSwitch ? "switch" : $"{D.CellsDifferent} of {D.Cells}";
        public string Most => D.IsSwitch || D.Largest == 0 ? "" : $"{D.Largest:+0.###;-0.###} {D.Units}";
        public string Note => D.Note;
    }

    private void Load()
    {
        if (_s.Compare == null) return;
        _all = RomCompare.Differences(_s.Doc, _s.Compare);
        string a = _s.Doc.Status.CalId ?? "?", b = _s.Compare.Status.CalId ?? "?";
        _sum.Text = (_all.Count == 0 ? "No table differs between the two." : $"{(_all.Count == 1 ? "1 table differs" : $"{_all.Count} tables differ")}. Differences are this tune minus the other ROM.")
            + (a != b ? $" The calibrations are different ({a} here, {b} there), so tables are matched by name; check each one before copying." : "");
        Fill();
    }

    private void Fill()
    {
        var q = _filter.Text.Trim();
        _grid.ItemsSource = _all.Where(d => d.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || (d.Category ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)).Select(d => new Row(d)).ToList();
    }
}
