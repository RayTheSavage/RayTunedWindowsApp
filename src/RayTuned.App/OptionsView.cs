using System.IO;
using System.Windows;
using System.Windows.Controls;
using RayTuned.App.Hardware;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>Definitions, logger files, the wideband, where data is kept, and what RayTuned is.</summary>
public sealed class OptionsView : ScrollViewer, IWorkspace
{
    private readonly MainWindow _main;
    private readonly TextBlock _defs = Ui.Text("", "Muted", wrap: true), _defsState = Ui.Text("", "Muted", wrap: true), _wbState = Ui.Text("", "Muted", wrap: true), _idState = Ui.Text("", "Muted", 11.5, wrap: true);
    private readonly Button _update = new() { Content = "Update definitions", Style = Ui.S("Primary") };
    private readonly ProgressBar _bar = new() { Height = 4, IsIndeterminate = true, Visibility = Visibility.Collapsed };
    private readonly CheckBox _checkDefs = new() { Content = "Tell me when new definitions are out" };
    private readonly StackPanel _folders = new(), _wbPanel = new();
    private readonly ComboBox _controller = new() { Width = 260 }, _port = new() { Width = 110 };
    private readonly TextBox _stoich = new() { Width = 70 };
    private readonly RadioButton _ecuAfr = new() { Content = "The ECU's own sensor" }, _wbAfr = new() { Content = "A wideband controller on a serial port" };
    private readonly CheckBox _checkApp = new() { Content = "Tell me when a new RayTuned is out" };
    private readonly TextBlock _appState = Ui.Text("", "Muted", wrap: true);
    private bool _loading, _updating;

