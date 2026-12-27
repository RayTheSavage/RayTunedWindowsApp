using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>Base for RayTuned's small dialogs: dark, centred on the owner, built in code.</summary>
public class RtDialog : Window
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(22) };
    protected readonly StackPanel Buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };

    public RtDialog(string title, double width = 520)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Style = (Style)Application.Current.Resources["RtWindow"];
        DarkTitle.Apply(this);
        // Never taller than the screen: what doesn't fit scrolls, and the buttons stay where they can be reached.
        MaxHeight = SystemParameters.WorkArea.Height;
        var wrap = new DockPanel();
        var foot = new Border { Child = Buttons, Margin = new Thickness(22, 0, 22, 20) };
        DockPanel.SetDock(foot, Dock.Bottom);
        wrap.Children.Add(foot);
        wrap.Children.Add(new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        Body.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["H2"], Margin = new Thickness(0, 0, 0, 10) });
        Content = wrap;
    }

    protected TextBlock Para(string text, bool muted = true)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), LineHeight = 19 };
        if (muted) t.Style = (Style)Application.Current.Resources["MutedText"];
        Body.Children.Add(t);
        return t;
    }

    protected Button AddButton(string text, Action onClick, bool primary = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0), MinWidth = 90 };
        if (primary) b.Style = (Style)Application.Current.Resources["Primary"];
        b.Click += (_, _) => onClick();
        Buttons.Children.Add(b);
        return b;
    }
}

/// <summary>Shown when no definition in the library matches the ROM.</summary>
public sealed class NoDefinitionWindow : RtDialog
{
    public bool AddedFolder { get; private set; }
    public List<Definition>? LoadedDefinitions { get; private set; }

    public NoDefinitionWindow(byte[] rom) : base("No definition for this ROM")
    {
        var layout = RomLayout.For(rom);
        var id = layout?.CalId(rom);
        Para(id != null
            ? $"This ROM's ID is {id} ({layout!.Car}). None of your definition folders has a definition for it."
            : layout != null
                ? $"This looks like a {layout.Car} ROM, but RayTuned couldn't read its ID, and none of your definitions match it."
                : $"RayTuned doesn't recognize this file ({rom.Length:N0} bytes), and none of your definitions match it.");
        Para("Add the folder that holds the right definition, or open the definition file just for this time. " +
             "Definitions come as EcuFlash or RomRaider .xml files made for this exact ROM ID. Options, Definitions downloads the current open set.");
        AddButton("Cancel", () => DialogResult = false);
        AddButton("Open a definition file…", OpenFile);
        AddButton("Add a definitions folder…", AddFolder, primary: true);
    }

    private void AddFolder()
    {
        if (PickFolder(this) is not string folder) return;
        if (!Settings.Current.DefinitionFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            Settings.Current.DefinitionFolders.Add(folder);
            Settings.Current.Save();
            MainWindow.Library.Folders.Add(folder);
        }
        AddedFolder = true;
        DialogResult = true;
    }

    public static string? PickFolder(Window owner)
    {
        var dlg = new OpenFolderDialog { Title = "Pick the folder that holds your definition files" };
        return dlg.ShowDialog(owner) == true ? dlg.FolderName : null;
    }

    private void OpenFile()
    {
        var dlg = new OpenFileDialog { Title = "Open definition files", Filter = "Definitions (*.xml)|*.xml", Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        var defs = new List<Definition>();
        var problems = new List<string>();
        foreach (var f in dlg.FileNames)
        {
            try { defs.AddRange(DefinitionReader.ParseFile(f)); }
            catch (Exception e) { problems.Add($"{Path.GetFileName(f)}: {e.Message}"); }
        }
        if (problems.Count > 0) Ui.Tell(this, "Some files couldn't be read", string.Join("\n", problems));
        if (defs.Count == 0) return;
        LoadedDefinitions = defs;
        DialogResult = true;
    }
}

/// <summary>Shown when several definitions match the ROM.</summary>
public sealed class PickDefinitionWindow : RtDialog
{
    public Definition? Chosen { get; private set; }

