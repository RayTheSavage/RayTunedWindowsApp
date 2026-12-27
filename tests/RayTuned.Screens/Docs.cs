using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using RayTuned.App;
using RayTuned.App.Hardware;
using RayTuned.Core;
using static RayTuned.Screens.Program;

namespace RayTuned.Screens;

/// <summary>
/// Takes the pictures in docs/screenshots. The app is the real one, on the simulator or a made-up drive, and the only thing
/// put in by hand is what this PC would give away: the cable that's plugged in, and the folder names.
/// </summary>
internal static class Docs
{
    /// <summary>The letter I is never used in a real VIN, so this can't be anybody's.</summary>
    private const string Vin = "JF1VA1A60L9SIM001", Maf = "MAF Sensor Scaling";
    private const string Data = @"C:\Users\you\AppData\Roaming\RayTuned";

    /// <summary>Installs the platform files (…RomRaider.xml) the way a download does, one definition for each calibration.</summary>
    public static void Install(string from)
    {
        var tmp = Path.Combine(AppPaths.DataRoot, "staged");
        var files = Directory.GetFiles(from, "*RomRaider.xml");
        if (files.Length == 0)   // definitions RayTuned has already installed
        {
            foreach (var p in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) { var to = Path.Combine(DefinitionsDownloader.DefaultTargetDir, Path.GetRelativePath(from, p)); Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(p, to, true); }
            return;
        }
        Parallel.ForEach(files, p => { using var s = File.OpenRead(p); DefinitionsDownloader.SplitStreamAsync(s, Path.Combine(tmp, Path.GetFileName(p))).GetAwaiter().GetResult(); });
        foreach (var p in files) DefinitionsDownloader.InstallPlatform(Path.Combine(tmp, Path.GetFileName(p)), Path.GetFileName(p), DefinitionsDownloader.DefaultTargetDir);
        File.WriteAllText(Path.Combine(DefinitionsDownloader.DefaultTargetDir, "versions.json"), "{}");
        Directory.Delete(tmp, true);
    }

    private static void PlugIn(MainWindow main)
    {
        var cable = (ComboBox)main.FindName("CmbCable");
        var vx = new AdapterChoice { Name = "OBDX Pro VX (COM5)", Detail = "OBDX Pro VX on COM5, native DVI mode.", Wired = true, Create = () => throw new IOException("Only a picture.") };
        cable.ItemsSource = new[] { vx, Adapters.Simulator };
        cable.SelectedItem = vx;
    }

    /// <summary>The pictures of a BRZ, FR-S or 86.</summary>
    public static async Task Brz(MainWindow main, string rom)
    {
        var named = Path.Combine(AppPaths.DataRoot, "brz_v2.bin");
        File.Copy(rom, named, true);
        PlugIn(main);
        await main.OpenRomAsync(named);
        var doc = main.Tune.Session!.Doc;
        doc.SetPops(PopsLevel.Medium);
        await ShotDialog(new PopsAndBangsWindow(doc), "brz-pops-and-bangs");
        doc.Undo();
        doc.SetMapSwitching(true);
        await ShotDialog(new FlexFuelWindow(doc), "brz-flex-fuel");
        doc.SetValues(doc.Table(MapSwitching.FirstTable)!, new[] { (0, 3500.0), (1, 4000.0), (2, 4500.0), (3, 8000.0) }, "docs");
        main.Tune.ShowAdded();
        await Task.Delay(700);
        await Shot(main, "brz-map-switching");
        Check(doc.MapsOn && doc.Pops!.LevelIn(doc.Work) == PopsLevel.Off, "the BRZ in the picture has the maps on and no pops");
        doc.MarkSaved();
    }