    // The AI helper
    private readonly CheckBox _aiOn = new() { Content = "Let an AI app work with RayTuned" }, _aiWideband = new() { Content = "The car has its own wideband sensor, and the logs show it" };
    private readonly TextBlock _aiState = Ui.Text("", "Muted", wrap: true), _aiSetup = Ui.Text("", "Muted", wrap: true), _aiNotes = Ui.Text("", "Muted");
    private readonly StackPanel _aiPanel = new();
    private readonly Button _aiNotesClear = new() { Content = "Remove", ToolTip = "Stops sharing the file. The file stays where it is." };
    private readonly List<(TextBox Box, Func<AiCar, string> Get, Action<AiCar, string> Set)> _aiCar = new();
    /// <summary>Where AI apps keep their settings: the user's own folder. The screen checks use another.</summary>
    public static string Home { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public OptionsView(MainWindow main)
    {
        _main = main;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Background = Ui.B("Bg");
        var root = new StackPanel { Margin = new Thickness(18, 14, 18, 24), MaxWidth = 800, HorizontalAlignment = HorizontalAlignment.Left };
        // Every card is as wide as the widest needs, or as there's room for: the chat may be open beside this page.
        var cards = new List<StackPanel>();
        SizeChanged += (_, e) => { foreach (var c in cards) c.Width = Math.Clamp(e.NewSize.Width - 86, 420, 760); };
        void Card(string title, params UIElement[] c)
        {
            var s = new StackPanel { Width = 760 };
            cards.Add(s);
            s.Children.Add(Ui.Text(title, size: 14, bold: true).With(0, 0, 0, 7));
            foreach (var x in c) s.Children.Add(x);
            root.Children.Add(new Border { Style = Ui.S("CardBox"), Child = s, Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(16, 13, 16, 14) });
        }
        StackPanel Row(params FrameworkElement[] c) { var s = new StackPanel { Orientation = Orientation.Horizontal }; for (int i = 0; i < c.Length; i++) { if (i > 0) c[i].Margin = new Thickness(6, 0, 0, 0); s.Children.Add(c[i]); } return s; }
        Button B(string text, Action act) { var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left }; b.Click += (_, _) => act(); return b; }

        _update.Click += (_, _) => UpdateDefinitions();
        _checkDefs.Click += (_, _) => { Settings.Current.CheckDefinitions = _checkDefs.IsChecked == true; Settings.Current.Save(); };
        Card("Definitions", _defs.With(0, 0, 0, 10), Row(_update, B("Add a folder…", AddFolder)), _bar.With(0, 10), _defsState.With(0, 8), _checkDefs.With(0, 10), _folders.With(0, 6),
            Ui.Text("The table and logger definitions are Jengacat's open projects, subaru-dit-defs and subaru-h4na-defs on GitHub. RayTuned downloads them from there and doesn't change them. The check asks GitHub once a day which versions it has, and sends nothing about you or the car.", "Faint", 12, wrap: true).With(0, 8));

        foreach (var p in WidebandControllers.All) _controller.Items.Add(new ComboBoxItem { Content = p.Display + (WidebandControllers.Create(p.Key) == null ? " (not supported yet)" : ""), Tag = p.Key, IsEnabled = WidebandControllers.Create(p.Key) != null, ToolTip = p.Notes });
        _wbPanel.Children.Add(Row(_controller, _port, B("Test", TestWideband)).With(24, 6));
        _wbPanel.Children.Add(Row(Ui.Text("Stoichiometric AFR", "Muted"), _stoich, Ui.Text("14.7 for gasoline, about 9.8 for E85", "Faint")).With(24, 8));
        _wbPanel.Children.Add(_wbState.With(24, 8));
        _ecuAfr.Checked += (_, _) => SaveWideband(); _wbAfr.Checked += (_, _) => SaveWideband();
        _controller.SelectionChanged += (_, _) => SaveWideband(); _port.SelectionChanged += (_, _) => SaveWideband(); _stoich.TextChanged += (_, _) => SaveWideband();
        _port.DropDownOpened += (_, _) => FillPorts();
        Card("Air/fuel readings come from", _ecuAfr.With(0, 2, 0, 4), _wbAfr.With(0, 2), _wbPanel);

        BuildAi(Row, B);
        Card("AI helper",
            Ui.Text("Lets an AI app on this PC, such as Google Antigravity, read the open tune, your logs and the car's history, and suggest changes. You see every change and choose what goes in. The AI can't reach the car.", "Muted", wrap: true).With(0, 0, 0, 10),
            _aiOn, _aiState.With(0, 8), _aiPanel);

        Card("Where RayTuned keeps things",
            Ui.Text(AppPaths.DataRoot, wrap: true),
            Ui.Text(AppPaths.IsPortable ? "Portable: everything stays in this folder beside RayTuned.exe." : $"To run from a thumb drive with everything beside the program, put an empty file named {AppPaths.PortableMarker} next to RayTuned.exe.", "Muted", wrap: true).With(0, 3, 0, 10),
            Row(B("Open folder", () => MainWindow.Reveal(AppPaths.DataRoot)), B("Open logs", () => MainWindow.Reveal(AppPaths.Logs))));

        var id = B("Read the ECU's identifiers", ReadIds);
        Card("Connection help", Ui.Text("For a car that connects but shows the wrong values, or doesn't connect at all.", "Muted", wrap: true).With(0, 0, 0, 10), Row(id, B("Show connection traffic", () => TrafficWindow.Open(_main))), _idState.With(0, 8));
        _idState.FontFamily = Ui.Mono;

        Card("Help test RayTuned",
            Ui.Text("RayTuned is in beta. If something doesn't work, a report puts the version, the car's model, the cable and what RayTuned did last in one text. You see all of it before it goes anywhere. Hearing that something worked helps just as much.", "Muted", wrap: true).With(0, 0, 0, 10),
            Row(B("Report a problem…", () => ReportWindow.Open(_main)), B("Tell us what worked", () => MainWindow.OpenWeb(App.SourceUrl + "/issues/new?template=car_report.yml")), B("How to test", () => MainWindow.OpenWeb(App.SourceUrl + "/blob/main/docs/testing.md"))));

        _checkApp.Click += (_, _) => { Settings.Current.CheckUpdates = _checkApp.IsChecked == true; Settings.Current.Save(); };
        Card("Use at your own risk", Ui.Text(MainWindow.RiskText, "Muted", wrap: true));
        Card("About", Ui.Text($"RayTuned {App.Version}", bold: true),
            Ui.Text("Free, open tuning software for Subarus. No account, no license key.\n\nRayTuned is under the GNU General Public License, version 3. You may use it, change it and pass it on, as long as you pass on the same rights and the source code. It comes with no warranty.\n\nBuilt on other people's open work: Jengacat's definitions and FastECU fork, FastECU by miikasyvanen, the npkern program by fenugrec with rimwall's Subaru work (it reads and writes the older non-turbo ECUs), RomRaider, and EcuFlash's definition format. RayTuned isn't connected to Subaru.", "Muted", wrap: true).With(0, 4, 0, 10),
            Row(B("License", () => TextWindow.Open(_main, "License: GNU GPL version 3", "LICENSE")), B("Credits and sources", () => TextWindow.Open(_main, "Credits and sources", "THIRD-PARTY-NOTICES.txt")), B("RayTuned's source code", () => MainWindow.OpenWeb(App.SourceUrl)), B("Check for a new version", CheckVersion)),
            _appState.With(0, 8), _checkApp.With(0, 10));
        foreach (var t in new[] { _defsState, _wbState, _idState, _aiSetup, _appState }) t.Say("");
        Content = root;
        main.Log.Changed += () => { if (IsVisible && main.Log.Error is { } e && e.StartsWith("Wideband")) { _wbState.Say(e, "Warn"); } };
        Shown();
    }