    public PickDefinitionWindow(List<Definition> matches) : base("Pick a definition", 620)
    {
        Para("More than one definition fits this ROM. The first is RayTuned's suggestion (your own RayTuned definitions come first).");
        var list = new ListBox { MaxHeight = 320, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var d in matches)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
            sp.Children.Add(new TextBlock { Text = Path.GetFileName(d.SourceFile ?? d.RomId.XmlId), FontWeight = FontWeights.SemiBold });
            sp.Children.Add(new TextBlock
            {
                Text = $"{d.Format} · {d.Tables.Count} tables · {d.RomId.CarText}",
                Style = (Style)Application.Current.Resources["MutedText"],
            });
            sp.Children.Add(new TextBlock
            {
                Text = Path.GetDirectoryName(d.SourceFile ?? "") ?? "",
                Style = (Style)Application.Current.Resources["MutedText"], FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            list.Items.Add(new ListBoxItem { Content = sp, Tag = d });
        }
        list.SelectedIndex = 0;
        list.MouseDoubleClick += (_, _) => Done(list);
        Body.Children.Add(list);
        AddButton("Cancel", () => DialogResult = false);
        AddButton("Open", () => Done(list), primary: true);
    }

    private void Done(ListBox list)
    {
        if (list.SelectedItem is ListBoxItem { Tag: Definition d }) { Chosen = d; DialogResult = true; }
    }
}

/// <summary>Pick which of this ECU's channels get logged, and save picks as named sets.</summary>
public sealed class ChannelPickerWindow : RtDialog
{
    private readonly List<(LogParam P, CheckBox Box, string Group)> _boxes = new();
    private readonly TextBlock _count = Ui.Text("", "Muted");
    private readonly ComboBox _sets = new() { Width = 190 };
    private bool _loading;

    /// <summary>The ticked channel ids — valid when the dialog returns true and <see cref="UseAutomatic"/> is false.</summary>
    public List<string> ChosenIds { get; private set; } = new();
    public bool UseAutomatic { get; private set; }