    public static async Task Run(MainWindow main, string rom)
    {
        void PlugIn() => Docs.PlugIn(main);
        PlugIn();
        await Shot(main, "start");
        await Shot(main, "cable-obdx", new Rect(main.ActualWidth - 16 - 470, 0, 470, 47));

        // ---- the editor
        var file = Path.Combine(AppPaths.DataRoot, "wrx_93_v3.bin");
        File.Copy(rom, file);
        await main.OpenRomAsync(file);
        var doc = main.Tune.Session!.Doc;
        var ignition = doc.Definition.Tables.First(x => x.Name.StartsWith("Primary Ignition")).Name;
        var fuel = doc.Definition.Tables.First(x => x.Name.StartsWith("Primary Open Loop Fueling")).Name;
        var ign = doc.Table(ignition)!;
        void Add(RomTable t, CellRange r, double by) => doc.SetValues(t, TableTools.Add(t, doc.Values(t), r, by), "docs");
        Add(ign, new CellRange(7, 9, 11, 12), -1.4);
        var ed = main.Tune.OpenTable(ignition)!;
        ed.Select(7, 9, 11, 12);
        await Task.Delay(900);
        await ShotTable(main, ed, "tune");
        await ShotTable(main, ed, "tune-table", details: false);
        View(ed, "Difference"); await Task.Delay(300); await ShotTable(main, ed, "tune-difference"); View(ed, "Tune");
        var fuelTable = doc.Table(fuel)!;
        Add(fuelTable, new CellRange(8, fuelTable.Cols - 4, 12, fuelTable.Cols - 2), fuelTable.Codec.Units.Contains("AFR") ? -0.2 : -0.015);
        var maf = doc.Table(Maf)!;
        doc.SetValues(maf, Enumerable.Range(18, 8).Select(i => (i, doc.Values(maf)[i] * 1.02)).ToList(), "docs");
        await Task.Delay(600);
        await main.CompareWithAsync(rom);
        await Task.Delay(500);
        await Shot(main, "tune-compare");
        main.Tune.CloseActive();
        await ShotDialog(new SaveTuneWindow(doc, TuneChecks.Run(doc)), "tune-save");

        // ---- launch control, rolling launch, map switching and boost by gear, and back to the tune without them
        await ShotDialog(new LaunchControlWindow(doc), "launch-control");
        await ShotDialog(new RollingLaunchWindow(doc), "rolling-launch");
        await ShotDialog(new MapSwitchingWindow(doc), "map-switching");
        doc.SetMapSwitching(true);
        var launch = doc.Table(MapSwitching.FirstTable)!;
        doc.SetValues(launch, new[] { (1, 3500.0), (2, 4500.0), (3, 8000.0) }, "docs");
        main.Tune.ShowAdded();
        await Task.Delay(700);
        await Shot(main, "map-switching-on");
        while (doc.MapsOn) doc.Undo();
        doc.SetValues(doc.GearLimits!, new[] { (1, 200.0), (2, 220.0), (3, 240.0) }, "docs");
        await ShotTable(main, main.Tune.OpenTable(GearTorque.Table)!, "boost-by-gear-on");
        await ShotDialog(new BoostByGearWindow(doc), "boost-by-gear");
        main.Tune.CloseActive();
        doc.Undo();
        doc.SetPops(PopsLevel.Medium);
        await ShotDialog(new PopsAndBangsWindow(doc), "pops-and-bangs");
        doc.Undo();
        await ShotDialog(new DamLightWindow(doc), "dam-warning-light");
        await ShotDialog(new FlexFuelWindow(doc), "flex-fuel");
        doc.SetFlexFuel(FlexSettings.Usual);
        await Task.Delay(500);
        await ShotTable(main, main.Tune.OpenTable(MapSwitching.FuelTable)!, "flex-fuel-on");
        main.Tune.CloseActive();
        doc.Undo();
        await Task.Delay(500);

        // ---- a saved drive
        var drive = Path.Combine(AppPaths.Logs, "raytuned_2026-12-20_18-04-11.csv");
        File.WriteAllText(drive, Drive(0, 1));
        var better = Path.Combine(AppPaths.Logs, "raytuned_2026-12-21_17-22-40.csv");
        File.WriteAllText(better, Drive(1.2, 2));
        File.SetLastWriteTime(drive, new DateTime(2026, 12, 20, 18, 7, 36)); File.SetLastWriteTime(better, new DateTime(2026, 12, 21, 17, 26, 5));
        LogMeta.SaveMarkers(drive, new[] { new LogMarker(KnockAt, "Knock: -1.4\u00B0 at 4,400 rpm", true), new LogMarker(SecondPull, "Second pull, 3rd gear"), new LogMarker(SecondPull + 4.3, "Knock: -2.1\u00B0 at 4,500 rpm", true) });
        main.Go("logs");
        await main.Logs.OpenAsync(drive);
        var tabs = Find<TabControl>(main.Logs).First();
        async Task Tab(string name) { tabs.SelectedItem = tabs.Items.Cast<TabItem>().First(i => (string)i.Header == name); await Task.Delay(250); }
        await Tab("Checks"); await Shot(main, "logs-checks");
        await Tab("Chart"); await Shot(main, "logs-chart");
        await Tab("Pulls and power");
        var pulls = Find<ListBox>(main.Logs).First(l => l.IsVisible && Find<TextBlock>(l).Any(t => t.Text.StartsWith("Pull 1")));
        pulls.SelectedIndex = pulls.Items.Count - 1; await Task.Delay(250);
        await Shot(main, "logs-pulls");
        await Tab("Compare");
        await main.Logs.CompareWithAsync(better);
        var pick = Find<ComboBox>(main.Logs).Where(c => c.IsVisible).ToList();
        pick[0].SelectedIndex = pick[0].Items.Count - 2; pick[2].SelectedIndex = pick[2].Items.Count - 2; await Task.Delay(300);
        await Shot(main, "logs-compare");
        await Tab("Scatter");
        var axes = Find<ComboBox>(main.Logs).Where(c => c.IsVisible).ToList();
        void Pick(ComboBox c, string starts) => c.SelectedItem = c.Items.Cast<ComboBoxItem>().First(i => ((string)i.Content).StartsWith(starts));
        Pick(axes[0], "Total fuel trim"); Pick(axes[1], "MAF Sensor Voltage"); Pick(axes[2], "Engine Speed"); await Task.Delay(300);
        await Shot(main, "logs-scatter");
        await Tab("Statistics"); await Shot(main, "logs-statistics");
        await ShotDialog(new MathWindow(Settings.Current.MathChannels, LoggedData.Load(drive)), "logs-math");

        // ---- the drive on the tables
        main.UseLogOnTables(drive);
        ed = main.Tune.OpenTable(ignition)!; ed.Select(10, 13, 10, 13); await Task.Delay(700); await ShotTable(main, ed, "autotune-timing");
        ed = main.Tune.OpenTable(Maf)!; ed.Select(29, 0, 29, 0); await Task.Delay(300); ed.Select(24, 0, 24, 0); await Task.Delay(700); await Shot(main, "autotune-maf");
        main.Tune.Session!.UseLog(null);

        // ---- history
        File.WriteAllBytes(file, doc.BuildTune());   // a tune on disk: RayTuned won't save over a factory ROM
        doc.FilePath = file;
        // Saving shows its question when a change is worth a second look. There's nobody here to answer it.
        var answer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        answer.Tick += async (_, _) => { if (Application.Current.Windows.OfType<SaveTuneWindow>().FirstOrDefault(w => w.IsVisible) is { } w) { answer.Stop(); await Task.Delay(200); Click(ButtonNamed(w, "Save anyway") ?? ButtonNamed(w, "Continue")!); answer.Start(); } };
        answer.Start();
        Add(ign, new CellRange(3, 6, 4, 9), -0.7); Check(main.SaveTune(false), "the tune saves");
        var first = doc.BuildTune();
        Add(ign, new CellRange(12, 10, 14, 13), 0.7); doc.SetValues(maf, new[] { (20, doc.Values(maf)[20] * 1.01) }, "docs");
        Check(main.SaveTune(false), "and again");
        answer.Stop();
        var h = main.History;
        h.Add(HistoryKind.Read, doc.Stock, "LF9G002T_2026-12-18.bin", "2020 Subaru WRX", Vin, when: DateTime.Now.AddDays(-4));
        h.Add(HistoryKind.Written, first, "wrx_93_v3.bin", "2020 Subaru WRX", Vin, note: "Two pulls in 3rd, no knock. Trims at +4% around 2.1 V, so the MAF curve is next.", when: DateTime.Now.AddMinutes(1));
        main.Go("history");
        await Until(() => h.Cars().Single().Entries.All(e => e.Changes != null), "what changed is worked out for each");
        await Task.Delay(300);
        Find<ListBox>(main.HistoryPage).First().SelectedIndex = 0; await Task.Delay(300);
        Tidy(main); await Shot(main, "history");

        // ---- live
        main.Tune.CloseActive(); main.Tune.OpenTable(ignition);
        SimulatedDrive.StartAt = 13;
        main.SelectSimulator();
        await main.ConnectAsync();
        await Until(() => main.Log.Buffer?.RowCount > 20, "live data arrives");
        main.Log.StartRecording();
        main.Go("live");
        await Until(() => main.Alarms.History.Any(a => a.Kind == AlarmKind.Knock), "the knock alarm goes off", 60);
        await Task.Delay(700);
        await Shot(main, "live");
        await ShotDialog(new AlarmsWindow(Settings.Current.Alarms), "live-alarms");
        await ShotDialog(new ChannelPickerWindow(main.Log.Catalog, LogSession.Selected(main.Log.Catalog).Select(p => p.Id), LogSession.Automatic(main.Log.Catalog).Select(p => p.Id).ToList()), "live-channels");
        main.Go("tune");
        ed = main.Tune.OpenTable(ignition)!; ed.Select(10, 12, 10, 12); ed.ShowSuggestions(false);
        var rows = main.Log.Buffer!;
        // Not under the alarm's banner, which covers the table's name.
        bool Clear() => !main.Alarms.Banner.IsVisible;
        bool Pulling() => Clear() && rows.Get("rpm", rows.RowCount - 1) is > 5000 and < 6450 && rows.Get("load", rows.RowCount - 1) > 1.8;
        await ShotTable(main, ed, "live-on-table", details: false, when: Pulling);
        ed.ShowSuggestions(true);
        var cam = main.Tune.OpenTable(doc.Definition.Tables.First(x => x.Name.StartsWith("Intake Cam Target 2B")).Name)!;
        await Until(() => cam.SamplesInTable > 50, "live samples land in the cam table");
        await ShotTable(main, cam, "live-on-cams", details: false, when: Clear);
        main.Log.StopRecording();
        main.Go("codes"); await main.Codes.ReadAsync(); await Task.Delay(1500); await Shot(main, "codes");

        // ---- flashing
        main.Go("flash"); await Task.Delay(900);
        Click(ButtonNamed(main.Flash, "Turn the engine off")!);
        await Task.Delay(600);
        Click(ButtonNamed(main.Flash, "Read from the car")!);
        await Until(() => Find<TextBlock>(main.Flash).Any(x => x.Text.Contains("_simulated_")), "the ROM is read and saved", 120);
        var write = ButtonNamed(main.Flash, "Write to the car")!;
        await Until(() => write.IsEnabled, "the write is ready", 20);
        await Task.Delay(1500);
        await Shot(main, "flash-ready");
        Click(ButtonNamed(main.Flash, "Test write")!);
        await Until(() => main.Connection.Writing, "the test write starts");
        await Until(() => !main.Connection.Writing, "the test write finishes", 60);
        await Task.Delay(300);
        await Shot(main, "flash-test");
        await main.ConnectAsync();
        await Until(() => Find<TextBlock>(main.Flash).Any(x => x.Text.StartsWith("The engine is running at")), "the engine is seen", 10);
        Click(ButtonNamed(main.Flash, "Turn the engine off")!);
        await Until(() => write.IsEnabled, "the write is ready again", 10);
        Window? asked = null;
        var press = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        press.Tick += async (_, _) =>
        {
            foreach (Window x in Application.Current.Windows)
                if (x is AskWindow && x != asked && ButtonNamed(x, "Erase") is { } b) { asked = x; press.Stop(); await Shot(x, "flash-confirm"); Click(b); return; }
        };
        press.Start();
        Click(write);
        await Until(() => main.Connection.Writing, "the write starts");
        await Until(() => !main.Connection.Writing, "the write finishes", 240);
        await Task.Delay(300);
        await Shot(main, "flash-done");

        // ---- the ethanol on the simulator, with a pick of channels that all fit
        doc.SetFlexFuel(FlexSettings.Usual);
        SimulatedDrive.StartAt = 13;
        Settings.Current.LogChannelIds = new() { "subuds_J01", "subuds_J08", "subuds_D04", "subuds_D05", "subuds_D06", "subuds_D12", "subuds_D02", "subuds_L04", "subuds_L05", "flex_ethanol", "flex_status", "flex_mix", "flex_fuel" };
        main.SelectSimulator();
        await main.ConnectAsync();
        main.Go("live");
        await Until(() => main.Log.Buffer is { RowCount: > 20 } b && b.TimeOf(b.RowCount - 1) > 11.8, "the simulated pull with flex fuel", 60);
        await Shot(main, "flex-fuel-live");
        await main.Connection.DisconnectAsync();
        Settings.Current.LogChannelIds = new();
        while (doc.FlexOn) doc.Undo();

        // ---- the AI helper
        PlugIn();
        doc.MarkSaved();
        var next = Path.Combine(AppPaths.DataRoot, "wrx_93_v4.bin");
        File.WriteAllBytes(next, first); File.SetLastWriteTime(next, new DateTime(2026, 12, 20, 17, 30, 0));
        await main.OpenRomAsync(next);
        doc = main.Tune.Session!.Doc;
        OptionsView.Home = Path.Combine(AppPaths.DataRoot, "home");
        Directory.CreateDirectory(Path.Combine(OptionsView.Home, ".gemini"));
        var mine = Settings.Current.Ai;
        mine.Agreed = true;
        (mine.Car.Fuel, mine.Car.Intake, mine.Car.Solenoid, mine.Car.JPipe, mine.Car.Intercooler, mine.Car.Injectors) = ("93 octane", "Cobb SF", "Stock", "Stock", "Stock", "Stock");
        main.Options.TurnAi(true);
        main.Options.AddToAntigravity();
        AiReply Ask(string tool, object a) => main.Ai.Helper.Call("docs", tool, System.Text.Json.JsonSerializer.SerializeToElement(a));
        Ask("read_guide", new { });
        var code = System.Text.RegularExpressions.Regex.Match(Ask("read_guide", new { part = 2 }).Text, @"The code of this guide is (\d+)").Groups[1].Value;
        string[] at = ign.Y!.Labels(doc.Work), load = ign.X!.Labels(doc.Work);
        double Num(string x) => double.Parse(x, CultureInfo.InvariantCulture);
        var change = new
        {
            guide_code = code,
            summary = "Takes 2.5° of timing out from 4,000 to 4,800 rpm at high load. The last log knocked there on two pulls.",
            evidence_logs = new[] { Path.GetFileName(drive) },
            changes = new[] { new { table = ignition, reason = "The ECU pulled 1.4° at about 4,400 rpm on one pull and 2.1° at about 4,430 rpm on a later one, at 2.3 to 2.5 g/rev. This takes out a little more than the ECU did, there and in the rows beside it, and in every cell at higher load so timing doesn't rise along a row.",
                edits = new[] { new { row_from = at.Select(Num).First(x => x >= 4000), row_to = at.Select(Num).Last(x => x <= 4800), col_from = load.Select(Num).First(x => x >= 2), col_to = Num(load[^1]), add = -2.5 } } } },
        };
        var put = Ask("propose_change", change);
        Check(!put.Error, "the made-up change is put to the user" + (put.Error ? ": " + put.Text : ""));
        await ShotDialog(new AiReviewWindow(main.Ai, main.Ai.Helper.Waiting!, doc), "ai-review");
        main.Ai.Helper.Skip(main.Ai.Helper.Waiting!);
        // The chat, on the stand-in: its words are made up, like the log.
        ChatAgent.Set(proposal: change, steps: new (string, object?)[] { ("read_guide", null), ("tune_summary", null), ("review_log", new { log = Path.GetFileName(drive) }), ("log_on_table", new { log = Path.GetFileName(drive), table = ignition, channel = "knock" }) },
            final: "Take some timing out before anything else. The log shows **knock on two pulls**, both in the same area:\n\n- −1.4° at about 4,400 rpm on one pull\n- −2.1° at about 4,430 rpm on a later one\n\nBoth were at 2.3 to 2.5 g/rev. I'd leave boost and fueling alone this time, so the next log shows whether this fixed it.");
        ChatAgent.Use();
        main.Go("logs"); await main.Logs.OpenAsync(drive);
        Find<TabControl>(main.Logs).First().SelectedIndex = 0;
        main.ShowChat(true);
        await Until(() => main.Ai.Chat.State == AiChatState.Ready, "the chat starts");
        await Task.Delay(200);
        Click(ButtonNamed(main.Chat, "What should I change?")!);
        await Until(() => main.Ai.Chat.State == AiChatState.Ready && main.Ai.Chat.Items.Any(i => i.Part == AiChatPart.Change), "it answers");
        await Task.Delay(300);
        await Shot(main, "ai-chat");
        main.Ai.Helper.Skip(main.Ai.Helper.Waiting!);
        main.ShowChat(false);
        main.Go("options"); await Task.Delay(300);
        var turn = Find<CheckBox>(main.Options).First(c => (c.Content as string) == "Let an AI app work with RayTuned");
        DependencyObject up = turn;
        while (up is not Border { Child: StackPanel { Width: 760 } }) up = System.Windows.Media.VisualTreeHelper.GetParent(up);
        var card = (Border)up;
        main.Options.ScrollToVerticalOffset(card.TranslatePoint(new Point(0, 0), main.Options).Y + main.Options.VerticalOffset - 10);
        await Task.Delay(200);
        var corner = card.TranslatePoint(new Point(0, 0), (UIElement)main.Content);
        await Shot(main, "ai-options", new Rect(corner.X - 8, corner.Y - 8, card.ActualWidth + 16, card.ActualHeight + 16));
        main.Options.TurnAi(false);
        main.Options.ScrollToTop();

        // ---- options
        Settings.Current.CheckDefinitions = true;
        main.Go("options"); await Task.Delay(300);
        foreach (var c in Find<CheckBox>(main.Options).Where(c => (c.Content as string)?.StartsWith("Tell me when new") == true)) c.IsChecked = true;
        Tidy(main); await Shot(main, "options");

        // ---- a report, as a tester would see it after a cable that didn't open
        await main.Connection.DisconnectAsync();
        foreach (var f in new[] { "app-log.txt", "flash-log.txt" }) File.Delete(Path.Combine(AppPaths.DataRoot, f));
        Journal.Add($"RayTuned {App.App.Version} started");
        var busy = new AdapterChoice { Name = "OBDX Pro VX (COM5)", Detail = "", Wired = true, Create = () => throw new IOException("COM5 is already in use by another program.") };
        try { await main.Connection.ConnectAsync(busy); } catch (IOException) { }
        await ShotDialog(new ReportWindow(main) { What = "I selected Connect with the ignition on. It worked yesterday with the same cable." }, "report");
        doc.MarkSaved();
        main.Close();
    }