    public void Shown()
    {
        _loading = true;
        var s = Settings.Current;
        FillPorts();
        _controller.SelectedItem = _controller.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.WidebandController) ?? _controller.Items[0];
        _stoich.Text = s.WidebandStoich.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);
        (s.AfrSource == AfrSource.ExternalWideband ? _wbAfr : _ecuAfr).IsChecked = true;
        _wbPanel.Show(s.AfrSource == AfrSource.ExternalWideband);
        _checkDefs.IsChecked = s.CheckDefinitions;
        _checkApp.IsChecked = s.CheckUpdates;
        _aiWideband.IsChecked = s.Ai.Car.Wideband;
        foreach (var (box, get, _) in _aiCar) box.Text = get(s.Ai.Car);
        _loading = false;
        ShowAi();
        ShowDefinitions();
        ShowNewer();
        ShowUpdate();
    }

    /// <summary>Names the newer RayTuned, if there is one.</summary>
    public void ShowUpdate()
    {
        if (MainWindow.NewVersion is { } v) _appState.Say($"RayTuned {v} is out. Select the notice at the bottom of the window to get it.", "Accent");
    }

    private async void CheckVersion()
    {
        _appState.Say("Asking GitHub…");
        try { await _main.CheckUpdatesAsync(now: true); if (MainWindow.NewVersion == null) _appState.Say($"{App.Version} is the newest version there is.", "Ok"); }
        catch (Exception e) { _appState.Say("Couldn't check: " + e.Message, "Warn"); }
    }

    /// <summary>Says which definitions are out of date, unless an update has just had its say.</summary>
    public void ShowNewer()
    {
        if (_updating || _main.NewDefinitions is not { Count: > 0 } n) return;
        bool loggers = n.Any(x => x.Contains("Logger")), tables = n.Any(x => !x.Contains("Logger"));
        _defsState.Say($"Newer {(tables && loggers ? "table and logger" : tables ? "table" : "logger")} definitions are out. Updating can add cars and tables, and fix ones you have.", "Accent");
    }

    // ------------------------------------------------------------ definitions

    private void ShowDefinitions()
    {
        int files = 0; DateTime newest = default;
        try { foreach (var f in Directory.EnumerateFiles(AppPaths.Definitions, "*.xml", SearchOption.AllDirectories)) { files++; var t = File.GetLastWriteTime(f); if (t > newest) newest = t; } } catch { }
        _defs.Text = files == 0 ? "None downloaded yet. They tell RayTuned where each table is in a ROM, so it needs them to open one." : $"{files} calibrations, updated {newest:d MMM yyyy}. " + (DefinitionsDownloader.IsOlderSet ? "They're from an older RayTuned that had fewer cars. Update them to get every car it supports now." : "They cover the turbo and non-turbo Subarus from about 2011 on, and the FR-S, 86 and GR86.");
        _defs.Foreground = Ui.B(files == 0 ? "Warn" : "Muted");
        _update.Content = files == 0 ? "Download definitions" : "Update definitions";
        _folders.Children.Clear();
        var own = MainWindow.Library.Folders.Skip(1).ToList();
        if (own.Count > 0) _folders.Children.Add(Ui.Text("Your own folders", "Muted", 11.5, true).With(0, 6, 0, 2));
        foreach (var f in own)
        {
            var d = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var x = new Button { Content = "Remove", ToolTip = "Stops using the folder. The files stay where they are." }; DockPanel.SetDock(x, Dock.Right); d.Children.Add(x);
            d.Children.Add(Ui.Text(f, Directory.Exists(f) ? "Text" : "Warn"));
            x.Click += (_, _) => { Settings.Current.DefinitionFolders.RemoveAll(p => string.Equals(p, f, StringComparison.OrdinalIgnoreCase)); Settings.Current.Save(); MainWindow.ReloadLibraryFolders(); ShowDefinitions(); };
            _folders.Children.Add(d);
        }
    }

    private void AddFolder()
    {
        if (NoDefinitionWindow.PickFolder(_main) is not { } f) return;
        if (!Settings.Current.DefinitionFolders.Contains(f, StringComparer.OrdinalIgnoreCase)) { Settings.Current.DefinitionFolders.Add(f); Settings.Current.Save(); }
        MainWindow.ReloadLibraryFolders();
        ShowDefinitions();
    }

    /// <summary>Downloads the table and logger definitions.</summary>
    public async void UpdateDefinitions()
    {
        if (_updating) return;
        _updating = true;
        _update.IsEnabled = false;
        _bar.Show(true);
        void Step(string s) => Dispatcher.BeginInvoke(() => { if (_updating) { _defsState.Say(s, "Muted"); } });
        try
        {
            var a = await Task.Run(() => DefinitionsDownloader.UpdateAllAsync(onStep: Step));
            var b = await Task.Run(() => DefinitionsDownloader.UpdateLoggersAsync(onStep: Step));
            _updating = false;
            if (a.Problems.Count + b.Problems.Count == 0) { Settings.Current.DefinitionsBehind = false; Settings.Current.DefinitionsChecked = DateTime.UtcNow; Settings.Current.Save(); _main.ShowNewDefinitions(Array.Empty<string>()); }
            var bad = a.Problems.Concat(b.Problems).ToList();
            _defsState.Say($"Updated {a.Calibrations} calibrations and {b.Platforms} logger file{(b.Platforms == 1 ? "" : "s")}." + (bad.Count > 0 ? " These had problems and were left as they were: " + string.Join("; ", bad) : "") + (_main.Tune.Session != null ? " Open your ROM again to use the new ones." : ""), bad.Count > 0 ? "Warn" : "Ok");
        }
        catch (Exception ex)
        {
            _updating = false;
            Journal.Add("Couldn't update the definitions: " + ex.Message);
            _defsState.Say("Couldn't update: " + ex.Message + " The definitions you already have still work.", "Bad");
        }
        finally { _updating = false; _update.IsEnabled = true; _bar.Show(false); ShowDefinitions(); _main.Tune.RefreshEmpty(); _main.HistoryPage.DefinitionsChanged(); }
    }

    // ------------------------------------------------------------ wideband

    private void FillPorts()
    {
        bool was = _loading; _loading = true;
        var want = Settings.Current.WidebandComPort;
        _port.Items.Clear();
        foreach (var p in SerialWidebandReader.Ports()) _port.Items.Add(p);
        if (want != null && !_port.Items.Contains(want)) _port.Items.Add(want);
        _port.SelectedItem = want;
        _loading = was;
    }

    private void SaveWideband()
    {
        if (_loading) return;
        var s = Settings.Current;
        s.AfrSource = _wbAfr.IsChecked == true ? AfrSource.ExternalWideband : AfrSource.Ecu;
        if (_controller.SelectedItem is ComboBoxItem { Tag: string k }) s.WidebandController = k;
        if (_port.SelectedItem is string p) s.WidebandComPort = p;
        if (double.TryParse(_stoich.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var st) && st is > 5 and < 20) s.WidebandStoich = st;
        s.Save();
        _wbPanel.Show(s.AfrSource == AfrSource.ExternalWideband);
        _wbState.Say(_main.Log.Running ? "Used the next time you connect." : "");
    }

    private async void TestWideband()
    {
        var s = Settings.Current;
        void Say(string t, string c) { _wbState.Say(t, c); }
        if (s.WidebandComPort is not { Length: > 0 } port) { Say("Pick the serial port first.", "Warn"); return; }
        if (WidebandControllers.Create(s.WidebandController, s.WidebandStoich) is not { } parser) { Say("RayTuned can't read that controller yet.", "Warn"); return; }
        Say($"Listening on {port}…", "Muted");
        try
        {
            using var r = new SerialWidebandReader(port, s.WidebandBaud, parser);
            r.Start();
            for (int i = 0; i < 30 && !r.Latest.Valid; i++) await Task.Delay(100);
            if (r.Latest is { Valid: true } now) Say($"Reading {now.Afr:0.0} AFR, lambda {now.Lambda:0.00}.", "Ok");
            else Say(r.HasData ? "Something is sending on that port, but not in this controller's format." : "Nothing came in on that port. Is the controller powered and its serial output on?", "Warn");
        }
        catch (Exception ex) { Say($"Couldn't open {port}: {ex.Message}", "Bad"); }
    }

    // ------------------------------------------------------------ the AI helper

    private const string AiTerms = "An AI sends what it reads to the company that runs it. With this on, the chat in RayTuned and any AI app you connect can ask for the open tune's tables, your logs, the car's history and the notes and car details you give it here. What you type in the chat goes there too.\n\n" +
        "RayTuned first takes out VINs, email addresses, and the part of a folder name that has your Windows user name in it. It can't write to the car, and it can't change the tune unless you accept the change.\n\n" +
        "AI makes mistakes, and it sounds just as sure when it does. RayTuned holds its changes to limits, but limits can't tell whether a change is right for your engine. What goes in the car is your call, at your own risk.";

    private void BuildAi(Func<FrameworkElement[], StackPanel> row, Func<string, Action, Button> button)
    {
        _aiOn.Click += (_, _) => TurnAi(_aiOn.IsChecked == true);
        _aiPanel.Children.Add(Ui.Text("Chat with it here", bold: true).With(0, 14, 0, 4));
        _aiPanel.Children.Add(Ui.Text("Runs on Antigravity's command-line program, signed in to your own Google account. RayTuned never sees the account.", "Muted", wrap: true).With(0, 0, 0, 8));
        _aiPanel.Children.Add(row(new FrameworkElement[] { button("Open the chat", () => _main.ShowChat(true)) }));

        _aiPanel.Children.Add(Ui.Text("Or connect your AI app", bold: true).With(0, 18, 0, 6));
        var copy = button("Copy the settings", CopyAiSettings); copy.ToolTip = "For any other AI app that takes MCP servers: paste them into its MCP settings";
        _aiPanel.Children.Add(row(new FrameworkElement[] { button("Add to Antigravity", AddToAntigravity), copy }));
        _aiPanel.Children.Add(_aiSetup.With(0, 8));

        _aiPanel.Children.Add(Ui.Text("Tell it about the car", bold: true).With(0, 16, 0, 6));
        var grid = new Grid();
        foreach (var w in new[] { 112.0, 0, 20, 112, 0 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w), MaxWidth = w == 0 ? 250 : double.PositiveInfinity });
        void Field(string name, string tip, Func<AiCar, string> get, Action<AiCar, string> set)
        {
            int i = _aiCar.Count, r = i / 2, c = i % 2 * 3;
            if (c == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = Ui.Text(name, "Muted"); Grid.SetRow(label, r); Grid.SetColumn(label, c); grid.Children.Add(label);
            var box = new TextBox { MaxLength = 200, Height = 28, ToolTip = tip, Margin = new Thickness(0, 3, 0, 3) }; Grid.SetRow(box, r); Grid.SetColumn(box, c + 1); grid.Children.Add(box);
            box.TextChanged += (_, _) => { if (!_loading) set(Settings.Current.Ai.Car, box.Text); };
            box.LostFocus += (_, _) => { if (!_loading) Settings.Current.Save(); };
            _aiCar.Add((box, get, set));
        }
        Field("Fuel", "Such as 93 octane, 91 octane or E30", c => c.Fuel, (c, v) => c.Fuel = v);
        Field("Intake", "Stock, or the brand and kind", c => c.Intake, (c, v) => c.Intake = v);
        Field("Boost solenoid", "Stock, or 3-port and its brand", c => c.Solenoid, (c, v) => c.Solenoid = v);
        Field("J-pipe", "Stock, or the brand, and whether it has a catalyst", c => c.JPipe, (c, v) => c.JPipe = v);
        Field("Intercooler", "Stock, or the brand and kind", c => c.Intercooler, (c, v) => c.Intercooler = v);
        Field("Injectors", "Stock, or the brand and size", c => c.Injectors, (c, v) => c.Injectors = v);
        Field("Anything else", "Other parts, or anything that isn't right with the car", c => c.Other, (c, v) => c.Other = v);
        _aiPanel.Children.Add(grid);
        _aiWideband.Click += (_, _) => { Settings.Current.Ai.Car.Wideband = _aiWideband.IsChecked == true; Settings.Current.Save(); };
        _aiWideband.ToolTip = "Without one, RayTuned won't let the AI lean the mixture out or change the MAF in boost. The factory sensor can't be trusted there.";
        _aiPanel.Children.Add(_aiWideband.With(0, 8));
        _aiNotesClear.Click += (_, _) => { Settings.Current.Ai.NotesFile = null; Settings.Current.Save(); ShowAi(); };
        _aiPanel.Children.Add(row(new FrameworkElement[] { button("Share a notes file…", PickNotes), _aiNotesClear, _aiNotes }).With(0, 10));
        _aiPanel.Children.Add(Ui.Text("A text file about the car: earlier revisions, what worked and what didn't. The AI can read it, not change it.", "Faint", 12, wrap: true).With(0, 6));

        _aiPanel.Children.Add(Ui.Text("Ask it", bold: true).With(0, 16, 0, 4));
        _aiPanel.Children.Add(Ui.Text("Open the tune the car is running, then ask, for example: \"Look at my newest log and tell me what to change.\" Changes show up here for you to review. It can change tunes for the 2015–2021 WRX. For other cars it can read and explain.", "Muted", wrap: true));
        _main.Ai.Changed += ShowAi;
    }

    private void ShowAi()
    {
        var s = Settings.Current.Ai;
        _aiOn.IsChecked = s.On;
        _aiPanel.Show(s.On);
        if (!s.On) _aiState.Say("");
        else if (_main.Ai.Problem is { } p) _aiState.Say(p, "Warn");
        else _aiState.Say(_main.Ai.Helper.LastAsked is { } t ? $"On. An AI last asked for something at {t:HH:mm}." : "On. No AI has asked for anything yet.", _main.Ai.Helper.LastAsked != null ? "Ok" : "Muted");
        _aiNotes.Text = s.NotesFile is { } f ? File.Exists(f) ? Path.GetFileName(f) : $"{Path.GetFileName(f)} isn't there any more" : "";
        _aiNotes.ToolTip = s.NotesFile;
        _aiNotes.Foreground = Ui.B(s.NotesFile != null && !File.Exists(s.NotesFile) ? "Warn" : "Muted");
        _aiNotesClear.Show(s.NotesFile != null);
    }

    public void ScrollToAi() => Dispatcher.BeginInvoke(() => ScrollToVerticalOffset(_aiOn.TranslatePoint(new Point(0, 0), this).Y + VerticalOffset - 90), System.Windows.Threading.DispatcherPriority.Loaded);

    /// <summary>Turns the AI helper on or off. The first time, it says what's sent and asks.</summary>
    public void TurnAi(bool on)
    {
        var s = Settings.Current.Ai;
        if (on && !s.Agreed)
        {
            if (!Ui.Ask(_main, "Let an AI read your tune?", AiTerms, "Turn it on")) { ShowAi(); return; }
            s.Agreed = true;
        }
        s.On = on;
        Settings.Current.Save();
        _main.Ai.Start();
        ShowAi();
    }

    private static string Exe => AiLink.Exe;

    public void AddToAntigravity()
    {
        var file = AiSetup.AntigravityFile(Home);
        if (!Directory.Exists(Path.Combine(Home, ".gemini"))) { _aiSetup.Say("Antigravity doesn't seem to be set up on this PC. Open it once, then try again.", "Warn"); return; }
        try
        {
            AiSetup.AddTo(file, Exe);
            _aiSetup.Say("Added. Restart Antigravity, or refresh its MCP servers, and raytuned shows up in the list. It asks before it uses a tool unless you tell it not to.", "Ok");
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { _aiSetup.Say($"{e.Message} Use Copy the settings and add them by hand: {file}", "Warn"); }
    }

    private void CopyAiSettings()
    {
        try { Clipboard.SetText(AiSetup.Snippet(Exe)); _aiSetup.Say("Copied. Paste them into your AI app's MCP settings. If it already lists other servers, add just the raytuned part.", "Ok"); }
        catch (System.Runtime.InteropServices.COMException) { _aiSetup.Say("Another program has the clipboard. Try again.", "Warn"); }
    }

    private void PickNotes()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Share notes about this car", Filter = "Text (*.md;*.txt)|*.md;*.txt" };
        if (dlg.ShowDialog(_main) != true) return;
        Settings.Current.Ai.NotesFile = dlg.FileName;
        Settings.Current.Save();
        ShowAi();
    }

    // ------------------------------------------------------------ diagnostics

    private async void ReadIds()
    {
        if (_main.Connection.Session is not { } s) { _idState.Say("Connect to the car first."); return; }
        _idState.Say("Reading…");
        try { using (await _main.Log.PauseAsync("reading identifiers")) _idState.Say(await EcuDiag.ProbeIdsAsync(s.Ecu)); }
        catch (Exception ex) { _idState.Say(ex.Message); }
    }
}
