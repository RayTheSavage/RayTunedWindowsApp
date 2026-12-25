using System.Security.Cryptography;
using RayTuned.Core;

/// <summary>Rolling launch, on its own and as part of map switching, and all three features against each other, on the real LF9G002T ROM.</summary>
static class RollingChecks
{
    /// <summary>The factory ROM with rolling launch and a 4,000 rpm launch, and with map switching and its rolling launch, as they were tested in the emulator. RayTuned has to make exactly these, or that testing doesn't count.</summary>
    private const string TestedInTheEmulator = "c6a16a1779b73e1de7acbd2a874c0cf024d51fb407754c8ef68b43a25e3f44e1", MapsTestedInTheEmulator = "31c74e6fb3c6dc7532cc71563fea5b9de9b53a7e6acd72df3e0a8a3127c5f04a";

    public static void Run(Action<bool, string> check, byte[] rom, ResolvedDefinition def)
    {
        TuneDocument Open(byte[] r, StockStore? store = null) => new("rolling.bin", (byte[])r.Clone(), def, store);
        static bool Same(double a, double b) => Math.Abs(a - b) < 0.1;
        static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
        var doc = Open(rom);
        var roll = doc.Rolling;
        check(roll?.CalIds.Contains("LF9G002T") == true && !doc.RollingOn && !doc.RollingWorks && doc.StateOf(roll) == FeatureState.Off, "rolling: LF9G002T has it, and it starts off");
        if (roll == null) return;
        check(doc.WhyNot(roll) == null && roll.HighestRpm(rom) == 6650, $"rolling: it can be turned on in the factory ROM ({doc.WhyNot(roll)})");

        // ---- on, off, undo, redo
        int plain = doc.Definition.Tables.Count;
        doc.SetRollingLaunch(new(4000));
        check(Sha(doc.Work) == TestedInTheEmulator, $"rolling: turning it on makes the same ROM the emulator tested, byte for byte ({Sha(doc.Work)[..12]})");
        check(doc.RollingOn && doc.RollingWorks && !doc.LaunchOn && !doc.MapsOn && roll.StateOf(doc.Work) == FeatureState.On && doc.Definition.Tables.Count == plain + 18 && doc.UndoText == "Turn on rolling launch", $"rolling: it's on, and its settings appear ({doc.Definition.Tables.Count - plain})");
        var added = doc.Definition.Tables.Skip(plain).ToList();
        check(added.All(t => doc.Table(t.Name) != null) && added.All(RollingLaunch.Adds) && added.All(AddedCode.Adds) && !def.Tables.Any(RollingLaunch.Adds), $"rolling: every one of them opens ({string.Join("; ", added.Where(t => doc.Table(t.Name) == null).Select(t => t.Name))})");
        int moved = Enumerable.Range(0, rom.Length).Count(i => rom[i] != doc.Work[i] && rom[i] != 0xFF);
        check(moved == 12, $"rolling: 12 factory bytes change, and the rest is in empty space ({moved})");
        // Asleep with the engine off: nothing of ours is called at start-up, and every piece looks at the engine speed (FFF8EAE4) before anything else.
        bool Sleeps(byte[] w, params int[] pieces) => w.AsSpan(0xD6070, 0x290).SequenceEqual(rom.AsSpan(0xD6070, 0x290)) && pieces.All(p => w[p] == 0x01 && w[p + 1] == 0x80 && w[p + 2] == 0xEA && w[p + 3] == 0xE4);
        check(Sleeps(doc.Work, 0x20BC00, 0x20BDF0, 0x20BE80, 0x20BEE0), $"rolling: it adds nothing to the start-up code, and every piece checks the engine speed first ({Convert.ToHexString(doc.Work, 0x20BC00, 6)})");
        // The same feature from another version of RayTuned: the calls go somewhere else in the same space.
        var older = (byte[])doc.Work.Clone();
        foreach (var at in new[] { 0xDE59C + 4, 0xDD5E2 + 4, 0x100FEC + 4, 0x8ED90 + 2 }) older[at] ^= 0x04;
        check(AddedCode.In(older) is (RollingLaunch, FeatureState.Damaged) && AddedCode.In(rom) is (null, FeatureState.Off), "rolling: one from another version of RayTuned isn't taken for a ROM without it");
        var tune = doc.BuildTune();
        check(RomLayout.Wrx2_5Mb.Checksum.IsValid(tune) && RayTuneBlock.Find(tune) == null && rom.Take(0x6000).SequenceEqual(tune.Take(0x6000)), "rolling: the tune has valid checksums, no signature, and the same boot area");
        check(Enumerable.Range(0, rom.Length).First(i => rom[i] != tune[i]) >= 0x80000, "rolling: nothing before the factory program changes, so no table does");
        doc.Undo();
        check(!doc.RollingOn && doc.Work.SequenceEqual(rom) && doc.Definition.Tables.Count == plain && doc.Table(RollingLaunch.BoostTable) == null, "rolling: undo takes it out again");
        doc.Redo();
        check(doc.RollingOn && doc.Table(RollingLaunch.BoostTable) != null, "rolling: redo brings it back");
        doc.SetRollingLaunch(null);
        check(doc.Work.SequenceEqual(rom), "rolling: turning it off gives back the factory ROM, byte for byte");

        // ---- its settings
        doc.SetRollingLaunch(new(3500, 5000));
        double V(string n) => doc.Values(doc.Table(n)!)[0];
        bool psi = doc.Table(RollingLaunch.BoostTable)!.Codec.Units.Contains("psi");
        double Boost(double kpa) => psi ? (kpa - 101.325) * 0.1450377 : kpa;
        check(Same(V("Launch RPM"), 3500) && Same(V("Flat-Foot Shift RPM"), 5000) && roll.Read(doc.Work) == new LaunchSettings(roll.Read(doc.Work).Rpm, roll.Read(doc.Work).FlatFootRpm), "rolling: the two speeds are set as it's turned on");
        check(Math.Abs(V(RollingLaunch.BoostTable) - Boost(150)) < 0.1 && Math.Abs(V("Launch Boost Target") - Boost(150)) < 0.1 && V(RollingLaunch.TimeTable) == 5, $"rolling: boost targets read 150 kPa absolute, and the longest hold 5 seconds ({V(RollingLaunch.BoostTable):0.0}, {V(RollingLaunch.TimeTable)})");
        check(Math.Abs(V("Rolling Launch Pedal") - 80) < 0.4 && V("Rolling Launch Lowest Speed") == 40 && V("Rolling Launch Top Speed") == 180 && Same(V("Rolling Launch Lowest RPM"), 2500) && Same(V("Rolling Launch Highest RPM"), 5500), "rolling: so do its pedal, speeds and rpm range");
        check(Math.Abs(V("Launch and Flat-Foot Pedal") - 60) < 0.4 && V("Launch Top Speed") == 5 && V("Flat-Foot Lowest Speed") == 20 && V("Launch Timing Pull per kPa") == 0.5 && V("Launch Timing Pull Limit") == 25 && V("Launch Lowest Timing") == -15
            && V("Launch Timing Pull Time Limit") == 8 && Math.Abs(V("Launch Lowest Coolant Temperature") - (doc.Table("Launch Lowest Coolant Temperature")!.Codec.Units == "F" ? 158 : 70)) < 0.2, "rolling: and the launch control ones");
        doc.SetValues(doc.Table(RollingLaunch.TimeTable)!, new[] { (0, 3.0) }, "test");
        check(roll.StateOf(doc.Work) == FeatureState.On && Bytes.U16(doc.Work, 0x20C41C) == 300, "rolling: changing one writes where the code reads it, and doesn't look like damage");
        check(Says(() => doc.SetRollingLaunch(new(1000)))?.Contains("from 2,000 to 6,650") == true, "rolling: a launch rpm that won't work is refused");

        // ---- the checks before saving, saved and opened again, and compared
        check(TuneChecks.Run(doc).Contains(roll.NotProven) && roll.NotProven.StartsWith("Rolling launch is on. Rolling launch has only run on one 2020 WRX so far"), "rolling: saving says how much it has been tried");
        doc.SetValues(doc.Table(RollingLaunch.BoostTable)!, new[] { (0, Boost(197)) }, "test");
        var low = doc.Table("Overboost Limit")!;
        doc.SetValues(low, doc.Values(low).Select((v, i) => (i, v - (psi ? 9 : 62))).ToList(), "test");
        var says = TuneChecks.Run(doc);
        check(says.Any(w => w.StartsWith(RollingLaunch.BoostTable + ": is ") && w.Contains("the overboost limit")), $"rolling: a boost target above the overboost cut gets a warning ({string.Join(" | ", says.Select(s => s[..Math.Min(60, s.Length)]))})");
        doc.SetValues(doc.Table(RollingLaunch.TimeTable)!, new[] { (0, 0.0) }, "test");
        check(!TuneChecks.Run(doc).Any(w => w.StartsWith(RollingLaunch.BoostTable)) && doc.RollingOn && !doc.RollingWorks && !Summary(doc).Contains("Rolling launch is on: in gear"), "rolling: but not with rolling launch switched off");
        doc.Undo(); doc.Undo(); doc.Undo();
        var dir = Path.Combine(Path.GetTempPath(), "raytuned-rolling-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new StockStore(dir);
            store.Remember(rom);
            var saved = doc.BuildTune();
            check(AddedCode.In(saved) is (RollingLaunch, FeatureState.On), "rolling: the Flash page can tell it's in a file");
            var again = Open(saved, store);
            check(again.Status.Kind == RomKind.Tuned && again.CanEdit && again.RollingOn && again.ChangedTables().OrderBy(x => x).SequenceEqual(new[] { "Flat-Foot Shift RPM", "Launch RPM", RollingLaunch.TimeTable }), $"rolling: a saved tune opens again with it on ({string.Join(", ", again.ChangedTables())})");
            again.SetRollingLaunch(null);
            check(again.ChangedTables().Count == 0 && again.Work.Take(0x27F000).SequenceEqual(rom.Take(0x27F000)), "rolling: and it can still be turned off there");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
        var stock = Open(rom);
        check(RomCompare.Differences(doc, stock) is [{ Name: "Rolling launch", Note: "On here, Off there", CanCopy: false }], "rolling: comparing with a ROM without it says so, in one line");

        // ---- the AI helper is told, and can't touch it
        string Summary(TuneDocument d) { var s = new AiState(d, Array.Empty<string>(), null, new AiCar(), null, null, new StockStore(Path.GetTempPath()), false); return new AiHelper(() => s).Call("rolling", "tune_summary", System.Text.Json.JsonSerializer.SerializeToElement(new { })).Text; }
        check(Summary(doc).Contains("Rolling launch is on: in gear") && Summary(doc).Contains("to hold 3,500 rpm") && !Summary(stock).Contains("olling launch"), "rolling: the AI helper is told about it");
        check(AiLimits.Allowed(doc).SequenceEqual(AiLimits.Allowed(stock)) && added.All(t => AiLimits.KindOf(t.Name) == AiKind.None), "rolling: and can't change its settings");

        // ---- one at a time: each of the three against each of the others
        var steps = new (string Name, Action<TuneDocument> On, Func<TuneDocument, bool> Is, Action<TuneDocument> Off)[]
        {
            ("launch control", d => d.SetLaunchControl(new(4000)), d => d.LaunchOn, d => d.SetLaunchControl(null)),
            ("rolling launch", d => d.SetRollingLaunch(new(4000)), d => d.RollingOn, d => d.SetRollingLaunch(null)),
            ("map switching", d => d.SetMapSwitching(true, 4000, true), d => d.MapsOn, d => d.SetMapSwitching(false)),
        };
        for (int a = 0; a < steps.Length; a++)
        {
            var one = Open(rom); steps[a].On(one);
            check(AddedCode.For(one.Work).Count(c => c.Present(one.Work)) == 1 && AddedCode.For(one.Work).Count == 3, $"rolling: with {steps[a].Name} on, the other two aren't in the ROM at all");
            for (int b = 0; b < steps.Length; b++)
            {
                if (a == b) continue;
                var d = one.Copy();
                if (b < a)
                {
                    // The bigger one already does what the smaller one does.
                    var was = (byte[])d.Work.Clone();
                    check(Says(() => steps[b].On(d))?.Contains("of its own") == true && d.Work.SequenceEqual(was) && steps[a].Is(d), $"rolling: {steps[b].Name} is refused while {steps[a].Name} is on, and nothing changes");
                    continue;
                }
                steps[b].On(d);
                var fresh = Open(rom); steps[b].On(fresh);
                check(steps[b].Is(d) && !steps[a].Is(d) && d.Added!.StateOf(d.Work) == FeatureState.On, $"rolling: {steps[b].Name} takes the place of {steps[a].Name}");
                // Flat-foot shift was off in the one before, and stays off. Everything else has to be as if the one before was never there.
                var differ = Enumerable.Range(0, rom.Length).Where(i => d.Work[i] != fresh.Work[i]).ToList();
                check(b == 2 ? differ.All(i => i is >= 0x20CB40 and < 0x20CB80 && (i & 15) is 2 or 3) : differ.Count == 0, $"rolling: and leaves nothing of {steps[a].Name} behind ({differ.Count} bytes, {string.Join(" ", differ.Take(4).Select(i => i.ToString("X")))})");
                steps[b].Off(d);
                check(d.Work.SequenceEqual(rom), $"rolling: turning {steps[b].Name} off after that gives back the factory ROM");
            }
        }

        // ---- settings go along
        var go = Open(rom);
        go.SetLaunchControl(new(4200, 5100));
        go.SetValues(go.Table("Launch Top Speed")!, new[] { (0, 8.0) }, "test");
        go.SetRollingLaunch(new(4200, 5100));
        double[] G(string n) => go.Values(go.Table(n)!);
        check(Same(G("Launch RPM")[0], 4200) && Same(G("Flat-Foot Shift RPM")[0], 5100) && G("Launch Top Speed")[0] == 8, "rolling: launch control's settings go along to rolling launch");
        go.SetValues(go.Table(RollingLaunch.TimeTable)!, new[] { (0, 4.0) }, "test");
        go.SetValues(go.Table(RollingLaunch.BoostTable)!, new[] { (0, Boost(130)) }, "test");
        go.SetValues(go.Table("Rolling Launch Highest RPM")!, new[] { (0, 5000.0) }, "test");
        go.SetMapSwitching(true);
        check(go.MapsOn && go.RollingWorks && G("Launch RPM") is { Length: 4 } r && r.All(x => Same(x, 4200)) && G("Flat-Foot Shift RPM").All(x => Same(x, 5100)) && G("Launch Top Speed").All(x => x == 8), "rolling: and on to map switching, on every map");
        check(G(RollingLaunch.TimeTable)[0] == 4 && G(RollingLaunch.BoostTable) is { Length: 4 } bt && bt.All(x => Math.Abs(x - Boost(130)) < 0.1) && Same(G("Rolling Launch Highest RPM")[0], 5000), "rolling: with rolling launch still on, and its own settings");
        go.Undo();
        check(go.RollingOn && G("Launch RPM").Length == 1, "rolling: one undo brings rolling launch on its own back");

        // ---- as part of map switching
        var maps = Open(rom);
        maps.SetMapSwitching(true, null, true);
        check(Sha(maps.Work) == MapsTestedInTheEmulator, $"rolling: map switching with it is the ROM the emulator tested, byte for byte ({Sha(maps.Work)[..12]})");
        check(Sleeps(maps.Work, 0x20CB80, 0x20CEA0, 0x20CF30, 0x20CF90, 0x20CFE0), "rolling: map switching adds nothing to the start-up code either, and checks the engine speed first");
        check(maps.RollingWorks && !maps.RollingOn && maps.Values(maps.Table(RollingLaunch.TimeTable)!)[0] == 5 && Summary(maps).Contains("Rolling launch is on"), "rolling: it's on there, for 5 seconds at most");
        maps.SetMapRolling(false);
        check(!maps.RollingWorks && maps.UndoText == "Turn off rolling launch" && maps.MapSwitching!.StateOf(maps.Work) == FeatureState.On && !Summary(maps).Contains("Rolling launch is on"), "rolling: and can be turned off, which leaves the maps on");
        var off = Open(rom); off.SetMapSwitching(true);
        check(!off.RollingWorks && off.Work.SequenceEqual(maps.Work), "rolling: map switching comes with it off");
        maps.SetMapRolling(true); maps.CopyMap(1, 2);
        check(maps.RollingWorks && Says(() => stock.SetMapRolling(true)) != null, "rolling: it can go back on, and needs map switching to be there");
        var target = maps.Table(RollingLaunch.BoostTable)!;
        maps.SetValues(target, new[] { (2, Boost(197)) }, "test");
        var third = maps.Table(MapSwitching.NameIn("Overboost Limit", 3))!;
        maps.SetValues(third, maps.Values(third).Select((v, i) => (i, v - (psi ? 9 : 62))).ToList(), "test");
        check(TuneChecks.Run(maps).Count(w => w.StartsWith(RollingLaunch.BoostTable)) == 1 && TuneChecks.Run(maps).Any(w => w.StartsWith(RollingLaunch.BoostTable + ": map 3")), "rolling: each map's boost target is checked against that map's own overboost limit");

        // ---- ROMs it won't touch
        var other = (byte[])rom.Clone(); other[0x100000] ^= 1;
        check(roll.WhyNot(other)?.Contains("another tool") == true && Says(() => Open(other).SetRollingLaunch(new(4000))) != null, "rolling: it refuses a ROM whose program was changed");
        var full = (byte[])rom.Clone(); full[0x20C410] = 0;
        check(roll.WhyNot(full)?.Contains("already stored") == true, "rolling: it refuses when the space it needs is in use");
        var half = (byte[])doc.Work.Clone(); half[0x20BC30] ^= 1;
        RomLayout.Wrx2_5Mb.Checksum.Fix(half);
        var dam = Open(half);
        check(dam.StateOf(roll) == FeatureState.Damaged && TuneChecks.Run(dam).Contains(RollingLaunch.Broken) && steps.All(s => Says(() => s.On(dam)) == RollingLaunch.Broken), "rolling: a changed byte in the added code counts as damaged, and nothing can be turned on over it");
        foreach (var at in new[] { 0xDE59C, 0xDD5E2, 0x100FEC, 0x8ED90 })
        {
            var call = (byte[])doc.Work.Clone(); Array.Copy(rom, at, call, at, at == 0x8ED90 ? 4 : 6);
            check(AddedCode.In(call) is (RollingLaunch, FeatureState.Damaged), $"rolling: so does one without its change at {at:X}");
        }
        check(RollingLaunch.For("LF9G001T") == null && RollingLaunch.For(new byte[0x200000]) == null && RollingLaunch.For(rom[..0x200000]) == null, "rolling: other calibrations and part reads don't get it");
    }

    /// <summary>What it says as it refuses, or null if it doesn't.</summary>
    private static string? Says(Action a) { try { a(); return null; } catch (InvalidOperationException e) { return e.Message; } }
}