    public ChannelPickerWindow(IReadOnlyList<LogParam> catalog, IEnumerable<string> currentIds, IReadOnlyCollection<string> automaticIds) : base("Channels to log", 640)
    {
        Para("The automatic set has everything you need to tune fuel, boost, timing and cams. If you choose your own, keep engine speed, airflow, boost and the knock channels: the tables and auto-tune need them.");
        var bar = new DockPanel { Margin = new Thickness(0, 4, 0, 8) };
        var search = new TextBox { Tag = "Search channels", Width = 200, Height = 28 };
        bar.Children.Add(search);
        bar.Children.Add(_sets.With(8));
        var save = new Button { Content = "Save as set…" }.With(8);
        var del = new Button { Content = "Delete set", IsEnabled = false }.With(8);
        bar.Children.Add(save);
        bar.Children.Add(del);
        Body.Children.Add(bar);

        var list = new StackPanel();
        Button? ok = null;
        void Tick(IEnumerable<string> ids) { var h = ids.ToHashSet(); _loading = true; foreach (var b in _boxes) b.Box.IsChecked = h.Contains(b.P.Id); _loading = false; Count(); }
        var current = currentIds.ToHashSet();
        foreach (var g in catalog.GroupBy(GroupOf).OrderBy(g => Array.IndexOf(Order, g.Key)))
        {
            var head = Ui.Text(g.Key, "Muted", 11.5, true).With(0, 10, 0, 3);
            head.Tag = g.Key;
            list.Children.Add(head);
            foreach (var p in g.OrderBy(p => p.Name))
            {
                var box = new CheckBox { IsChecked = current.Contains(p.Id), Margin = new Thickness(4, 3, 0, 3), Tag = g.Key };
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(Ui.Text(p.Name));
                row.Children.Add(Ui.Text(p.Unit, "Faint").With(8));
                box.Content = row;
                box.Click += (_, _) => { Count(); if (!_loading) _sets.SelectedIndex = -1; };
                _boxes.Add((p, box, g.Key));
                list.Children.Add(box);
            }
        }
        Body.Children.Add(new Border { BorderBrush = Ui.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 0, 4, 8),
            Child = new ScrollViewer { Content = list, Height = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        Body.Children.Add(_count.With(0, 8));

        search.TextChanged += (_, _) =>
        {
            var q = search.Text.Trim();
            foreach (var b in _boxes) b.Box.Show(b.P.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
            foreach (var h in list.Children.OfType<TextBlock>()) h.Show(_boxes.Any(b => b.Group == (string)h.Tag && b.Box.Visibility == Visibility.Visible));
        };
        void FillSets(string? pick)
        {
            _sets.Items.Clear();
            _sets.Items.Add(new ComboBoxItem { Content = "Automatic", Tag = automaticIds });
            foreach (var (name, ids) in Settings.Current.ChannelSets.OrderBy(k => k.Key)) _sets.Items.Add(new ComboBoxItem { Content = name, Tag = ids });
            _sets.SelectedItem = _sets.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Content == pick);
        }
        _sets.SelectionChanged += (_, _) =>
        {
            del.IsEnabled = _sets.SelectedIndex > 0;
            if (_sets.SelectedItem is ComboBoxItem { Tag: IEnumerable<string> ids }) Tick(ids);
        };
        save.Click += (_, _) =>
        {
            var ask = new NameWindow("Save channel set", "Name this set, for example Wide-open pull or MAF scaling.") { Owner = this };
            if (ask.ShowDialog() != true) return;
            Settings.Current.ChannelSets[ask.Value] = Ticked();
            Settings.Current.Save();
            FillSets(ask.Value);
        };
        del.Click += (_, _) =>
        {
            if (_sets.SelectedItem is not ComboBoxItem { Content: string name } || _sets.SelectedIndex == 0) return;
            Settings.Current.ChannelSets.Remove(name);
            Settings.Current.Save();
            FillSets(null);
        };
        FillSets(current.SetEquals(automaticIds) ? "Automatic" : Settings.Current.ChannelSets.FirstOrDefault(k => current.SetEquals(k.Value)).Key);

        AddButton("Cancel", () => DialogResult = false).IsCancel = true;
        AddButton("Use automatic", () => { UseAutomatic = true; DialogResult = true; });
        ok = AddButton("Use these channels", () => { ChosenIds = Ticked(); DialogResult = true; }, primary: true);
        void Count() { int n = _boxes.Count(b => b.Box.IsChecked == true); _count.Text = $"{n} of {_boxes.Count} channels"; if (ok != null) ok.IsEnabled = n > 0; }
        Count();
    }

    private List<string> Ticked() => _boxes.Where(b => b.Box.IsChecked == true).Select(b => b.P.Id).ToList();

    private static readonly string[] Order = { "Engine", "Boost", "Fueling", "Knock and timing", "Temperatures", "Cams", EthanolChannels.Group, "Other" };

    /// <summary>Sorts a channel under a heading a tuner would look for.</summary>
    public static string GroupOf(LogParam p)
    {
        var n = p.Name.ToLowerInvariant();
        bool Has(params string[] w) => w.Any(n.Contains);
        if (EthanolChannels.Is(p)) return EthanolChannels.Group;
        if (Has("temp")) return "Temperatures";
        if (Has("knock", "timing", "ignition", "dam")) return "Knock and timing";
        if (Has("cam", "avcs", "vvt")) return "Cams";
        if (Has("boost", "wastegate", "manifold", "barometric", "turbo")) return "Boost";
        if (Has("fuel", "a/f", "afr", "lambda", "air/fuel", "inject", "rail", "o2")) return "Fueling";
        if (Has("engine", "throttle", "pedal", "airflow", "maf", "load", "torque", "speed", "gear")) return "Engine";
        return "Other";
    }
}

/// <summary>Asks for a short name.</summary>
public sealed class NameWindow : RtDialog
{
    private readonly TextBox _box = new() { Height = 30 };
    public string Value => _box.Text.Trim();

    public NameWindow(string title, string text) : base(title, 420)
    {
        Para(text);
        Body.Children.Add(_box);
        AddButton("Cancel", () => DialogResult = false).IsCancel = true;
        var ok = AddButton("Save", () => { if (Value.Length > 0) DialogResult = true; }, primary: true);
        ok.IsDefault = true;
        ok.IsEnabled = false;
        _box.TextChanged += (_, _) => ok.IsEnabled = Value.Length > 0;
        Loaded += (_, _) => _box.Focus();
    }
}

/// <summary>Save, discard or stay, when closing a tune with changes in it.</summary>
public sealed class SaveChangesWindow : RtDialog
{
    /// <summary>True to save, false to discard, null to stay.</summary>
    public bool? Choice { get; private set; }

    public SaveChangesWindow(string file) : base("Save your changes?", 460)
    {
        Para($"{file} has changes that aren't saved.", false);
        AddButton("Cancel", () => DialogResult = false).IsCancel = true;
        AddButton("Don't save", () => { Choice = false; DialogResult = true; });
        AddButton("Save", () => { Choice = true; DialogResult = true; }, primary: true).IsDefault = true;
    }
}

/// <summary>What's about to be saved: the changed tables, and anything that looks wrong.</summary>
public sealed class SaveTuneWindow : RtDialog
{
    private readonly TextBox _note = new() { Height = 28 };
    /// <summary>What the user wrote about this version, for the history.</summary>
    public string Note => _note.Text.Trim();

    public SaveTuneWindow(TuneDocument doc, IReadOnlyList<string> warnings) : base("Save tune", 560)
    {
        var changed = doc.ChangedTables();
        var on = new[] { doc.Added?.Name.ToLowerInvariant(), doc.FlexOn ? "flex fuel" : null, doc.LightState == FeatureState.On ? "the " + doc.Light!.Name : null, doc.PopsOn ? "pops and bangs" : null }.OfType<string>().ToList();
        string features = on.Count == 0 ? "" : $", and {(on.Count == 1 ? on[0] + " is" : string.Join(", ", on.SkipLast(1)) + " and " + on[^1] + " are")} on";
        Para($"{(changed.Count == 1 ? "1 table differs" : $"{changed.Count} tables differ")} from stock{features}. The checksums are fixed as it saves.", false);
        var list = new ListBox { MaxHeight = 220, ItemsSource = changed, Margin = new Thickness(0, 2, 0, 8) };
        Body.Children.Add(list);
        if (warnings.Count > 0)
        {
            Body.Children.Add(Ui.Text("Check these before you flash it", "Warn", bold: true).With(0, 8, 0, 4));
            foreach (var w in warnings) Body.Children.Add(Ui.Text(w, "Text", wrap: true).With(0, 0, 0, 6));
        }
        Body.Children.Add(Ui.Text("A note for the history, if you like", "Muted").With(0, 8, 0, 4));
        Body.Children.Add(_note);
        AddButton("Cancel", () => DialogResult = false).IsCancel = true;
        AddButton(warnings.Count > 0 ? "Save anyway" : "Continue", () => DialogResult = true, primary: true).IsDefault = true;
    }
}

/// <summary>Shows a text file that's built into the program, such as the license.</summary>
public sealed class TextWindow : Window
{
    public static void Open(MainWindow main, string title, string resource) => new TextWindow(main, title, resource).Show();

    /// <summary>A text file built into the program.</summary>
    public static string Read(string resource)
    {
        using var s = typeof(TextWindow).Assembly.GetManifestResourceStream(resource) ?? throw new FileNotFoundException(resource);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    public TextWindow(MainWindow main, string title, string resource)
    {
        Title = title; Width = 960; Height = 680; Owner = main; WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        Style = Ui.S("RtWindow");
        DarkTitle.Apply(this);
        Content = new TextBox { Text = Read(resource), IsReadOnly = true, FontFamily = Ui.Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(10) }.With(12, 12, 12, 12);
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }
}

/// <summary>The raw messages to and from the car, for working out a connection problem.</summary>
public sealed class TrafficWindow : Window
{
    private static TrafficWindow? _open;

    public static void Open(MainWindow main)
    {
        if (_open != null) { _open.Activate(); return; }
        _open = new TrafficWindow(main);
        _open.Show();
    }

    private TrafficWindow(MainWindow main)
    {
        Title = "Connection traffic"; Width = 780; Height = 540; Owner = main; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Style = Ui.S("RtWindow");
        DarkTitle.Apply(this);
        var box = new TextBox { IsReadOnly = true, FontFamily = Ui.Mono, FontSize = 11.5, TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
        var bar = new DockPanel { Margin = new Thickness(12, 10, 12, 8), LastChildFill = false };
        bar.Children.Add(Ui.Text("Recorded only while this window is open, because it slows logging. It can include the VIN, so check before sharing it.", "Muted"));
        var copy = new Button { Content = "Copy" }; var clear = new Button { Content = "Clear" }.With(6);
        DockPanel.SetDock(clear, Dock.Right); DockPanel.SetDock(copy, Dock.Right);
        bar.Children.Add(clear); bar.Children.Add(copy);
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar); root.Children.Add(box.With(12, 0, 12, 12));
        Content = root;
        var c = main.Connection;
        // Frames arrive far faster than text can be laid out, so show them a few times a second.
        bool dirty = true;
        void Mark() => dirty = true;
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        t.Tick += (_, _) => { if (!dirty) return; dirty = false; box.Text = c.Traffic; box.ScrollToEnd(); };
        t.Start();
        copy.Click += (_, _) => { try { Clipboard.SetText(c.Traffic); } catch { } };
        clear.Click += (_, _) => c.ClearTraffic();
        c.TrafficChanged += Mark;
        c.SetTrafficCapture(true);
        Closed += (_, _) => { t.Stop(); c.TrafficChanged -= Mark; c.SetTrafficCapture(false); _open = null; };
    }
}
