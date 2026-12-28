using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RayTuned.App;
using RayTuned.App.Hardware;
using RayTuned.Core;

namespace RayTuned.Screens;

/// <summary>
/// Runs the real app off screen on the simulator, walks through every workspace, checks what happens and saves a picture
/// of each. It keeps its data in a folder beside this program, never in the user's own.
/// Usage: RayTuned.Screens --rom=stock.bin --defs=folder [--log=pull.csv] [--subuds=folder] [--out=folder] [--size=1440x860] [--scale=1.5] [--part=edit|live|logs|history|flash|small|ai|chat|beta|brz|docs|docsbrz]
/// The parts don't depend on each other; tests/run-screens.ps1 runs them side by side, each from its own copy.
/// </summary>
public static class Program
{
    private static int _pass, _fail;
    private static string _out = "", _part = "";
    private static double _scale = 1;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == ChatAgent.Argument) return ChatAgent.Serve(args[1..]);
        // "--name=value", so the app doesn't take a path here for a file to open.
        string? Opt(string n) => args.FirstOrDefault(a => a.StartsWith(n + "="))?[(n.Length + 1)..];
        var exe = Path.GetDirectoryName(Environment.ProcessPath)!;
        var data = Path.Combine(exe, "RayTuned");
        if (Directory.Exists(data)) Directory.Delete(data, true);
        File.WriteAllText(Path.Combine(exe, AppPaths.PortableMarker), "");
        Directory.CreateDirectory(data);
        if (!AppPaths.IsPortable || !AppPaths.DataRoot.StartsWith(exe, StringComparison.OrdinalIgnoreCase)) { Console.WriteLine("Refusing to run: this would use your own data folder."); return 2; }

        _part = Opt("--part") ?? "";
        _scale = double.Parse(Opt("--scale") ?? "1", CultureInfo.InvariantCulture);
        // An enlarged picture gets text that isn't fitted to the pixels of this screen, so it looks the same whatever the screen's scale is.
        if (_scale != 1) EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((w, _) => TextOptions.SetTextFormattingMode((Window)w, TextFormattingMode.Ideal)));
        _out = Path.GetFullPath(Opt("--out") ?? Path.Combine(exe, "shots"));
        Directory.CreateDirectory(_out);
        if (Opt("--defs") is { } defs) if (_part.StartsWith("docs")) Docs.Install(defs); else CopyAll(defs, Path.Combine(AppPaths.Definitions, "test"));
        if (Opt("--subuds") is { } sub) CopyAll(sub, AppPaths.SubUds);
        string? log = null;
        if (Opt("--log") is { } l) { log = Path.Combine(AppPaths.Logs, Path.GetFileName(l)); File.Copy(l, log); }
        string? rom = null;
        if (Opt("--rom") is { } r) { rom = Path.Combine(exe, "RayTuned", "stock_rom.bin"); File.Copy(r, rom); }
        var size = (Opt("--size") ?? "1440x860").Split('x').Select(double.Parse).ToArray();

        Settings.Current.RiskAccepted = true;
        AlarmService.Silent = true;
        AiLink.Exe = Path.Combine(exe, "RayTuned.exe");
        Settings.Current.CheckDefinitions = Settings.Current.CheckUpdates = false;
        Settings.Current.WindowWidth = size[0]; Settings.Current.WindowHeight = size[1];
        App.App.BeforeShow = m => { m.WindowStartupLocation = WindowStartupLocation.Manual; m.Left = -20000; m.Top = 0; m.ShowActivated = false; m.ShowInTaskbar = false; };
        // Runs before the app's own handler, which would stop on a message box nobody can see.
        Dispatcher.CurrentDispatcher.UnhandledExceptionFilter += (_, e) => { Check(false, "no crash: " + e.Exception); Console.Out.Flush(); Environment.Exit(1); };
        var app = new App.App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Dispatcher.BeginInvoke(async () =>
        {
            try { await Run((MainWindow)app.MainWindow, rom, log); }
            catch (Exception e) { Check(false, "run finished: " + e); }
            app.Shutdown();
        }, DispatcherPriority.ApplicationIdle);
        app.Run();
        Console.WriteLine($"{_pass} passed, {_fail} failed. Pictures in {_out}");
        return _fail == 0 ? 0 : 1;
    }

    private static void CopyAll(string from, string to) { Directory.CreateDirectory(to); foreach (var f in Directory.EnumerateFiles(from, "*.xml", SearchOption.AllDirectories)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true); }

    internal static void Check(bool ok, string what) { if (ok) _pass++; else _fail++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}"); }

    internal static async Task Until(Func<bool> done, string what, double seconds = 20)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < end) await Task.Delay(40);
        Check(done(), what);
    }

    internal static async Task Shot(Window w, string name, Rect? part = null)
    {
        await Task.Delay(120);
        await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        w.UpdateLayout();
        var v = (FrameworkElement)w.Content;
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(v.ActualWidth * _scale), (int)Math.Ceiling(v.ActualHeight * _scale), 96 * _scale, 96 * _scale, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        // The viewbox is set by hand: left alone, anything that sticks out past the window's edge shifts the whole picture.
        var all = new Rect(v.RenderSize);
        using (var dc = back.RenderOpen()) { dc.DrawRectangle(w.Background, null, all); dc.DrawRectangle(new VisualBrush(v) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = all }, null, all); }
        bmp.Render(back);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(part is { } p ? new CroppedBitmap(bmp, new Int32Rect((int)(p.X * _scale), (int)(p.Y * _scale), (int)(p.Width * _scale), (int)(p.Height * _scale))) : bmp));
        using var f = File.Create(Path.Combine(_out, name + ".png"));
        enc.Save(f);
    }

    internal static async Task ShotDialog(Window d, string name)
    {
        d.WindowStartupLocation = WindowStartupLocation.Manual; d.Left = -20000; d.Top = 0; d.ShowActivated = false;
        d.Show();
        await Shot(d, name);
        d.Close();
    }

    internal static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var x in Find<T>(c)) yield return x;
        }
    }

    internal static Button? ButtonNamed(DependencyObject root, string text) => Find<Button>(root).FirstOrDefault(b => b.IsVisible && (b.Content as string)?.StartsWith(text) == true);
    internal static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private static bool Part(string name) => _part.Length == 0 || _part == name;

    private static async Task Run(MainWindow main, string? rom, string? log)
    {
        if (_part == "docs") { await Docs.Run(main, rom!); return; }
        if (_part == "docsbrz") { await Docs.Brz(main, rom!); return; }
        if (Part("edit")) await Empty(main);
        if (rom == null) return;
        await main.OpenRomAsync(rom);
        Check(main.Tune.Session != null, "the ROM opens with its definition");
        if (main.Tune.Session is not { } session) return;
        var doc = session.Doc;
        if (_part == "brz") { await Brz(main, doc); return; }
        if (_part is "brzfeatures" or "brzauto") { await Maps.Brz(main, doc, rom); return; }
        if (_part == "ai") { await Ai.Run(main, doc); return; }
        if (_part == "maps") { await Maps.Run(main, doc, rom); return; }
        if (_part == "launch") { await Maps.Launch(main, doc, rom); return; }
        if (_part == "rolling") { await Maps.Rolling(main, doc, rom); return; }
        if (_part == "flex") { await Maps.Flex(main, doc, rom); return; }
        if (_part == "cvt") { await Maps.Cvt(main, doc, rom); return; }
        if (_part == "gears") { await Maps.Gears(main, doc, rom); return; }
        if (_part == "light") { await Maps.Light(main, doc, rom); return; }
        if (_part == "pops") { await Maps.Pops(main, doc, rom); return; }
        if (_part == "old") { await Beta.Note(main, rom); await Maps.Older(main, doc, rom); return; }
        if (_part == "chat") { await Chat.Run(main, doc, log); return; }
        if (_part == "whole") { await Whole.Run(main, doc, rom); return; }
        if (_part == "beta") { await Beta.Run(main, rom); return; }
        if (_part == "sisters") { await (doc.Status.CalId!.StartsWith("LG7") ? Beta.NotYet(main, rom) : Beta.Note(main, rom)); return; }
        _ign = doc.Definition.Tables.First(t => t.Name.StartsWith("Primary Ignition")).Name;
        // A tune with timing pulled in 25 cells, for every part to work on.
        var t = doc.Table(_ign)!;
        if (Part("edit")) await Edit(main, doc, t, rom);
        else doc.SetValues(t, TableTools.Add(t, doc.Values(t), new CellRange(4, 6, 8, 10), -1.4), "test");
        var file = Path.Combine(AppPaths.DataRoot, "my_tune.bin");
        File.WriteAllBytes(file, doc.BuildTune());
        if (Part("edit")) await Compare(main, doc, rom);
        if (_part == "small") await Small(main);
        if (Part("logs")) await Logs(main);
        if (Part("history")) await History(main, doc, t);
        if (Part("live") || Part("flash"))
        {
            SimulatedDrive.StartAt = 13;
            main.SelectSimulator();
            await main.ConnectAsync();
            Check(main.Connection.IsConnected && main.Connection.Simulated, "the simulator connects and is marked as one");
            await Until(() => main.Log.Buffer?.RowCount > 20, "live data arrives on its own");
        }
        if (Part("live")) await Live(main, doc, t, log);
        if (Part("flash")) await Flash(main, rom, file);
        while (doc.CanUndo) doc.Undo();
        doc.MarkSaved();
        main.Close();
        Check(!Application.Current.Windows.OfType<MainWindow>().Any(), "the app closes");
    }

    private static string _ign = "";
    private const string Maf = "MAF Sensor Scaling";

    private static async Task Empty(MainWindow main)
    {
        await Shot(main, "01-start");
        main.Go("live"); await Shot(main, "02-live-not-connected");
        main.Go("flash"); await Shot(main, "03-flash-not-connected");
        main.Go("options"); await Shot(main, "04-options");
        main.Options.ScrollToEnd(); await Shot(main, "04-options-about");
        Check(TextWindow.Read("LICENSE").Contains("GNU GENERAL PUBLIC LICENSE") && TextWindow.Read("LICENSE").Contains("END OF TERMS AND CONDITIONS"), "the whole license is inside the program");
        Check(TextWindow.Read("THIRD-PARTY-NOTICES.txt").Contains("github.com/miikasyvanen/FastECU-kernels/tree/"), "the notices say where the SH7058 program's source is");
        Check(new[] { "License", "Credits and sources", "RayTuned's source code" }.All(x => ButtonNamed(main.Options, x) != null), "Options shows the license, the credits and the source");
        await ShotDialog(new TextWindow(main, "License: GNU GPL version 3", "LICENSE"), "04-license");
        await ShotDialog(new TextWindow(main, "Credits and sources", "THIRD-PARTY-NOTICES.txt"), "04-credits");
        main.Options.ScrollToTop();
        main.Go("logs"); await Shot(main, "05-logs");
        main.Go("codes"); await Shot(main, "06-codes");
        main.Go("tune");
    }

    private static async Task Edit(MainWindow main, TuneDocument doc, RomTable t, string rom)
    {
        var tune = main.Tune;
        await Shot(main, "10-rom-open");
        var fuel = doc.Definition.Tables.First(t => t.Name.StartsWith("Primary Open Loop Fueling")).Name;
        var ed = tune.OpenTable(_ign)!;
        await Shot(main, "11-table");
        ed.Select(4, 6, 8, 10);
        var before = doc.Values(t);
        doc.SetValues(t, TableTools.Add(t, before, ed.Selection, -1.4), "test");
        Check(doc.HasUnsavedEdits && doc.CanUndo, "an edit marks the tune changed and can be undone");
        await Shot(main, "12-table-edited");
        Find<RadioButton>(ed).First(b => (b.Content as string) == "Difference").IsChecked = true;
        await Shot(main, "13-difference");
        Find<RadioButton>(ed).First(b => (b.Content as string) == "Tune").IsChecked = true;
        await Task.Delay(500);
        Check(tune.ChangedCount == 1, "the table list counts one changed table");
        tune.OpenTable(fuel); await Shot(main, "14-fuel");
        tune.OpenTable(Maf); await Shot(main, "15-maf");
        var sw = doc.Definition.Tables.FirstOrDefault(doc.IsSwitch)?.Name;
        if (sw != null) { tune.OpenTable(sw); await Shot(main, "16-switch"); }

        // every table opens, or says why not
        int opened = 0, refused = 0;
        foreach (var name in doc.Definition.Tables.Select(x => x.Name).Distinct())
        {
            var e = new TableEditor(tune.Session!, name);
            if (e.Table != null || e.Switch != null) opened++; else { refused++; if (doc.TableError(name) is null) Check(false, $"{name} gives a reason for not opening"); }
        }
        Check(opened > 0 && refused < opened / 20, $"every table opens ({opened} open, {refused} explained)");

        // a table in its own window
        tune.OpenTable(Maf);
        var popped = tune.OpenTable(_ign)!;
        Click((Button)popped.FindName("BtnPop"));
        await Task.Delay(300);
        var own = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Content == popped);
        Check(own != null, "a table opens in its own window");
        if (own != null) { own.Left = -20000; await Shot(own, "18-own-window"); own.Close(); }
        Check(tune.OpenTable(_ign) != null, "and goes back to a tab");
    }

    private static async Task Compare(MainWindow main, TuneDocument doc, string rom)
    {
        var tune = main.Tune;
        var stock = File.ReadAllBytes(rom);
        Check(stock.AsSpan().SequenceEqual(doc.Stock), "the factory file is untouched");
        await main.CompareWithAsync(rom);
        await Shot(main, "17-compare");
        tune.CloseActive();
        foreach (var n in new[] { "Requested Torque (Drive Mode 1, Default)", "Requested Torque (Drive Mode 2, Sport)" })
            if (doc.Table(n) is { } torque) doc.SetValues(torque, TableTools.Add(torque, doc.Values(torque), new CellRange(8, 8, 9, 9), -10), "test");
        var warnings = TuneChecks.Run(doc);
        Check(warnings.Count == 1 && warnings[0].Contains("Monitor"), "saving warns about torque tables that no longer match their Monitor copies");
        await ShotDialog(new SaveTuneWindow(doc, warnings), "19-save");
        while (warnings.Count > 0 && doc.Undo() != null) warnings = TuneChecks.Run(doc);
        await ShotDialog(new SaveChangesWindow("my_tune.bin"), "19-unsaved-changes");

    }

    /// <summary>The smallest window the app allows.</summary>
    private static async Task Small(MainWindow main)
    {
        await Shot(main, "60-small-start");
        main.Tune.OpenTable(_ign); await Shot(main, "61-small-table");
        main.Tune.OpenTable(Maf); await Shot(main, "62-small-maf");
        main.SelectSimulator();
        await main.ConnectAsync();
        await Until(() => main.Log.Buffer?.RowCount > 60, "live data arrives in a small window");
        await Shot(main, "63-small-live-table");
        main.Go("live"); await Task.Delay(400); await Shot(main, "64-small-live");
        // A tuned car matched another way, and one that couldn't be: the longest texts that line gets.
        var match = typeof(LogSession).GetProperty(nameof(LogSession.Match))!;
        var was = main.Log.Match;
        var changed = typeof(LogSession).GetField("Changed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        void Show(EcuMatch m) { match.SetValue(main.Log, m); ((Action?)changed.GetValue(main.Log))?.Invoke(); }
        Show(new EcuMatch(EcuMatchKind.Calibration, "CD29B07107")); await Task.Delay(300); await Shot(main, "64-small-live-matched");
        Show(new EcuMatch(EcuMatchKind.Unsure, null)); await Task.Delay(300); await Shot(main, "64-small-live-unsure");
        Show(new EcuMatch(EcuMatchKind.None, null)); await Task.Delay(300); await Shot(main, "64-small-live-none");
        Show(was);
        main.Go("flash"); await Task.Delay(700); await Shot(main, "65-small-flash");
        await main.Logs.OpenAsync(Directory.EnumerateFiles(AppPaths.Logs, "*.csv").First());
        main.Go("logs"); await Shot(main, "66-small-logs");
        main.Go("options"); await Shot(main, "67-small-options");
    }

    private static async Task Live(MainWindow main, TuneDocument doc, RomTable t, string? log)
    {
        var tune = main.Tune;
        main.Log.StartRecording();
        Check(main.Log.Recording, "recording starts");
        main.Go("live");
        await Until(() => main.Log.Buffer!.RowCount > 0 && Enumerable.Range(0, main.Log.Buffer.RowCount).Any(i => main.Log.Buffer.Get("fbkc", i) < -1), "the simulated pull shows knock", 60);
        await Until(() => main.Alarms.History.Any(a => a.Kind == AlarmKind.Knock), "the knock alarm goes off");
        Check(main.Alarms.Banner.IsVisible, "its banner is up on the live screen");
        await Shot(main, "20a-live-alarm");
        main.Log.MarkNow();
        await Task.Delay(1500);
        await Shot(main, "20-live");
        await ShotDialog(new AlarmsWindow(Settings.Current.Alarms), "20b-alarms");
        Check(!main.Log.Catalog.Any(EthanolChannels.Is), "a tune without flex fuel has no ethanol channels");
        main.Go("tune");
        var live = tune.OpenTable(_ign)!;
        await Until(() => live.SamplesInTable > 50, "live samples land in the open table");
        await Task.Delay(2500);
        await Shot(main, "21-live-on-table");
        tune.OpenTable(Maf); await Task.Delay(1200); await Shot(main, "22-live-on-maf");
        // The default channels are enough for the boost and cam tables too: both follow the engine without picking anything.
        foreach (var (start, role, shot) in new[] { ("Intake Cam Target 2B", "inCam", "22a-live-on-cam"), ("Exhaust Cam Target 2B", "exCam", ""), ("Target Boost", "boost", "22b-live-on-boost") })
            if (doc.Definition.Tables.FirstOrDefault(x => x.Name.StartsWith(start)) is { } def)
            {
                var ed = tune.OpenTable(def.Name)!;
                await Until(() => ed.SamplesInTable > 50, $"live samples land in {start}");
                Check(ed.Overlay.Role == role, $"{start} shows the logged {role} by itself");
                await Task.Delay(500);
                if (shot != "") await Shot(main, shot);
            }
        await ShotDialog(new ChannelPickerWindow(main.Log.Catalog, LogSession.Selected(main.Log.Catalog).Select(p => p.Id), LogSession.Automatic(main.Log.Catalog).Select(p => p.Id).ToList()), "23-channels");
        main.Log.StopRecording();
        Check(main.Log.LastPath is { } p1 && File.Exists(p1), "the log is saved");
        Check(LogMeta.ForCsv(main.Log.LastPath!)!.Markers is var ms && ms.Any(m => m.Alarm && m.Text.StartsWith("Knock")) && ms.Any(m => m.Text == "Marker 1"), "the alarm and the marker made by hand are kept with it");

        main.Go("codes");
        await main.Codes.ReadAsync();
        await Shot(main, "24-codes");
        await Until(() => main.Log.Running, "live data resumes after reading codes");

        // ---- the saved log
        main.Go("logs");
        await main.Logs.OpenAsync(log ?? main.Log.LastPath!);
        await Shot(main, "30-log-checks");
        var tabs = Find<TabControl>(main.Logs).First();
        tabs.SelectedIndex = 1; await Shot(main, "31-log-chart");
        tabs.SelectedIndex = 2; await Shot(main, "32-log-pulls");
        tabs.SelectedIndex = tabs.Items.Count - 1; await Shot(main, "33-log-stats");
        main.UseLogOnTables(main.Log.LastPath!);
        var logged = tune.OpenTable(_ign)!;
        await Task.Delay(600);
        Check(logged.SamplesInTable > 0, "a saved log lands in the table");
        await Shot(main, "34-log-on-table");
        if (logged.Suggestion?.HasChanges == true)
        {
            var was = doc.Values(t);
            logged.ApplySuggestions(false);
            await Task.Delay(400);
            var now = doc.Values(t);
            Check(was.Zip(now).Any(x => x.First != x.Second), "applying suggestions changes the table");
            Check(logged.Suggestion?.HasChanges != true, "the same suggestions aren't offered twice");
            doc.Undo();
            await Task.Delay(400);
            Check(logged.Suggestion?.HasChanges == true, "undo offers them again");
        }
        else Check(false, "the simulated log gives ignition suggestions");
        tune.Session!.UseLog(null);
    }

    /// <summary>Saves a tune three times, then finds, compares and reopens the versions.</summary>
    private static async Task History(MainWindow main, TuneDocument doc, RomTable t)
    {
        main.Go("history"); await Shot(main, "100-history-empty");
        var file = doc.FilePath = Path.Combine(AppPaths.DataRoot, "wrx_93_v1.bin");
        File.WriteAllBytes(file, doc.BuildTune());
        void Change(int row, double by) => doc.SetValues(t, TableTools.Add(t, doc.Values(t), new CellRange(row, 6, row + 1, 9), by), "test");
        Change(3, -0.7); Check(main.SaveTune(false), "the tune saves");
        var first = doc.BuildTune();
        Change(9, -1.1); var maf = doc.Table(Maf)!; doc.SetValues(maf, new[] { (20, doc.Values(maf)[20] * 1.02) }, "test");
        Check(main.SaveTune(false), "and again after more changes");
        main.History.Add(HistoryKind.Read, doc.Stock, "backup.bin", "2016 Subaru WRX", "JF1VA1A60G9812345", when: DateTime.Now.AddDays(-2));
        main.History.Add(HistoryKind.Written, first, "wrx_93_v1.bin", "2016 Subaru WRX", "JF1VA1A60G9812345", note: "Two pulls in 3rd, no knock. Trims at -4 % around 2.1 V.", when: DateTime.Now.AddMinutes(1));
        main.Go("tune"); main.Go("history");
        await Until(() => main.History.Cars().Single().Entries.All(e => e.Changes != null), "what changed is worked out for each");
        await Task.Delay(300);
        var list = Find<ListBox>(main.HistoryPage).First();
        Check(list.Items.Count == 4, $"saves, the read and the write are one car's history ({list.Items.Count})");
        await Shot(main, "101-history-written");
        list.SelectedIndex = 1; await Shot(main, "102-history-saved");
        Check(Find<TextBlock>(main.HistoryPage).Any(x => x.IsVisible && x.Text.StartsWith("2 tables changed from the save before it")), "the second save shows only what's new in it");
        var note = Find<TextBox>(main.HistoryPage).First(); note.Text = "Less timing up top"; list.SelectedIndex = 2; await Task.Delay(200);
        Check(main.History.Cars()[0].Entries[1].Note == "Less timing up top", "a note is kept when another entry is picked");
        Click(ButtonNamed(main.HistoryPage, "Compare with the open tune")!);
        await Until(() => main.Current == "tune" && Find<TextBlock>(main.Tune).Any(x => x.Text.StartsWith("Compare with wrx_93_v1 from")), "an old version compares with the open tune");
        await Shot(main, "103-history-compare");
        main.Go("history"); await Task.Delay(200);
        Click(ButtonNamed(main.HistoryPage, "Open this version")!);
        await Until(() => main.Tune.Session != null && main.Tune.Session.Doc != doc, "an old version opens");
        Check(main.Tune.Session!.Doc.BuildTune().SequenceEqual(first) && !File.Exists(main.Tune.Session.Doc.FilePath) && File.Exists(file), "it's exactly that version, and it has no file until it's saved");
        await ShotDialog(new SaveTuneWindow(main.Tune.Session.Doc, Array.Empty<string>()), "104-save-note");
        main.ShowNewDefinitions(new[] { "FA24DIT_RomRaider.xml", "H4NA_RomRaider.xml" });
        main.Go("options"); await Shot(main, "105-new-definitions");
    }

    /// <summary>A made-up drive: a launch from a stop, cruising, then two full-throttle pulls, the second quicker and on more boost.</summary>
    private static string MadeUpDrive(double extraBoost, bool cobb)
    {
        var s = new System.Text.StringBuilder(cobb
            ? "Time (sec),AF Correction 1 (%),AF Learning 1 (%),AF Sens 1 Ratio (AFR),Accel Position (%),Boost (psi),Calculated Load (g/rev),Comm Fuel Final (AFR),Coolant Temp (F),Dyn Adv Mult (DAM),Feedback Knock (\u00B0),Fine Knock Learn (\u00B0),Ignition Timing (\u00B0),Intake Temp (F),MAF (g/s),MAF Volts (V),RPM (RPM),Target Boost Final Rel SL (psi),Throttle Pos (%),Vehicle Speed (mph),Wastegate Duty (%),AP Info:[AP3-SUB-004 v1.7.4.0-17408][2018 USDM WRX MT COBB Custom Features Gen1][Reflash: Stage 1 93 v400]\n"
            : "Time (msec),Short Term Fuel Trim (%),Long Term Fuel Trim (%),Air/Fuel Ratio (AFR),Accelerator Pedal (%),Boost (psi),Engine Load (g/rev),Commanded AFR (AFR),Coolant Temp (F),Knock Learning (DAM) (DAM),Feedback Knock Correction (degrees),Fine Learning Knock Correction (degrees),Ignition Timing (degrees),Intake Air Temp (F),Mass Airflow (g/s),MAF Sensor Voltage (V),Engine Speed (rpm),Target Boost (psi),Throttle Position (%),Vehicle Speed (mph),Wastegate Duty (%)\n");
        var rnd = new Random(7);
        double W(double x) => (rnd.NextDouble() - 0.5) * x;
        for (int i = 0; i <= 2400; i++)
        {
            double t = i * 0.05, speed, rpm, pedal, boost, load, knock = 0;
            double Pull(double u, double rate, double extra) { rpm = 2500 + rate * u; pedal = 100; double k = Math.Clamp((rpm - 2500) / 1300, 0, 1); boost = -2 + (17.5 + extra) * k - Math.Max(0, rpm - 5500) / 1500 * 3; return rpm; }
            if (t < 5) (speed, rpm, pedal, boost, load) = (0, 850 + W(30), 0, -10, 0.25);
            else if (t < 19) { double u = t - 5; speed = 108 * (1 - Math.Exp(-u / 8.5)); int gear = speed < 32 ? 1 : speed < 56 ? 2 : speed < 80 ? 3 : 4; rpm = Math.Min(6600, speed * new[] { 0, 205, 118, 82, 62 }[gear]) + 300; pedal = 96; boost = 13 + W(0.5); load = 2.2; }
            else if (t < 45) (speed, rpm, pedal, boost, load) = (60, 2400 + 200 * Math.Sin(t), 18, -6 + W(1), 0.6);
            else if (t < 51.6) { Pull(t - 45, 620, extraBoost); load = 0.7 + boost * 0.11; speed = rpm / 62; knock = rpm is > 4300 and < 4700 ? -1.4 : 0; }
            else if (t < 75) (speed, rpm, pedal, boost, load) = (55, 2300 + 150 * Math.Sin(t), 15, -7 + W(1), 0.5);
            else if (t < 81) { Pull(t - 75, 690, extraBoost + 1.4); load = 0.7 + boost * 0.11; speed = rpm / 62; }
            else (speed, rpm, pedal, boost, load) = (45, 2000 + 100 * Math.Sin(t), 12, -8 + W(1), 0.45);
            bool wot = pedal > 90;
            double maf = load * rpm / 60, afr = wot ? 11.3 + W(0.2) : 14.7 + W(0.5);
            var v = new[] { cobb ? t : i * 50, wot ? 0 : 2 + W(4), 1.6, afr, pedal, boost + W(0.2), load, wot ? 11.1 : 14.7, 196, 1, knock, 0, wot ? 14 + (rpm - 2500) / 450 + W(0.4) : 32, 88 + W(1), maf, 1 + Math.Pow(maf / 330, 0.55) * 3.4, rpm, wot ? 16 + extraBoost : 0, wot ? 78 : pedal * 0.7, Math.Round(speed), wot ? 48 + W(3) : 0 };
            s.Append(string.Join(",", v.Select(x => x.ToString("0.###", CultureInfo.InvariantCulture)))).Append(cobb ? ",0\n" : "\n");
        }
        return s.ToString();
    }

    /// <summary>Comparing, scatter, markers, math channels and times, on made-up drives.</summary>
    private static async Task Logs(MainWindow main)
    {
        var mine = Path.Combine(AppPaths.Logs, "raytuned_2026-12-20_18-04-11.csv");
        File.WriteAllText(mine, MadeUpDrive(0, false));
        // Compressed, the way newer Accessports keep them.
        string cobb = Path.Combine(AppPaths.DataRoot, "datalog4.csv.gz"), cut = Path.Combine(AppPaths.DataRoot, "datalog5.csv.gz");
        using (var z = new System.IO.Compression.GZipStream(File.Create(cobb), System.IO.Compression.CompressionLevel.Optimal)) z.Write(System.Text.Encoding.Latin1.GetBytes(MadeUpDrive(1.2, true)));
        File.WriteAllBytes(cut, File.ReadAllBytes(cobb)[..^2000]);
        LogMeta.SaveMarkers(mine, new[] { new LogMarker(47.6, "Knock: -1.4\u00B0 at 4,300 rpm", true), new LogMarker(75, "Second pull, 3rd gear") });
        main.Go("logs");
        await main.Logs.OpenAsync(mine);
        var tabs = Find<TabControl>(main.Logs).First();
        TabItem Tab(string name) { var x = tabs.Items.Cast<TabItem>().First(i => (string)i.Header == name); tabs.SelectedItem = x; return x; }
        Tab("Chart"); await Shot(main, "80-chart-markers");
        Check(Find<ListBoxItem>(main.Logs).Count(i => i.ToolTip as string is "Second pull, 3rd gear") == 1, "markers are listed beside the chart");
        Tab("Pulls and power"); await Shot(main, "81-pulls-times");
        Check(Find<TextBlock>(main.Logs).Any(x => x.Text == "0 to 60 mph"), "the run from a stop is timed");
        Tab("Compare"); await Task.Delay(200);
        var pick = Find<ComboBox>(main.Logs).Where(c => c.IsVisible).ToList(); pick[0].SelectedIndex = pick[0].Items.Count - 3; pick[2].SelectedIndex = pick[2].Items.Count - 2;
        await Shot(main, "82-compare-pulls");
        Check(Find<TextBlock>(main.Logs).Any(x => x.Text.StartsWith("B was") && x.Text.EndsWith("quicker.")), "it says which pull was quicker");
        await main.Logs.CompareWithAsync(cobb); pick[0].SelectedIndex = pick[2].SelectedIndex = pick[0].Items.Count - 2; await Shot(main, "83-compare-cobb");
        var by = Find<ComboBox>(main.Logs).First(c => c.IsVisible && c.Items.Contains("Engine speed")); by.SelectedIndex = 1; await Shot(main, "84-compare-time"); by.SelectedIndex = 0;
        Tab("Scatter"); await Shot(main, "85-scatter");
        var combos = Find<ComboBox>(main.Logs).Where(c => c.IsVisible).ToList();
        void Pick(ComboBox c, string starts) => c.SelectedItem = c.Items.Cast<ComboBoxItem>().First(i => ((string)i.Content).StartsWith(starts));
        Pick(combos[0], "Total fuel trim"); Pick(combos[1], "MAF Sensor Voltage"); Pick(combos[2], "Engine Speed"); await Shot(main, "86-scatter-colour");
        await ShotDialog(new MathWindow(Settings.Current.MathChannels, LoggedData.Load(mine)), "87-math");
        await main.Logs.OpenAsync(cobb); Tab("Checks"); await Shot(main, "88-cobb-checks");
        Check(Find<TextBlock>(main.Logs).Any(x => x.Text.Contains("COBB Accessport") && x.Text.Contains("2018 USDM WRX MT") && x.Text.Contains("Stage 1 93 v400")), "a COBB log says which car and map it's from");
        Tab("Statistics"); await Shot(main, "89-stats-math");
        Check(!Find<TextBlock>(main.Logs).Any(x => x.Text.Contains("cut short")), "a whole compressed log isn't called cut short");
        await main.Logs.OpenAsync(cut); await Shot(main, "89-cut-short");
        Check(Find<TextBlock>(main.Logs).Any(x => x.Text.Contains("the file was cut short")), "a compressed log that ends too early opens, and says so");
        main.UseLogOnTables(cobb);
        var on = main.Tune.OpenTable(_ign)!;
        await Task.Delay(500);
        Check(on.SamplesInTable > 200, $"a COBB log lands in the open table ({on.SamplesInTable} samples)");
        await Shot(main, "90-cobb-on-table");
        main.Tune.Session!.UseLog(null);
    }

    /// <summary>An FR-S / BRZ / 86 from start to finish: open, edit, connect, read the car, write.</summary>
    private static async Task Brz(MainWindow main, TuneDocument doc)
    {
        var name = doc.Definition.Tables.Select(x => x.Name).First(n => n.StartsWith("Base Timing") && doc.Table(n) is { Rows: > 8, Cols: > 8 });
        var t = doc.Table(name)!;
        var ed = main.Tune.OpenTable(name)!;
        doc.SetValues(t, TableTools.Add(t, doc.Values(t), new CellRange(3, 3, 6, 7), -1), "test");
        ed.Select(3, 3, 6, 7);
        await Shot(main, "70-brz-table");
        var dtc = doc.Definition.Tables.First(doc.IsSwitch).Name;
        main.Tune.OpenTable(dtc); await Shot(main, "74-brz-switch");
        int refused = doc.Definition.Tables.Count(x => doc.IsSwitch(x) ? doc.Switch(x.Name) == null : doc.Table(x.Name) == null);
        Check(refused == 0, $"every BRZ table and switch opens ({doc.Definition.Tables.Count}, {refused} refused)");
        main.Tune.OpenTable(name);
        var file = Path.Combine(AppPaths.DataRoot, "my_brz_tune.bin");
        File.WriteAllBytes(file, doc.BuildTune());

        main.SelectSimulator();
        await main.ConnectAsync();
        Check(main.Connection.Info?.Layout == RomLayout.Sh72531, "the simulator becomes a BRZ while a BRZ ROM is open");
        await Until(() => main.Log.Buffer?.RowCount > 20, "live data arrives from the BRZ");
        Check(!main.Log.Params.Any(p => p.Name.Contains("Boost")), "no boost channels on a car without a turbo");
        main.Go("live"); await Task.Delay(500); await Shot(main, "71-brz-live");
        main.Go("flash"); await Task.Delay(700);
        Click(ButtonNamed(main.Flash, "Turn the engine off")!);
        await Task.Delay(400);
        main.Flash.UseFile(file);
        Click(ButtonNamed(main.Flash, "Read from the car")!);
        await Until(() => Find<TextBlock>(main.Flash).Any(x => x.Text.Contains("_simulated_")), "the BRZ's ROM is read and saved", 90);
        var backup = Directory.EnumerateFiles(Path.Combine(AppPaths.DataRoot, "backups"), "ZA1*.bin").Single();
        Check(File.ReadAllBytes(backup).AsSpan(0x8000, 0x137F00).SequenceEqual(doc.Stock.AsSpan(0x8000, 0x137F00)), "the backup matches the ROM in the car");
        await Shot(main, "72-brz-ready");
        var write = ButtonNamed(main.Flash, "Write to the car")!;
        Check(write.IsEnabled, "a BRZ tune can be written");
        var press = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        press.Tick += (_, _) => { foreach (Window x in Application.Current.Windows) if (x is AskWindow && ButtonNamed(x, "Erase") is { } b) { press.Stop(); Click(b); return; } };
        press.Start();
        Click(write);
        await Until(() => main.Connection.Writing, "the BRZ write starts after confirming");
        await Until(() => !main.Connection.Writing, "the BRZ write finishes", 120);
        await Shot(main, "73-brz-done");
        Check(Find<TextBlock>(main.Flash).Any(x => x.Text.StartsWith("Finished. This was the simulator")), "it says the BRZ write finished");
        while (doc.CanUndo) doc.Undo();
        doc.MarkSaved();
        main.Close();
    }

    private static async Task Flash(MainWindow main, string rom, string file)
    {
        main.Flash.LoadBackupFile(rom);
        main.Flash.UseFile(file);
        main.Go("flash");
        await Task.Delay(900);
        await Shot(main, "39-flash-engine-running");
        var write = ButtonNamed(main.Flash, "Write to the car")!;
        Check(!write.IsEnabled, "a running engine blocks the write");
        Click(ButtonNamed(main.Flash, "Turn the engine off")!);
        await Until(() => write.IsEnabled, "turning it off clears the last check", 5);
        await Shot(main, "40-flash-ready");
        Check(write.IsEnabled, "a matching tune, backup and healthy battery allow the write");

        // A tune with a lot changed: the checks name it, and still leave the choice to the tuner.
        var doc = main.Tune.Session!.Doc;
        var hot = new TuneDocument(rom, File.ReadAllBytes(rom), doc.Definition);
        var ign = hot.Table(_ign)!;
        hot.SetValues(ign, TableTools.Add(ign, hot.Values(ign), new CellRange(6, ign.Cols - 3, 12, ign.Cols - 1), 5), "test");
        hot.SetValues(hot.Table("Rev Limit RPM")!, new[] { (0, 7200.0) }, "test");
        hot.SetValues(hot.Table("Target Boost")!, hot.Values(hot.Table("Target Boost")!).Select((v, i) => (i, v > 10 ? v + 8 : v)).ToList(), "test");
        var hotFile = Path.Combine(AppPaths.DataRoot, "my_hot_tune.bin");
        File.WriteAllBytes(hotFile, hot.BuildTune());
        main.Flash.UseFile(hotFile);
        await Until(() => Find<TextBlock>(main.Flash).Any(x => x.Text.Contains("more timing than before")), "the tune checks name added timing", 10);
        await Task.Delay(300);
        await Shot(main, "40b-flash-warnings");
        Check(write.IsEnabled && Find<TextBlock>(main.Flash).Any(x => x.Text.Contains("can't read more than")), "boost past the sensor is named too, and none of it blocks the write");

        main.Flash.UseFile(file);
        await Until(() => Find<TextBlock>(main.Flash).Any(x => x.Text.StartsWith("No large change")), "a mild tune gets a quiet check", 10);
        Click(ButtonNamed(main.Flash, "Test write")!);
        await Until(() => main.Connection.Writing, "the test write starts");
        await Until(() => !main.Connection.Writing, "the test write finishes", 60);
        await Task.Delay(300);
        await Shot(main, "40c-flash-tested");
        Check(Find<TextBlock>(main.Flash).Any(x => x.Text.StartsWith("The test passed")) && main.Connection.State == ConnState.Disconnected, "the test write passes, says nothing was changed, and disconnects");
        await main.ConnectAsync();
        // The engine is running again. The write must never be offered on the way to finding that out.
        bool early = false;
        await Until(() => { early |= write.IsEnabled; return Find<TextBlock>(main.Flash).Any(x => x.Text.StartsWith("The engine is running at")); }, "after connecting again the page finds the engine running", 10);
        Check(!early && !write.IsEnabled, "the write isn't offered before the engine speed is known, or with the engine running");
        Click(ButtonNamed(main.Flash, "Turn the engine off")!);
        await Until(() => write.IsEnabled, "with the engine off the write is ready", 10);
        // The engine starts after the page last looked: the press has to look again, stop, and say so.
        main.Connection.SimulatedEngineOff = false;
        Click(write);
        await Until(() => Find<TextBlock>(main.Flash).Any(x => x.Text.StartsWith("Not started.")), "a write is stopped when the engine was started since the last check, and says so", 10);
        Check(!main.Connection.Writing && !Application.Current.Windows.OfType<AskWindow>().Any(), "nothing is asked or written then");
        Click(ButtonNamed(main.Flash, "Turn the engine off")!);
        await Until(() => write.IsEnabled, "with the engine off again the write is ready", 10);
        // The confirmation is modal, so press its button from a timer.
        bool confirmed = false;
        var press = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        press.Tick += (_, _) => { foreach (Window x in Application.Current.Windows) if (x is AskWindow && ButtonNamed(x, "Erase") is { } b) { press.Stop(); confirmed = true; Click(b); return; } };
        press.Start();
        Click(write);
        await Until(() => main.Connection.Writing, "the write starts after confirming");
        Check(confirmed, "it asks before erasing");
        await Until(() => Find<ProgressBar>(main.Flash).Any(b => b.IsVisible && b.Value > 0.05) || !main.Connection.Writing, "progress shows", 60);
        await Shot(main, "41-flash-writing");
        Check(!main.Connection.Writing || !((UIElement)main.FindName("TopBar")).IsEnabled, "nothing else can be used during the write");
        await Until(() => !main.Connection.Writing, "the write finishes", 240);
        await Shot(main, "42-flash-done");
        Check(Find<TextBlock>(main.Flash).Any(x => x.Text.StartsWith("Finished. This was the simulator")), "it says it finished, and that it was the simulator");
        Check(main.Connection.State == ConnState.Disconnected, "it disconnects so the new calibration is read again");
        main.Go("options"); await Shot(main, "50-options-with-definitions");
    }
}
