using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RayTuned.App;
using RayTuned.Core;
using static RayTuned.Screens.Program;

namespace RayTuned.Screens;

/// <summary>Map switching, launch control, rolling launch and boost by gear, from their rows in the ROM details to the Flash page.</summary>
internal static class Maps
{
    /// <summary>Opens the dialog the way the user does, and does something in it. It's modal, so a timer does the clicking.</summary>
    private static Task InDialog(MainWindow main, Func<MapSwitchingWindow, Task> act) => InDialog(main.Tune.OpenMapSwitching, act);

    private static async Task InDialog<T>(Action open, Func<T, Task> act) where T : RtDialog
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        var done = new TaskCompletionSource();
        t.Tick += async (_, _) =>
        {
            if (Application.Current.Windows.OfType<T>().FirstOrDefault(w => w.IsVisible) is not { } w) return;
            t.Stop();
            try { await act(w); if (w.IsVisible) w.Close(); done.SetResult(); }
            catch (Exception e) { w.Close(); done.SetException(e); }
        };
        t.Start();
        open();
        await done.Task;
        await Task.Delay(200);
    }

    private static Button? RowOf(DependencyObject tune, string feature) => Find<Button>(tune).FirstOrDefault(b => b.IsVisible && b.Tag as string == feature);
    private static bool Says(DependencyObject w, string text) => Find<TextBlock>(w).Any(x => x.IsVisible && x.Text.Contains(text));

    /// <summary>Launch control on its own: picking the rpm as it's set up, changing it, and what the Flash page asks.</summary>
    public static async Task Launch(MainWindow main, TuneDocument doc, string rom)
    {
        var tune = main.Tune;
        Button? Row() => RowOf(tune, "Launch control");
        await Shot(main, "88-launch-off");
        Check(Row()?.Content as string == "Set up…" && RowOf(tune, "Map switching")?.Content as string == "Set up…", "launch: ROM features offers both");

        // A wrong rpm is refused in a message box, and the dialog stays open. That's tested without a screen; here the button is only pressed with a good one.
        await InDialog<LaunchControlWindow>(() => Click(Row()!), async w =>
        {
            var boxes = Find<TextBox>(w).ToList();
            Check(boxes.Count == 2 && boxes[0].Text == "4000" && !boxes[1].IsEnabled && Says(w, "from 2,000 to 6,650"), "launch: the dialog has a box for the launch rpm, with the range that works");
            Check(Says(w, "never in a real ECU"), "launch: and says what hasn't been proven");
            await Shot(w, "89-launch-dialog-off");
            boxes[0].Text = "3,600";
            Click(ButtonNamed(w, "Turn on")!);
        });
        await Task.Delay(500);
        await Shot(main, "90-launch-on");
        Check(doc.LaunchOn && doc.Launch!.Read(doc.Work) == new LaunchSettings(3600), "launch: it's on, at the rpm that was typed");
        Check(tune.Active?.TableName == LaunchControl.FirstTable && ((TreeView)tune.FindName("Tree")).Items.Cast<TreeNode>().First().Name == LaunchControl.Category, "launch: its folder is at the top, with the launch rpm open");
        Check(Row()?.Content as string == "Manage…" && tune.StatusText().Label == "Tune", "launch: the ROM is a tune now");

        await InDialog<LaunchControlWindow>(() => Click(Row()!), async w =>
        {
            var boxes = Find<TextBox>(w).ToList();
            Check(boxes[0].Text == "3600", "launch: opening it again shows the rpm in the tune");
            boxes[0].Text = "3800";
            Find<CheckBox>(w).First().IsChecked = true;
            Check(boxes[1].IsEnabled, "launch: ticking flat-foot shift opens its box");
            boxes[1].Text = "5000";
            await Shot(w, "91-launch-dialog-on");
            Click(ButtonNamed(w, "Apply")!);
        });
        Check(doc.Launch!.Read(doc.Work) == new LaunchSettings(3800, 5000), "launch: both speeds are changed");
        await ShotDialog(new SaveTuneWindow(doc, TuneChecks.Run(doc)), "92-launch-save");
        var file = Path.Combine(AppPaths.DataRoot, "my_launch.bin");
        File.WriteAllBytes(file, doc.BuildTune());

        await InDialog(main, async w =>
        {
            Check(Find<TextBox>(w).Single().Text == "3800" && Says(w, "takes the place of the launch control"), "launch: map switching offers to take over, with the same rpm");
            await Shot(w, "93-launch-to-maps");
            Click(ButtonNamed(w, "Turn on")!);
        });
        await Task.Delay(400);
        Check(doc.MapsOn && !doc.LaunchOn && Row()?.Content as string == "Manage…" && Says(tune, "With maps"), "launch: with map switching on, its row says it's part of that");
        Check(tune.Active is { TableName: LaunchControl.FirstTable, Table.Cells: 4 } open && doc.Values(open.Table!).All(v => v == 3800), "launch: the launch rpm that's open is map switching's, not the one that went");
        await Shot(main, "94-launch-with-maps");
        while (doc.CanUndo) doc.Undo();
        await Task.Delay(300);
        Check(!doc.LaunchOn && tune.Active == null, "launch: undoing it all closes its tables");
        doc.MarkSaved();
        await FlashAsks(main, rom, file, "launch");
        main.Close();
    }

    /// <summary>Rolling launch: turning it on over launch control, then map switching over both, and what the rows say.</summary>
    public static async Task Rolling(MainWindow main, TuneDocument doc, string rom)
    {
        var tune = main.Tune;
        Button? Row(string n) => RowOf(tune, n);
        Check(Row("Rolling launch")?.Content as string == "Set up…", "rolling: ROM features offers it");
        doc.SetLaunchControl(new LaunchSettings(3700, 5200));
        await Task.Delay(400);
        await InDialog<RollingLaunchWindow>(() => Click(Row("Rolling launch")!), async w =>
        {
            var boxes = Find<TextBox>(w).ToList();
            Check(boxes.Count == 2 && boxes[0].Text == "3700" && boxes[1].Text == "5200" && Find<CheckBox>(w).First().IsChecked == true && Says(w, "takes the place of the launch control"), "rolling: its dialog starts with the speeds launch control had");
            Check(Says(w, "one 2020 WRX so far") && Says(w, "hard on the clutch") && Says(w, "full power comes back at once") && !Says(w, "In this ROM it has only run"), "rolling: and says how much it has been tried, and what happens when the time is up");
            await Shot(w, "95-rolling-dialog-off");
            Check(Tick(w, Phone).IsChecked == false && Says(w, "from 2,000 to 6,000 rpm, without writing the ROM again. With rolling launch, setting the launch rpm from a phone has only run in an emulator, never in a real ECU."), "rolling: a phone can't set the launch rpm unless it's ticked, and it says that part is untried");
            boxes[0].Text = "3900";
            Set(Tick(w, Phone), true);
            Click(ButtonNamed(w, "Turn on")!);
        });
        await Task.Delay(500);
        Check(doc.PhoneRpm, "rolling: with it ticked, a phone can");
        Check(doc.RollingOn && !doc.LaunchOn && doc.Rolling!.Read(doc.Work) is { } s && Math.Round(s.Rpm) == 3900 && Math.Round(s.FlatFootRpm ?? 0) == 5200, "rolling: it's on in place of launch control, at the rpm that was typed");
        Check(Row("Launch control")?.Content as string == "Manage…" && Says(tune, "With rolling") && Row("Map switching")?.Content as string == "Set up…", "rolling: launch control's row says it's part of that now");
        Check(((TreeView)tune.FindName("Tree")).Items.Cast<TreeNode>().First().Name == RollingLaunch.Category && tune.Active?.TableName == LaunchControl.FirstTable, "rolling: its folder is at the top");
        await Shot(main, "96-rolling-on");
        Check(tune.OpenTable(RollingLaunch.BoostTable) is { Table: not null }, "rolling: its boost target opens");
        await InDialog<RollingLaunchWindow>(() => Click(Row("Launch control")!), async w =>
        {
            Check(Find<TextBox>(w).First().Text == "3900" && ButtonNamed(w, "Turn off") != null && ButtonNamed(w, "Apply") != null, "rolling: launch control's button opens rolling launch, to change it or turn it off");
            Check(Tick(w, Phone).IsChecked == true, "rolling: and the tick is still there");
            await Shot(w, "97-rolling-dialog-on");
            Set(Tick(w, Phone), false);
            Click(ButtonNamed(w, "Apply")!);
        });
        await Task.Delay(300);
        Check(doc.RollingOn && !doc.PhoneRpm && doc.UndoText == "Stop a phone setting the launch rpm" && tune.Active?.TableName == RollingLaunch.BoostTable, "rolling: Apply without the tick takes it out, and leaves the rest and the open table alone");
        doc.Undo();
        Check(doc.PhoneRpm, "rolling: undo brings it back");
        var file = Path.Combine(AppPaths.DataRoot, "my_rolling.bin");
        File.WriteAllBytes(file, doc.BuildTune());

        await InDialog(main, async w =>
        {
            Check(Tick(w, "Rolling launch").IsChecked == true && Tick(w, LastMap).IsChecked == false && Find<TextBox>(w).Single().Text == "3900" && Says(w, "takes the place of the rolling launch"), "rolling: map switching offers to take over, with rolling launch ticked");
            Check(Tick(w, Phone).IsChecked == true, "rolling: and the phone");
            await Shot(w, "98-rolling-to-maps");
            Click(ButtonNamed(w, "Turn on")!);
        });
        await Task.Delay(500);
        Check(doc.PhoneRpm, "rolling: a phone can set the launch rpm there too");
        Check(doc.MapsOn && doc.RollingWorks && Row("Rolling launch")?.Content as string == "Manage…" && Find<TextBlock>(tune).Count(x => x.IsVisible && x.Text == "With maps") == 2, "rolling: with map switching on, both rows say they're part of that");
        await InDialog(main, async w =>
        {
            var tick = Tick(w, "Rolling launch");
            Check(tick.IsChecked == true, "rolling: map switching's dialog shows it's on");
            await Shot(w, "99-rolling-maps-dialog");
            tick.IsChecked = false;
            tick.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        });
        await Task.Delay(400);
        Check(doc.MapsOn && !doc.RollingWorks && Find<TextBlock>(tune).Count(x => x.IsVisible && x.Text == "With maps") == 1, "rolling: unticking it there turns it off and leaves the maps");
        while (doc.CanUndo) doc.Undo();
        await Task.Delay(300);
        Check(doc.Added == null && tune.Active == null, "rolling: undoing it all closes its tables");
        doc.MarkSaved();
        await FlashAsks(main, rom, file, "rolling");
        main.Close();
    }

    /// <summary>Boost by gear: on its own, then with map switching, where each map has a row.</summary>
    public static async Task Gears(MainWindow main, TuneDocument doc, string rom)
    {
        var tune = main.Tune;
        Button? Row(string n) => RowOf(tune, n);
        Check(Row("Boost by gear")?.Content as string == "Set up…" && doc.GearLimits != null, "gears: ROM features offers it");
        await InDialog<BoostByGearWindow>(() => Click(Row("Boost by gear")!), async w =>
        {
            Check(Says(w, "No code is added") && Says(w, "has worked on one 2020 WRX so far") && Says(w, "Highest boost target") && Says(w, "Stopped"), "gears: its dialog says how it works, what each gear gets, and how far it's been on a car");
            await Shot(w, "100-gears-dialog-off");
            Click(ButtonNamed(w, "Open the table")!);
        });
        await Task.Delay(500);
        Check(tune.Active?.TableName == GearTorque.Table && tune.Active.Table is { Rows: 7, Cols: 1 } && tune.ChangedCount == 0, "gears: its button opens the table, and nothing has changed yet");
        doc.SetValues(tune.Active!.Table!, new[] { (1, 200.0), (2, 220.0) }, "test");
        await Task.Delay(500);
        await Shot(main, "101-gears-on");
        Check(tune.ChangedCount == 1 && tune.StatusText().Label == "Tune" && Row("Boost by gear")?.Content as string == "Manage…", "gears: with two gears lower it's on, and that's one changed table");

        await InDialog(main, async w => { Click(ButtonNamed(w, "Turn on")!); await Task.Delay(50); });
        await Task.Delay(500);
        Check(doc.MapsOn && doc.IsChanged(doc.GearLimits!) && Row("Boost by gear")?.Content as string == "Manage…" && Row("Map switching")?.Content as string == "Manage…", "gears: map switching goes with it");
        await InDialog<BoostByGearWindow>(() => Click(Row("Boost by gear")!), async w =>
        {
            Check(Says(w, "Map 4") && Says(w, "All maps share the torque limits"), "gears: with maps, its dialog has the boost for each of them");
            await Shot(w, "103-gears-dialog-on");
            Click(ButtonNamed(w, "Close")!);
        });
        await ShotDialog(new SaveTuneWindow(doc, TuneChecks.Run(doc)), "104-gears-save");
        while (doc.MapsOn) doc.Undo();
        var file = Path.Combine(AppPaths.DataRoot, "my_gears.bin");
        File.WriteAllBytes(file, doc.BuildTune());
        while (doc.CanUndo) doc.Undo();
        await Task.Delay(300);
        Check(doc.Work.SequenceEqual(doc.Original) && tune.Active?.TableName == GearTorque.Table && Row("Boost by gear")?.Content as string == "Set up…", "gears: undoing it all leaves the table open, as it came");
        doc.MarkSaved();

        // It's a table like any other, so writing it asks for nothing more than a tune does.
        SimulatedDrive.StartAt = 13;
        main.SelectSimulator();
        await main.ConnectAsync();
        await Until(() => main.Log.Buffer?.RowCount > 20, "live data arrives");
        main.Flash.LoadBackupFile(rom);
        main.Flash.UseFile(file);
        main.Go("flash");
        await Task.Delay(900);
        Click(ButtonNamed(main.Flash, "Turn the engine off")!);
        await Until(() => Find<TextBlock>(main.Flash).Any(x => x.Text == "The engine is off."), "the engine is seen off", 10);
        await Until(() => ButtonNamed(main.Flash, "Write to the car")!.IsEnabled, "gears: it can be written like any tune, with nothing to tick", 10);
        Check(Find<CheckBox>(main.Flash).All(c => (c.Content as TextBlock)?.Text.Contains("recover this ECU") != true), "gears: the Flash page doesn't take it for added code");
        await Shot(main, "87-gears-flash");
        main.Close();
    }

    /// <summary>A 2015–2018 ROM: two maps instead of four, and none of it has run on a car with this calibration.</summary>
    public static async Task Older(MainWindow main, TuneDocument doc, string rom)
    {
        var tune = main.Tune;
        const string untried = "In this ROM it has only run in an emulator, never in a real ECU.";
        await InDialog<LaunchControlWindow>(() => Click(RowOf(tune, "Launch control")!), async w =>
        {
            Check(Says(w, "It has only run in an emulator, never in a real ECU."), "old: launch control says it's untried");
            await Shot(w, "110-old-launch");
        });
        await InDialog<RollingLaunchWindow>(() => Click(RowOf(tune, "Rolling launch")!), async w =>
        {
            Check(Says(w, untried) && !Says(w, "so far"), "old: rolling launch says it hasn't run on a car like this");
            await Shot(w, "111-old-rolling");
        });
        await InDialog(main, async w =>
        {
            Check(Says(w, "Puts 2 maps in the ECU") && Says(w, "to map 2, so both start the same") && Says(w, untried) && !Says(w, "so far") && !Says(w, "and so on"), "old: map switching offers two maps, and says it hasn't run on a car like this");
            await Shot(w, "112-old-maps-off");
            Click(ButtonNamed(w, "Turn on")!);
        });
        await Task.Delay(500);
        Check(doc.MapsOn && ((TreeView)tune.FindName("Tree")).Items.Cast<TreeNode>().Take(3).Select(n => n.Name) is var top && top.Take(2).SequenceEqual(new[] { "Map Switching", "Map 2" }) && top.Last() != "Map 3", "old: it's on, with a folder for map 2 and no map 3");
        Check(tune.Active is { TableName: MapSwitching.FirstTable, Table.Cells: 2 }, "old: the launch rpm has two rows");
        foreach (var n in doc.Definition.Tables.Where(t => t.Category?.StartsWith("Map") == true).Select(t => t.Name))
            if (new TableEditor(tune.Session!, n).Table == null) Check(false, $"old: {n} opens");
        await Shot(main, "113-old-maps-on");
        await InDialog(main, async w =>
        {
            Check(Says(w, "Map 2 has its own folder") && Find<ComboBox>(w).All(c => c.Items.Count == 2), "old: its dialog offers two maps to copy");
            await Shot(w, "114-old-maps-dialog");
        });
        await ShotDialog(new SaveTuneWindow(doc, TuneChecks.Run(doc)), "115-old-save");
        await InDialog<FlexFuelWindow>(() => Click(RowOf(tune, "Flex fuel")!), async w =>
        {
            Check(Says(w, "map 2 becomes the ethanol map, so the Cancel button keeps map 1") && Says(w, "Map 2 keeps the tables it has now."), "old: flex fuel takes the second of two maps, and says so");
            await Shot(w, "116-old-flex");
            Click(ButtonNamed(w, "Turn on")!);
        });
        await Task.Delay(400);
        Check(doc.FlexOn && doc.MapsToPick == 1 && tune.OpenTable(MapSwitching.FirstTable) is { Table.Cells: 1 } && ((TreeView)tune.FindName("Tree")).Items.Cast<TreeNode>().Take(3).Select(n => n.Name).Order().SequenceEqual(new[] { "Ethanol Map", "Flex Fuel", "Map Switching" }), "old: then there's one map to pick, with one launch rpm");
        await Shot(main, "117-old-flex-on");
        while (doc.CanUndo) doc.Undo();
        doc.MarkSaved();
        main.Close();
    }

    /// <summary>Flex fuel: each ethanol sensor in its window, what turning it on brings, and what the Flash page asks.</summary>
    public static async Task Flex(MainWindow main, TuneDocument doc, string rom)
    {
        var tune = main.Tune;
        Button? Row() => RowOf(tune, "Flex fuel");
        TextBox After(DependencyObject w, string text) => Find<TextBox>(w).First(b => b.Parent is StackPanel p && p.Children.IndexOf(b) is var i && i + 1 < p.Children.Count && (p.Children[i + 1] as TextBlock)?.Text.StartsWith(text) == true);
        Check(Row()?.Content as string == "Set up…", "flex: ROM features offers it");
        await InDialog<FlexFuelWindow>(() => Click(Row()!), async w =>
        {
            var sensor = Find<ComboBox>(w).Single();
            Check(sensor.Items.Count == 6 && sensor.SelectedIndex == 0 && Find<TextBox>(w).Count(b => b.IsVisible) == 3 && Says(w, "never in a real ECU") && Says(w, "The EGR valve can't be used") && Says(w, "maps 1 to 3"), "flex: it starts with a CAN box you can buy, and says what hasn't been proven and why the EGR valve can't be used");
            await Shot(w, "130-flex-can");
            sensor.SelectedIndex = 2; await Task.Delay(100);
            Check(Find<TextBox>(w).Count(b => b.IsVisible) == 9 && Says(w, "11-bit ID"), "flex: any other box can be described");
            await Shot(w, "131-flex-other-box");
            sensor.SelectedIndex = 5; await Task.Delay(100);
            Check(Find<TextBox>(w).Count(b => b.IsVisible) == 5 && Says(w, "Codes for the rear O2 sensor or the catalyst may come on"), "flex: the rear O2 wire has a voltage range, and says what it costs");
            await Shot(w, "132-flex-rear-o2");
            sensor.SelectedIndex = 3; await Task.Delay(100);
            Check(Says(w, "The ECU goes by the other side for both"), "flex: a tumble valve wire says the other side has to work");
            await Shot(w, "133-flex-tumble");
            After(w, "V at 0%").Text = "0.25"; After(w, "V at 100%").Text = "4.75";
            Click(ButtonNamed(w, "Turn on")!);
        });
        await Task.Delay(500);
        Check(doc.Flex == FlexSettings.Usual with { Input = EthanolInput.LeftTumbleValve, LowVolts = 0.25, HighVolts = 4.75 }, "flex: it's on, with the sensor and voltages that were picked");
        Check(tune.Active?.TableName == "Target Boost [Ethanol]" && ((TreeView)tune.FindName("Tree")).Items.Cast<TreeNode>().Take(5).Select(n => n.Name).Order().SequenceEqual(new[] { "Ethanol Map", "Flex Fuel", "Map 2", "Map 3", "Map Switching" }), $"flex: the ethanol map's boost opens, and its folders are at the top ({string.Join(", ", ((TreeView)tune.FindName("Tree")).Items.Cast<TreeNode>().Take(6).Select(n => n.Name))})");
        Check(Row()?.Content as string == "Manage…" && tune.ChangedCount == 0 && RowOf(tune, "Map switching")?.Content as string == "Manage…", "flex: map switching came with it, and no table shows as changed");
        await Shot(main, "134-flex-on");
        foreach (var n in doc.Definition.Tables.Where(t => t.Name.EndsWith(" [Ethanol]") || t.Category == MapSwitching.FlexFolder).Select(t => t.Name))
            if (new TableEditor(tune.Session!, n).Table == null) Check(false, $"flex: {n} opens");
        var fuel = tune.OpenTable(MapSwitching.FuelTable)!;
        await Task.Delay(400);
        await Shot(main, "135-flex-fuel-table");
        Check(fuel.Table is { Cells: 14 }, "flex: the fuel table has a row for each 8% of ethanol");
        await InDialog<FlexFuelWindow>(() => Click(Row()!), async w =>
        {
            Check(Find<ComboBox>(w).Single().SelectedIndex == 3 && After(w, "V at 0%").Text == "0.25" && Says(w, "It's on."), "flex: its window opens as it was set");
            await Shot(w, "136-flex-manage");
            After(w, "% and up").Text = "40"; After(w, "%. Above it").Text = "45";
            Click(ButtonNamed(w, "Apply")!);
        });
        Check(doc.Flex is { Full: 40, Limit: 45 } && doc.UndoText == "Change flex fuel" && tune.Active?.TableName == MapSwitching.FuelTable, "flex: Apply changes it, and leaves the open table open");
        await InDialog(main, async w =>
        {
            Check(Says(w, "Maps 2, 3 and the ethanol map have their own folders") && Says(w, "you can't pick the ethanol map with Cancel") && Find<ComboBox>(w).All(c => c.Items.Count == 4 && (string)c.Items[3]! == "Ethanol map"), "flex: the map switching window calls the last map what it is");
            await Shot(w, "137-flex-maps-dialog");
        });
        await ShotDialog(new SaveTuneWindow(doc, TuneChecks.Run(doc)), "138-flex-save");
        await FlexLive(main);
        var file = Path.Combine(AppPaths.DataRoot, "my_flex.bin");
        File.WriteAllBytes(file, doc.BuildTune());
        while (doc.CanUndo) doc.Undo();
        await Task.Delay(500);
        Check(!doc.FlexOn && !doc.MapsOn && tune.Active == null && Row()?.Content as string == "Set up…", "flex: undoing it closes its tables");
        doc.MarkSaved();
        await FlashAsks(main, rom, file, "flex");
    }

    /// <summary>The ethanol in live data, on the simulator with this tune in it: a good reading, then a lost sensor.</summary>
    private static async Task FlexLive(MainWindow main)
    {
        main.SelectSimulator();
        await main.ConnectAsync();
        main.Go("live");
        await Until(() => main.Log.Buffer is { RowCount: > 40 } b && b.Get("ethanol", b.RowCount - 1) == 26, "flex: the ethanol content arrives in live data");
        var names = main.Log.Params.Select(p => p.Name).ToList();
        Check(new[] { "Ethanol Content", "Ethanol Sensor Status", "Ethanol Map Mix", "Ethanol Fuel Added" }.All(names.Contains) && !names.Contains("Ethanol CAN Slot"), "flex: live data has the four that matter by itself");
        await Task.Delay(400);
        Check(Says(main.Live, "good") && !Says(main.Live, "not a live reading"), "flex: the status is a word, not a number");
        await Shot(main, "139-flex-live");
        var catalog = main.Log.Catalog;
        await ShotDialog(new ChannelPickerWindow(catalog, main.Log.Params.Select(p => p.Id), LogSession.Automatic(catalog).Select(p => p.Id).ToList()), "139a-flex-channels");
        Settings.Current.LogChannelIds = new() { "subuds_J01", "subuds_J08" };
        bool added = LogSession.Selected(catalog).Select(p => p.Id).SequenceEqual(new[] { "subuds_J01", "subuds_J08", EthanolChannels.ContentId, EthanolChannels.StatusId });
        Settings.Current.NoEthanol = true;
        Check(added && LogSession.Selected(catalog).Count == 2, "flex: a set picked before flex fuel gets the ethanol too, until it's unticked");
        Settings.Current.LogChannelIds = new(); Settings.Current.NoEthanol = false;
        SimulatedDrive.EthanolLost = true;
        await Until(() => main.Alarms.History.Any(a => a.Kind == AlarmKind.Ethanol), "flex: the alarm goes off when the sensor is lost");
        await Task.Delay(300);
        Check(main.Alarms.Banner.IsVisible && Says(main.Live, "lost") && Says(main.Live, "not a live reading"), "flex: live data says the sensor is lost, and that the content isn't a live reading");
        await Shot(main, "139b-flex-lost");
        await ShotDialog(new AlarmsWindow(Settings.Current.Alarms), "139c-flex-alarms");
        SimulatedDrive.EthanolLost = false;
        await main.Connection.DisconnectAsync();
        main.Go("tune");
        await Task.Delay(300);
    }

    private const string LastMap = "Start on the last map used", Phone = "Let a phone set the launch rpm", EachMap = "Give each map its own";
    private static void Set(CheckBox box, bool on) { box.IsChecked = on; box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
    private static CheckBox Tick(DependencyObject w, string text) => Find<CheckBox>(w).Single(c => c.Content as string == text);

    public static async Task Run(MainWindow main, TuneDocument doc, string rom)
    {
        var tune = main.Tune;
        Button? Row() => RowOf(tune, "Map switching");
        await Shot(main, "80-maps-off");
        Check(Row()?.Content as string == "Set up…" && Find<TextBlock>(tune).Any(x => x.IsVisible && x.Text == "Map switching"), "maps: ROM features offers it");

        await InDialog(main, async w =>
        {
            await Shot(w, "81-maps-dialog-off");
            Check(Says(w, "Map switching has only run on one 2020 WRX so far.") && Says(w, "can then pick another one for each map, from 2,000 to 6,000 rpm, without writing the ROM again. One launch rpm for all maps, set from a phone, has worked on one 2020 WRX. One for each map has only run in an emulator, never in a real ECU."), "maps: the dialog says how little it has run on a car, and that a phone can set each map");
            // On a small screen the text scrolls and the buttons stay.
            Check(w.MaxHeight == SystemParameters.WorkArea.Height, "maps: the dialog can't be taller than the screen");
            double most = w.MaxHeight;
            w.MaxHeight = 640;
            await Shot(w, "81-maps-dialog-small-screen");
            var turnOn = ButtonNamed(w, "Turn on")!; var room = (FrameworkElement)w.Content; var scroll = Find<ScrollViewer>(w).First();
            Check(room.ActualHeight <= 640 && turnOn.TranslatePoint(new Point(0, turnOn.ActualHeight), room).Y <= room.ActualHeight && scroll.ScrollableHeight > 100, $"maps: on a small screen it scrolls, and its buttons stay in reach ({room.ActualHeight:0}, {scroll.ScrollableHeight:0})");
            w.MaxHeight = most;
            await Task.Delay(100);
            Check(scroll.ScrollableHeight == 0 || most < 860, "maps: and on a big one nothing scrolls");
            Click(ButtonNamed(w, "Turn on")!);
        });
        Check(doc.MapsOn && tune.Active?.TableName == MapSwitching.FirstTable, "maps: turning it on opens the launch rpm");
        await Task.Delay(500);
        await Shot(main, "82-maps-on");
        Check(((TreeView)tune.FindName("Tree")).Items.Cast<TreeNode>().Take(4).Select(n => n.Name).SequenceEqual(new[] { "Map Switching", "Map 2", "Map 3", "Map 4" }), "maps: its folders are at the top of the list");
        Check(Row()?.Content as string == "Manage…" && tune.ChangedCount == 0 && tune.StatusText().Label == "Tune", "maps: the ROM is a tune now, with no table changed");
        foreach (var n in doc.Definition.Tables.Where(t => t.Category?.StartsWith("Map") == true).Select(t => t.Name))
            if (new TableEditor(tune.Session!, n).Table == null) Check(false, $"maps: {n} opens");

        var ign = doc.Definition.Tables.First(t => t.Name.StartsWith("Primary Ignition")).Name;
        var second = tune.OpenTable(MapSwitching.NameIn(ign, 2))!;
        doc.SetValues(second.Table!, TableTools.Add(second.Table!, doc.Values(second.Table!), new CellRange(4, 6, 8, 10), -1.4), "test");
        second.Select(4, 6, 8, 10);
        await Task.Delay(500);
        await Shot(main, "83-maps-table");
        Check(tune.ChangedCount == 1 && !doc.IsChanged(doc.Table(ign)!), "maps: editing map 2 leaves map 1 alone");

        await InDialog(main, async w =>
        {
            var pick = Find<ComboBox>(w).ToList();
            pick[0].SelectedIndex = 1; pick[1].SelectedIndex = 1;
            Check(!ButtonNamed(w, "Copy")!.IsEnabled, "maps: a map can't be copied to itself");
            pick[1].SelectedIndex = 2;
            Click(ButtonNamed(w, "Copy")!);
            var last = Tick(w, LastMap);
            Check(last.IsChecked == false && !doc.StartsOnLastMap && Says(w, "after you change fuel"), "maps: it starts on map 1 until you tick the last map");
            last.IsChecked = true;
            last.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(Tick(w, Phone).IsChecked == false && !doc.PhoneRpm, "maps: a phone can't set the launch rpm unless it's ticked");
            Set(Tick(w, Phone), true);
            Check(doc.PhoneRpm && doc.UndoText == Phone && doc.StartsOnLastMap && doc.StateOf(doc.MapSwitching) == FeatureState.On, "maps: ticking it lets one, and leaves the rest alone");
            await Shot(w, "84-maps-dialog-on");
            Set(Tick(w, Phone), false);
            Check(!doc.PhoneRpm && doc.StartsOnLastMap && ButtonNamed(w, EachMap) == null, "maps: and it can be unticked");
        });
        Check(doc.StartsOnLastMap && doc.Values(doc.Table(MapSwitching.LastMapTable)!)[0] == 1, "maps: ticking it writes the setting");
        Check(doc.Values(doc.Table(MapSwitching.NameIn(ign, 3))!).SequenceEqual(doc.Values(second.Table!)), "maps: map 2 is copied to map 3");
        await ShotDialog(new SaveTuneWindow(doc, TuneChecks.Run(doc)), "85-maps-save");

        // Undoing all of it takes its tables away, and closes the ones that were open.
        var file = Path.Combine(AppPaths.DataRoot, "my_maps.bin");
        File.WriteAllBytes(file, doc.BuildTune());
        while (doc.CanUndo) doc.Undo();
        await Task.Delay(500);
        Check(!doc.MapsOn && tune.Active == null && Row()?.Content as string == "Set up…", "maps: undoing it closes its tables");
        await Shot(main, "86-maps-undone");

        // A tune from when the phone's number went for all maps
        var one = PhoneBefore.In(File.ReadAllBytes(file));
        RomLayout.Wrx2_5Mb.Checksum.Fix(one);
        var before = new TuneDocument("before.bin", one, doc.Definition, null);
        var old = new MapSwitchingWindow(before) { Owner = main };
        old.Show();
        await Task.Delay(400);
        await Shot(old, "88-maps-one-number");
        Check(Tick(old, Phone).IsChecked == true && Says(old, "In this tune the phone sets one launch rpm for all maps.") && !Says(old, "can then pick another one"), "maps: a tune with one number for all maps says so");
        if (ButtonNamed(old, EachMap) is not { IsEnabled: true } each) { Check(false, "maps: and offers one for each map"); return; }
        Click(each);
        await Task.Delay(300);
        await Shot(old, "89-maps-each-its-own");
        Check(before.PhoneRpm && !before.OnePhoneRpm && before.StateOf(before.MapSwitching) == FeatureState.On && Tick(old, Phone).IsChecked == true && ButtonNamed(old, EachMap) == null && Says(old, "can then pick another one for each map"), "maps: one click gives each map its own");
        old.Close();
        while (doc.CanRedo) doc.Redo();
        await Task.Delay(400);
        Check(doc.MapsOn && tune.OpenTable(MapSwitching.NameIn(ign, 3)) != null, "maps: redo brings them back");
        while (doc.CanUndo) doc.Undo();
        doc.MarkSaved();

        await FlashAsks(main, rom, file, "maps");
        main.Close();
    }

    /// <summary>The Flash page asks for a yes to this alone.</summary>
    private static async Task FlashAsks(MainWindow main, string rom, string file, string what)
    {
        SimulatedDrive.StartAt = 13;
        main.SelectSimulator();
        await main.ConnectAsync();
        await Until(() => main.Log.Buffer?.RowCount > 20, "live data arrives");
        main.Flash.LoadBackupFile(rom);
        main.Flash.UseFile(file);
        main.Go("flash");
        await Task.Delay(900);
        var write = ButtonNamed(main.Flash, "Write to the car")!;
        Click(ButtonNamed(main.Flash, "Turn the engine off")!);
        await Until(() => Find<TextBlock>(main.Flash).Any(x => x.Text == "The engine is off."), "the engine is seen off", 10);
        CheckBox? Box() => Find<CheckBox>(main.Flash).FirstOrDefault(c => (c.Content as TextBlock)?.Text.Contains("recover this ECU") == true);
        await Until(() => Box() != null, what + ": the Flash page asks about recovering the ECU", 10);
        await Task.Delay(500);
        await Shot(main, $"87-{what}-flash");
        Check(Says(main.Flash, "setting the launch rpm from a phone has only run in an emulator") == (what == "rolling"), what + ": it says so if a phone can set the launch rpm, which hasn't run in a real ECU");
        Check(!write.IsEnabled, what + ": it can't be written until that's ticked");
        Check(Says(main.Flash, "Flex fuel has only run in an emulator, never in a real ECU") == (what == "flex"), what + ": it says so if flex fuel is on, which hasn't run in a real ECU");
        Box()!.IsChecked = true;
        Box()!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Until(() => write.IsEnabled, what + ": ticking it allows the write", 10);
        main.Flash.UseFile(rom);
        await Until(() => Box() == null, what + ": a ROM without it doesn't ask", 10);
    }
}
