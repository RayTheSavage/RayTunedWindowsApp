using System.Security.Cryptography;
using RayTuned.Core;

/// <summary>Launch control on its own, on the real LF9G002T ROM.</summary>
static class LaunchChecks
{
    /// <summary>The factory ROM with launch at 4,000 rpm and flat-foot shift at 4,500, as it was tested in the emulator. RayTuned has to make exactly this, or that testing doesn't count.</summary>
    private const string TestedInTheEmulator = "20acf581c6c785f7b37b0986d419c0b1e1bf47601b5ec4bea4f1f919d047ffbc";

    public static void Run(Action<bool, string> check, byte[] rom, ResolvedDefinition def)
    {
        TuneDocument Open(byte[] r, StockStore? store = null) => new("launch.bin", (byte[])r.Clone(), def, store);
        static bool Same(double a, double b) => Math.Abs(a - b) < 0.1;
        var doc = Open(rom);
        var launch = doc.Launch;
        check(launch?.CalIds.Contains("LF9G002T") == true && !doc.LaunchOn && doc.StateOf(launch) == FeatureState.Off, "launch: LF9G002T has it, and it starts off");
        if (launch == null) return;
        check(doc.WhyNot(launch) == null && launch.RevLimit(rom) == 6700 && launch.HighestRpm(rom) == 6650, $"launch: it can be turned on in the factory ROM, up to the rev limit ({doc.WhyNot(launch)} {launch.RevLimit(rom)} {launch.HighestRpm(rom)})");

        // ---- on, off, undo, redo
        int plain = doc.Definition.Tables.Count;
        doc.SetLaunchControl(new(4000, 4500));
        var sha = Convert.ToHexString(SHA256.HashData(doc.Work)).ToLowerInvariant();
        check(sha == TestedInTheEmulator, $"launch: turning it on makes the same ROM the emulator tested, byte for byte ({sha[..12]})");
        check(doc.LaunchOn && !doc.MapsOn && doc.StateOf(launch) == FeatureState.On && launch.StateOf(doc.Work) == FeatureState.On && doc.Definition.Tables.Count == plain + 5, "launch: it's on, and its five settings appear");
        int moved = Enumerable.Range(0, rom.Length).Count(i => rom[i] != doc.Work[i] && rom[i] != 0xFF);
        check(moved == 6, $"launch: only 6 bytes of the factory program change ({moved})");
        var tune = doc.BuildTune();
        check(RomLayout.Wrx2_5Mb.Checksum.IsValid(tune) && RayTuneBlock.Find(tune) == null && rom.Take(0x6000).SequenceEqual(tune.Take(0x6000)), "launch: the tune has valid checksums, no signature, and the same boot area");
        doc.Undo();
        check(!doc.LaunchOn && doc.Work.SequenceEqual(rom) && doc.Definition.Tables.Count == plain && doc.Table(LaunchControl.FirstTable) == null, "launch: undo takes it out again");
        doc.Redo();
        check(doc.LaunchOn && doc.Table(LaunchControl.FirstTable) != null, "launch: redo brings it back");
        doc.SetLaunchControl(null);
        check(doc.Work.SequenceEqual(rom), "launch: turning it off gives back the factory ROM, byte for byte");

        // ---- the speeds picked as it's set up
        double V(string n) => doc.Values(doc.Table(n)!)[0];
        doc.SetLaunchControl(new(3500));
        check(doc.LaunchOn && Same(V("Launch RPM"), 3500) && launch.Read(doc.Work) == new LaunchSettings(3500, null) && doc.UndoText == "Turn on launch control", "launch: the launch rpm is set as it's turned on, with flat-foot shift off");
        check(Bytes.U16(doc.Work, 0x20BF02) == 0xFFFF, "launch: flat-foot shift is off whatever the rev limit is");
        check(Math.Abs(V("Launch and Flat-Foot Pedal") - 60) < 0.3 && V("Launch Top Speed") == 5 && V("Flat-Foot Lowest Speed") == 20, "launch: the pedal and speed settings read right");
        doc.SetLaunchControl(new(3800, 5000));
        check(Same(V("Launch RPM"), 3800) && Same(V("Flat-Foot Shift RPM"), 5000) && doc.UndoText == "Set launch rpm to 3,800", "launch: both can be changed later");
        doc.SetValues(doc.Table("Launch RPM")!, new[] { (0, 4200.0) }, "test");
        check(launch.Read(doc.Work).Rpm == 4200 && launch.StateOf(doc.Work) == FeatureState.On, "launch: changing the table is the same thing");
        check(doc.ChangedTables().OrderBy(x => x).SequenceEqual(new[] { "Flat-Foot Shift RPM", "Launch RPM" }), $"launch: only what was picked counts as changed ({string.Join(", ", doc.ChangedTables())})");
        var was = (byte[])doc.Work.Clone();
        foreach (var bad in new LaunchSettings[] { new(0), new(1999), new(6700), new(9500), new(double.NaN), new(4000, 1000), new(4000, 7000) })
            check(Says(() => doc.SetLaunchControl(bad))?.Contains("from 2,000 to 6,650") == true && doc.Work.SequenceEqual(was), $"launch: {bad.Rpm}/{bad.FlatFootRpm} rpm is refused, and nothing changes");
        var limit = doc.Definition.Tables.FirstOrDefault(t => t.Address == 0x259FA)?.Name;
        check(limit != null, $"launch: the rev limit it goes by is one of the definition's tables ({limit})");
        if (limit != null && doc.Table(limit) is { } cut)
        {
            doc.SetValues(cut, new[] { (0, 7200.0) }, "test");
            check(launch.HighestRpm(doc.Work) == 7150 && Says(() => doc.SetLaunchControl(new(7100))) == null, "launch: it follows the tune's own rev limit");
            doc.Undo(); doc.Undo();
        }

        // ---- the checks before saving, saved and opened again, and compared
        check(TuneChecks.Run(doc).Contains(launch.NotProven) && launch.NotProven.StartsWith("Launch control is on. It has only run in an emulator"), "launch: saving says it hasn't run in a real ECU");
        var dir = Path.Combine(Path.GetTempPath(), "raytuned-launch-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new StockStore(dir);
            store.Remember(rom);
            var saved = doc.BuildTune();
            check(AddedCode.In(saved) is (LaunchControl, FeatureState.On) && AddedCode.In(rom) is (null, FeatureState.Off), "launch: the Flash page can tell it's in a file");
            var again = Open(saved, store);
            check(again.Status.Kind == RomKind.Tuned && again.CanEdit && again.LaunchOn && again.ChangedTables().Count == 2, $"launch: a saved tune opens again with it on ({again.Status.Kind})");
            again.SetLaunchControl(null);
            check(again.ChangedTables().Count == 0 && again.Work.Take(0x27F000).SequenceEqual(rom.Take(0x27F000)), "launch: and it can still be turned off there");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
        var stock = Open(rom);
        var diffs = RomCompare.Differences(doc, stock);
        check(diffs.Count == 1 && diffs[0].Name == "Launch control" && diffs[0].Note == "On here, Off there" && !diffs[0].CanCopy, "launch: comparing with a ROM without it says so, in one line");

        // ---- with map switching, which has launch control of its own
        var both = doc.Copy();
        check(both.LaunchOn && both.ChangedTables().Count == 2, "launch: a copy of the tune has it on too");
        both.SetMapSwitching(true);
        check(both.MapsOn && !both.LaunchOn && launch.StateOf(both.Work) == FeatureState.Off && doc.MapSwitching!.StateOf(both.Work) == FeatureState.On && both.Work[0x20BC00..0x20C000].All(b => b == 0xFF), "launch: map switching takes its place, all of it");
        check(both.Values(both.Table("Launch RPM")!) is { Length: 4 } v && v.All(x => Same(x, 4200)) && both.Values(both.Table("Flat-Foot Shift RPM")!).All(x => Same(x, 5000)), "launch: and keeps the speeds, on every map");
        check(both.WhyNot(launch)?.Contains("of its own") == true && Says(() => both.SetLaunchControl(new(4000))) != null, "launch: it can't be turned on along with map switching");
        check(RomCompare.Differences(both, doc) is var d2 && d2.Any(x => x.Name == "Map switching" && x.Note == "On here, Off there") && d2.Any(x => x.Name == "Launch control" && x.Note == "Off here, On there"), "launch: comparing the two says which has which");
        both.Undo();
        check(both.LaunchOn && both.Work.SequenceEqual(doc.Work) && both.Table("Launch RPM")!.Cells == 1, "launch: one undo brings it back as it was");
        both.Redo();
        both.SetMapSwitching(false);
        check(both.Work.SequenceEqual(rom), "launch: and turning map switching off leaves the factory ROM");
        both.SetMapSwitching(true, 3300);
        check(both.Values(both.Table("Launch RPM")!).All(x => Same(x, 3300)) && both.Values(both.Table("Flat-Foot Shift RPM")!).All(x => Same(x, 4500)), "launch: map switching can be given a launch rpm as it's set up too");
        check(Says(() => { both.SetMapSwitching(false); both.SetMapSwitching(true, 900); })?.Contains("from 2,000 to 6,650") == true && !both.MapsOn, "launch: and refuses one that won't work");
        var flat = Open(rom);
        flat.SetLaunchControl(new(4000)); flat.SetMapSwitching(true);
        check(flat.Values(flat.Table("Flat-Foot Shift RPM")!).All(x => x > 9000), "launch: flat-foot shift stays off if it was off");

        // ---- the AI helper, and ROMs it won't touch
        var state = new AiState(doc, Array.Empty<string>(), null, new AiCar(), null, null, new StockStore(Path.GetTempPath()), false);
        check(new AiHelper(() => state).Call("launch", "tune_summary", System.Text.Json.JsonSerializer.SerializeToElement(new { })).Text.Contains("Launch control is on: stopped, with the clutch in and the pedal down, it cuts cylinders to hold 4,200 rpm"), "launch: the AI helper is told about it");
        check(AiLimits.Allowed(doc).SequenceEqual(AiLimits.Allowed(stock)), "launch: and can't change its settings");
        var other = (byte[])rom.Clone(); other[0x100000] ^= 1;
        check(launch.WhyNot(other)?.Contains("another tool") == true && Says(() => Open(other).SetLaunchControl(new(4000))) != null, "launch: it refuses a ROM whose program was changed");
        var full = (byte[])rom.Clone(); full[0x20BD80] = 0;
        check(launch.WhyNot(full)?.Contains("already stored") == true, "launch: it refuses when the space it needs is in use");
        var half = (byte[])doc.Work.Clone(); half[0x20BC10] ^= 1;
        RomLayout.Wrx2_5Mb.Checksum.Fix(half);
        var dam = Open(half);
        check(launch.StateOf(half) == FeatureState.Damaged && !dam.LaunchOn && dam.StateOf(launch) == FeatureState.Damaged && dam.Damaged == launch && TuneChecks.Run(dam).Contains(LaunchControl.Broken), "launch: a changed byte in the added code counts as damaged, and RayTuned says so");
        check(Says(() => dam.SetLaunchControl(new(4000))) == LaunchControl.Broken && Says(() => dam.SetMapSwitching(true)) == LaunchControl.Broken, "launch: and leaves it alone, for map switching too");
        var call = (byte[])doc.Work.Clone(); Array.Copy(rom, 0xDE59C, call, 0xDE59C, 6);
        check(launch.StateOf(call) == FeatureState.Damaged, "launch: so does one with one of its two calls missing");
        check(LaunchControl.For("LF9G001T") == null && LaunchControl.For(new byte[0x200000]) == null && LaunchControl.For(rom[..0x200000]) == null, "launch: other calibrations and part reads don't get it");
    }

    /// <summary>What it says as it refuses, or null if it doesn't.</summary>
    private static string? Says(Action a) { try { a(); return null; } catch (InvalidOperationException e) { return e.Message; } }
}