    /// <summary>
    /// Sizes the window to the table, so no row or column in the picture is cut off, and puts it back afterwards.
    /// </summary>
    /// <param name="details">With the panel on the right.</param>
    /// <param name="graph">The graph's height for each unit of the table's. 0 is no graph.</param>
    /// <param name="rows">The rows to show. All of them if it's left out, and the same for the columns.</param>
    /// <param name="when">Waits for this just before the picture.</param>
    private static async Task ShotTable(MainWindow main, TableEditor ed, string name, bool details = true, double graph = 0.32, Range? rows = null, Range? cols = null, Func<bool>? when = null)
    {
        var was = (main.Width, main.Height); bool graphWas = Settings.Current.ShowGraph;
        main.Tune.ShowInspector(details);
        var toggle = (ToggleButton)ed.FindName("TglGraph");
        void Graph(bool on) { toggle.IsChecked = on; toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); main.UpdateLayout(); }
        Graph(graph > 0);
        var graphRow = (RowDefinition)ed.FindName("GraphRow");
        if (graph > 0) graphRow.Height = new GridLength(2 * graph, GridUnitType.Star);   // the table's own row is two units
        var grid = Find<TableGrid>(ed).First();
        var scroll = Find<ScrollViewer>(ed).First(v => Find<TableGrid>(v).Any());
        double Of(string field) => (double)typeof(TableGrid).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(grid)!;
        for (int i = 0; i < 4; i++)
        {
            main.UpdateLayout();
            var (r0, rn) = (rows ?? Range.All).GetOffsetAndLength(ed.Table!.Rows); var (c0, cn) = (cols ?? Range.All).GetOffsetAndLength(ed.Table.Cols);
            main.Width = Math.Max(1275, main.Width + Of("_headerW") + cn * Of("_cellW") + (cols == null ? 2 : 0) - scroll.ViewportWidth);   // any narrower and the cable's name is cut
            main.Height += (44 + rn * Of("_rowH") + (rows == null ? 2 : 0) - scroll.ViewportHeight) * (1 + graph);
            main.UpdateLayout();
            scroll.ScrollToHorizontalOffset(c0 * Of("_cellW")); scroll.ScrollToVerticalOffset(r0 * Of("_rowH"));
        }
        await Task.Delay(300);
        if (when != null) await Until(when, name + ": the right moment comes", 90);
        var (nr, nc) = ((rows ?? Range.All).GetOffsetAndLength(ed.Table!.Rows).Length, (cols ?? Range.All).GetOffsetAndLength(ed.Table.Cols).Length);
        Check(scroll.ViewportWidth >= Of("_headerW") + nc * Of("_cellW") && scroll.ViewportHeight >= 44 + nr * Of("_rowH"),
            $"{name}: the table fits, {nr} rows and {nc} columns ({main.ActualWidth:0} x {main.ActualHeight:0})");
        await Shot(main, name);
        if (graph > 0) graphRow.Height = new GridLength(1, GridUnitType.Star);
        (main.Width, main.Height) = was;
        main.Tune.ShowInspector(true); Graph(graphWas);
    }

    private static void View(TableEditor ed, string name) => Find<RadioButton>(ed).First(b => (b.Content as string) == name).IsChecked = true;

    /// <summary>Shows the folder an installed copy uses, not where this test ran.</summary>
    private static void Tidy(MainWindow main)
    {
        main.UpdateLayout();
        foreach (var t in Find<TextBlock>(main).Where(t => t.IsVisible))
        {
            if (t.Text.Contains(AppPaths.DataRoot, StringComparison.OrdinalIgnoreCase)) t.Text = t.Text.Replace(AppPaths.DataRoot, Data, StringComparison.OrdinalIgnoreCase);
            else if (t.Text.StartsWith("Portable: everything stays")) t.Text = $"To run from a thumb drive with everything beside the program, put an empty file named {AppPaths.PortableMarker} next to RayTuned.exe.";
        }
    }

    private const double KnockAt = 139.2, SecondPull = 170;

    /// <summary>A made-up drive in a 3,500 lb car: idle, a launch through the gears, mixed cruising, then two pulls in third.</summary>
    private static string Drive(double boostAdd, int seed)
    {
        var s = new StringBuilder("Time (msec),Short Term Fuel Trim (%),Long Term Fuel Trim (%),Air/Fuel Ratio (AFR),Accelerator Pedal (%),Boost (psi),Engine Load (g/rev),Commanded AFR (AFR),Coolant Temp (F),Knock Learning (DAM) (DAM),Feedback Knock Correction (degrees),Fine Learning Knock Correction (degrees),Ignition Timing (degrees),Intake Air Temp (F),Mass Airflow (g/s),MAF Sensor Voltage (V),Engine Speed (rpm),Target Boost (psi),Throttle Position (%),Vehicle Speed (mph),Wastegate Duty (%)\n");
        var rnd = new Random(seed);
        double N() => (rnd.NextDouble() + rnd.NextDouble() + rnd.NextDouble() - 1.5) / 1.5;
        double[] gears = { 0, 3.454, 1.947, 1.366, 0.972, 0.738, 0.666 };
        const double final = 4.111, dt = 0.04, slugs = 3500 / 32.174;
        double RpmAt(double mph, int g) => mph * gears[g] * final * 336 / 26;
        double mph = 0, load = 0.25, stft = 0, shift = 0; int gear = 1;
        for (int i = 0; i * dt < 205; i++)
        {
            double t = i * dt, rpm, pedal, boost, target = 0, knock = 0;
            bool pull1 = t is >= 135 and < 145, pull2 = t is >= SecondPull and < SecondPull + 10, launch = t is >= 6 and < 17;
            bool wot = false;
            if (t < 6) { mph = 0; gear = 1; rpm = 780 + 25 * N(); load = 0.24 + 0.01 * N(); pedal = 0; }
            else
            {
                if (pull1 || pull2) { if (t < 135 + dt || (t >= SecondPull && t < SecondPull + dt)) { gear = 3; mph = 2450 / RpmAt(1, 3); } }
                else if (!launch) { double want = 42 + 14 * Math.Sin(t / 9) + 6 * Math.Sin(t / 3.1); mph += (want - mph) * 0.02; gear = mph > 52 ? 6 : mph > 40 ? 5 : mph > 30 ? 4 : 3; }
                rpm = Math.Max(launch && gear == 1 ? 2600 : 900, RpmAt(mph, gear));
                if (launch && rpm > 6500 && gear < 4) { gear++; shift = t + 0.35; rpm = RpmAt(mph, gear); }
                wot = (launch || pull1 || pull2) && rpm < 6650 && t > shift;
                pedal = wot ? 100 : launch || pull1 || pull2 ? 0 : 14 + 10 * Math.Sin(t / 5.3) + 3 * N();
                if (wot)
                {
                    double spool = Math.Clamp((rpm - 2300) / 1100, 0, 1), top = Math.Max(0, rpm - 5400) / 1300;
                    double tq = (150 + 95 * spool - 62 * top + boostAdd * 7) * 0.85, force = Math.Min(tq * gears[gear] * final / (13 / 12.0), 0.62 * 3500) - 45 - 0.021 * mph * mph;
                    mph += force / slugs * dt * 0.6818;
                    load += (0.95 + 1.5 * spool - 0.38 * top + boostAdd * 0.09 - load) * 0.25;
                    if (pull1 && seed == 1 && rpm is > 4350 and < 4700) knock = -1.4;
                    if (pull2 && seed == 1 && rpm is > 4420 and < 4760) knock = -2.1;
                }
                else load += ((launch || pull1 || pull2 ? 0.2 : 0.32 + 0.42 * Math.Clamp((pedal - 4) / 22, 0, 1) + 0.12 * Math.Sin(t / 1.7)) - load) * 0.12;
            }
            boost = wot ? (load - 1.02) * 11.4 + 0.15 * N() : -11 + 9 * Math.Clamp(load, 0, 1);
            if (wot) target = 16 + boostAdd - Math.Max(0, rpm - 5600) / 1100 * 3;
            double maf = load * rpm / 60, volts = 1 + Math.Pow(maf / 330, 0.55) * 3.4;
            // Airflow reads a little low through the middle of the curve: that's what the trims and auto-tune show.
            double off = 5.2 * Math.Exp(-Math.Pow((volts - 1.95) / 0.28, 2)) - 0.6;
            stft += ((wot ? 0 : off * 0.55 + 1.1 * N()) - stft) * 0.35;
            double afr = wot ? 11.15 + 0.08 * N() : 14.7 + 0.18 * N();
            var v = new[] { t * 1000, stft, wot ? 0 : off * 0.45, afr, pedal, boost, load, wot ? 11.1 : 14.7, 195 + 1.5 * Math.Sin(t / 40), 1, knock, 0, wot ? 11 + (rpm - 2500) / 420 + 0.15 * N() + knock : 30 + 4 * Math.Sin(t / 6) + 0.4 * N(), 84 + (wot ? 4 : 0) + 0.3 * N(), maf, volts, rpm, target, wot ? 82 : pedal * 0.75, Math.Round(mph, 1), wot ? 44 + 9 * Math.Clamp((rpm - 3000) / 3000, 0, 1) + 0.6 * N() : 0 };
            s.Append(string.Join(",", v.Select(x => x.ToString("0.###", CultureInfo.InvariantCulture)))).Append('\n');
        }
        return s.ToString();
    }
}
