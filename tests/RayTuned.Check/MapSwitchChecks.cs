using System.Security.Cryptography;
using RayTuned.Core;

/// <summary>Map switching and launch control, on the real LF9G002T ROM.</summary>
static class MapSwitchChecks
{
    /// <summary>The factory ROM with map switching on, as it was tested in the emulator. RayTuned has to make exactly this, or that testing doesn't count.</summary>
    private const string TestedInTheEmulator = "85f3632e039fce97c7b584c18787c6818e194619cd81d3b39d66a1bc949149a8", LastMapTestedInTheEmulator = "580a444be823e83c7d851ac568c5875868e6a8947f2b2b06fdd83c645a80b9ae";

    public static void Run(Action<bool, string> check, byte[] rom, ResolvedDefinition def)
    {
        TuneDocument Open(byte[] r, StockStore? store = null) => new("maps.bin", (byte[])r.Clone(), def, store);
        static bool Same(double a, double b) => Math.Abs(a - b) < 0.06;
        var doc = Open(rom);
        var maps = doc.MapSwitching;
        check(maps is { Maps: 4 } && maps.CalIds.Contains("LF9G002T") && doc.StateOf(maps) == FeatureState.Off, "maps: LF9G002T has it, and it starts off");
        if (maps == null) return;
        check(maps.WhyNot(rom) == null, $"maps: it can be turned on in the factory ROM ({maps.WhyNot(rom)})");

        // ---- on, off, undo, redo
        int plain = doc.Definition.Tables.Count;
        doc.SetMapSwitching(true);
        var sha = Convert.ToHexString(SHA256.HashData(doc.Work)).ToLowerInvariant();
        check(sha == TestedInTheEmulator, $"maps: turning it on makes the same ROM the emulator tested, byte for byte ({sha[..12]})");
        check(doc.MapsOn && doc.Definition.Tables.Count == plain + 21 + 78 * 3, $"maps: its tables appear ({doc.Definition.Tables.Count - plain})");
        check(doc.ChangedTables().Count == 0, $"maps: turning it on changes no table ({string.Join(", ", doc.ChangedTables().Take(4))})");
        // The dash needle has its own engine speed. The plain one goes to other control units too, so it has to stay the factory's.
        check(Bytes.U32(doc.Work, 0x1FD614) == 0x20CFE0 && Bytes.U32(rom, 0x1FD614) == 0x15BD18 && doc.Work.AsSpan(0x1336C0, 6).SequenceEqual(rom.AsSpan(0x1336C0, 6)), "maps: the map is shown through the dash needle's own engine speed, and the plain one is left alone");
        // The first version changed the plain one, which the needle doesn't use. A tune with it has to be made again.
        var first = (byte[])doc.Work.Clone();
        rom.AsSpan(0x1FD614, 4).CopyTo(first.AsSpan(0x1FD614)); Convert.FromHexString("020120D072E0").CopyTo(first, 0x1336C0);
        check(maps.StateOf(first) == FeatureState.Damaged && TuneChecks.Run(Open(first)).Contains(MapSwitching.Broken), "maps: a tune with the first version's rev counter code isn't taken for this one");
        var tune = doc.BuildTune();
        check(RomLayout.Wrx2_5Mb.Checksum.IsValid(tune) && RayTuneBlock.Find(tune) == null, "maps: the tune has valid checksums and no signature");
        check(rom.Take(0x6000).SequenceEqual(tune.Take(0x6000)), "maps: the boot area isn't touched");
        doc.Undo();
        check(!doc.MapsOn && doc.Work.SequenceEqual(rom) && doc.Definition.Tables.Count == plain && doc.Table(MapSwitching.FirstTable) == null, "maps: undo takes it out again, tables and all");
        doc.Redo();
        check(doc.MapsOn && doc.Table(MapSwitching.FirstTable) != null, "maps: redo brings it back");
        doc.SetMapSwitching(false);
        check(doc.Work.SequenceEqual(rom) && !doc.MapsOn, "maps: turning it off gives back the factory ROM, byte for byte");
        doc.SetMapSwitching(true);

        // ---- starting on the last map
        double Last() => doc.Values(doc.Table(MapSwitching.LastMapTable)!)[0];
        check(!doc.StartsOnLastMap && Last() == 0, "maps: it always starts on map 1, unless you ask");
        doc.SetStartOnLastMap(true);
        var remembers = Convert.ToHexString(SHA256.HashData(doc.Work)).ToLowerInvariant();
        check(remembers == LastMapTestedInTheEmulator, $"maps: starting on the last map is the ROM the emulator tested, byte for byte ({remembers[..12]})");
        check(doc.StartsOnLastMap && Last() == 1 && doc.UndoText == "Start on the last map" && maps.StateOf(doc.Work) == FeatureState.On, "maps: the table and the undo list say so");
        doc.SetStartOnLastMap(false);
        check(!doc.StartsOnLastMap && Convert.ToHexString(SHA256.HashData(doc.Work)).ToLowerInvariant() == TestedInTheEmulator, "maps: turning it off changes only that");
        var asked = Open(rom); asked.SetMapSwitching(true, null, null, true);
        check(asked.StartsOnLastMap && !asked.RollingWorks, "maps: it can be asked for as map switching is turned on");
        asked.SetMapSwitching(false);
        check(asked.Work.SequenceEqual(rom) && Throws(() => asked.SetStartOnLastMap(true)), "maps: it goes when map switching does, and needs it");
        doc.Undo(); doc.Undo();

        // ---- the tables it adds
        var added = doc.Definition.Tables.Skip(plain).ToList();
        check(added.All(t => doc.Table(t.Name) != null), $"maps: every table it adds opens ({string.Join("; ", added.Where(t => doc.Table(t.Name) == null).Select(t => t.Name + ": " + doc.TableError(t.Name)).Take(3))})");
        check(added.All(MapSwitching.Adds) && !def.Tables.Any(MapSwitching.Adds), "maps: it knows its own tables from the definition's");
        check(added.Select(t => t.Name).Distinct().Count() == added.Count && added.All(t => def.Tables.All(d => d.Name != t.Name)), "maps: their names are all their own");
        int alike = 0, copies = 0;
        foreach (var t in added.Where(t => t.Name.EndsWith(']')))
        {
            copies++;
            var one = doc.Table(t.Name[..t.Name.LastIndexOf(" [Map ", StringComparison.Ordinal)])!; var own = doc.Table(t.Name)!;
            if (one.Codec.Address != own.Codec.Address && one.Rows == own.Rows && one.Cols == own.Cols && doc.Values(one).SequenceEqual(doc.Values(own))) alike++;
        }
        check(copies == 234 && alike == copies, $"maps: maps 2 to 4 start the same as map 1 ({alike} of {copies})");
        var spans = added.Where(t => t.Name.EndsWith(']')).Select(t => doc.Table(t.Name)!.Codec).OrderBy(c => c.Address).ToList();
        check(spans.Zip(spans.Skip(1)).All(p => p.First.Address + p.First.Size <= p.Second.Address), "maps: no two of them overlap");
        double[] V(string n) => doc.Values(doc.Table(n)!);
        check(V("Launch RPM").All(v => Same(v, 4000)) && V("Flat-Foot Shift RPM").All(v => Same(v, 4500)) && doc.Table("Launch RPM")!.Y!.Labels(doc.Work).SequenceEqual(new[] { "Map 1", "Map 2", "Map 3", "Map 4" }), "maps: launch and flat-foot rpm read right, one row per map");
        check(V("Launch Timing Pull per kPa").All(v => Same(v, 0.5)) && V("Launch Timing Pull Limit").All(v => Same(v, 25)) && V("Launch Lowest Timing").All(v => Same(v, -15)) && V("Launch and Flat-Foot Pedal").All(v => Math.Abs(v - 60) < 0.3)
            && V("Launch Top Speed").All(v => v == 5) && V("Flat-Foot Lowest Speed").All(v => v == 20), "maps: so do the timing, pedal and speed settings");
        check(Same(V("Number of Maps")[0], 4) && Same(V("Map Change Hold Time")[0], 1) && Same(V("Launch Timing Pull Time Limit")[0], 8), "maps: and the ones every map shares");
        var boost = doc.Table("Launch Boost Target")!;
        double gauge = boost.Codec.Units.Contains("psi") ? (150 - 101.325) * 0.1450377 : 150;
        check(V("Launch Boost Target").All(v => Math.Abs(v - gauge) < 0.1), $"maps: the launch boost target is 150 kPa absolute ({V("Launch Boost Target")[0]:0.0} {boost.Codec.Units})");
        double warm = doc.Table("Launch Lowest Coolant Temperature")!.Codec.Units == "F" ? 158 : 70;
        check(Math.Abs(V("Launch Lowest Coolant Temperature")[0] - warm) < 0.2, $"maps: and the lowest coolant temperature 70 °C ({V("Launch Lowest Coolant Temperature")[0]:0.0})");

        // ---- editing one map leaves the others alone
        const string req = "Requested Torque (Drive Mode 1, Default)";
        var before = (byte[])doc.Work.Clone();
        var rpm = doc.Table("Launch RPM")!;
        doc.SetValues(rpm, new[] { (2, 3500.0) }, "test");
        var moved = Enumerable.Range(0, before.Length).Where(i => before[i] != doc.Work[i]).ToList();
        check(moved.Count > 0 && moved.All(i => i is 0x20CB60 or 0x20CB61) && Bytes.U16(doc.Work, 0x20CB60) == 17920, "maps: setting map 3's launch rpm writes that value and nothing between the maps");
        check(doc.ChangedTables().SequenceEqual(new[] { "Launch RPM" }) && doc.IsCellChanged(rpm, 2) && !doc.IsCellChanged(rpm, 1), "maps: and only that cell shows as changed");
        var third = doc.Table(MapSwitching.NameIn(req, 3))!;
        doc.SetValues(third, new[] { (0, doc.Values(third)[0] + 20) }, "test");
        check(doc.Values(doc.Table(req)!)[0] != doc.Values(third)[0] && doc.ChangedTables().Count == 2 && doc.IsChanged(third) && !doc.IsChanged(doc.Table(req)!), "maps: a table in map 3 can be edited without touching map 1");
        check(doc.StateOf(maps) == FeatureState.On && maps.StateOf(doc.Work) == FeatureState.On, "maps: tuning its tables doesn't make it look damaged");

        // ---- copying a map
        doc.CopyMap(3, 1);
        check(doc.Values(doc.Table(req)!).SequenceEqual(doc.Values(third)) && V("Launch RPM").Take(2).All(v => Same(v, 4000)), "maps: copying map 3 to map 1 copies its tables, not its launch settings");
        check(!TuneChecks.Run(doc).Any(w => w.Contains("Monitor")), "maps: and map 1's torque monitor copies go with it");
        doc.CopyMap(1, 4);
        check(V(MapSwitching.NameIn(req, 4)).SequenceEqual(V(req)), "maps: map 1 copies to map 4");
        doc.Undo(); doc.Undo();

        // ---- the checks before saving
        check(TuneChecks.Run(doc).Contains(maps.NotProven) && maps.NotProven.StartsWith("Map switching and launch control are on. Map switching has run on one 2020 WRX so far, for one drive. If "), "maps: saving says how little it has run on a car");
        var target = doc.Table(MapSwitching.NameIn("Target Boost", 2));
        if (target != null && doc.Table(MapSwitching.NameIn("Overboost Limit", 2)) is { } cut)
        {
            doc.SetValues(cut, doc.Values(cut).Select((v, i) => (i, v - 8)).ToList(), "test");
            doc.SetValues(target, doc.Values(target).Select((v, i) => (i, v + 0.5)).ToList(), "test");
            var says = TuneChecks.Run(doc);
            check(says.Any(w => w.StartsWith("Target Boost [Map 2]") && w.Contains("Overboost Limit [Map 2]")) && !says.Any(w => w.StartsWith("Target Boost:")), "maps: each map's boost is checked against its own overboost cut");
            doc.Undo(); doc.Undo();
        }
        doc.SetValues(boost, new[] { (0, boost.Codec.Units.Contains("psi") ? 14 : 197.0) }, "test");
        var low = doc.Table("Overboost Limit")!;
        doc.SetValues(low, doc.Values(low).Select((v, i) => (i, v - 9)).ToList(), "test");
        check(TuneChecks.Run(doc).Any(w => w.StartsWith("Launch Boost Target: map 1")), "maps: a launch boost target above the overboost cut gets a warning");
        doc.Undo(); doc.Undo();

        // ---- saved and opened again, and compared
        var dir = Path.Combine(Path.GetTempPath(), "raytuned-maps-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new StockStore(dir);
            store.Remember(rom);
            var saved = doc.BuildTune();
            var again = Open(saved, store);
            check(again.Status.Kind == RomKind.Tuned && again.CanEdit && again.MapsOn && again.Stock.SequenceEqual(rom), $"maps: a saved tune opens again as a tune of the factory ROM ({again.Status.Kind})");
            check(again.ChangedTables().OrderBy(x => x).SequenceEqual(doc.ChangedTables().OrderBy(x => x)), "maps: with the same tables changed");
            again.SetMapSwitching(false);
            check(again.ChangedTables().Count == 0 && again.Work.Take(0x27F000).SequenceEqual(rom.Take(0x27F000)), "maps: and it can still be turned off there");
            var alone = Open(saved);
            check(alone.MapsOn && alone.ChangedTables().Count == 0, $"maps: it opens without the factory ROM too ({alone.Status.Kind})");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
        var stock = Open(rom);
        var diffs = RomCompare.Differences(doc, stock);
        check(diffs.Count == 1 && diffs[0].Note == "On here, Off there" && !diffs[0].CanCopy, "maps: comparing with a ROM without it says so, in one line");

        // ---- turned on in a tune that's already changed
        var mine = Open(rom);
        var mode = mine.Table(req)!;
        mine.SetValues(mode, new[] { (5, mine.Values(mode)[5] + 15) }, "test");
        var edited = (byte[])mine.Work.Clone();
        mine.SetMapSwitching(true);
        check(mine.Values(mine.Table(MapSwitching.NameIn(req, 2))!).SequenceEqual(mine.Values(mode)) && mine.ChangedTables().Count == 4, $"maps: the other maps start from the tune, not from stock ({mine.ChangedTables().Count})");
        mine.SetMapSwitching(false);
        check(mine.Work.SequenceEqual(edited), "maps: turning it off keeps the tune's own changes");

        // ---- the AI helper can read the maps but not change them
        check(doc.Copy() is var c && c.MapsOn && c.ChangedTables().Count == doc.ChangedTables().Count, "maps: a copy of the tune has it on too");
        check(AiLimits.Allowed(doc).SequenceEqual(AiLimits.Allowed(stock)) && added.All(t => AiLimits.KindOf(t.Name) == AiKind.None), "maps: the AI helper can't change maps 2 to 4 or the launch settings");

        var state = new AiState(doc, Array.Empty<string>(), null, new AiCar(), null, null, new StockStore(Path.GetTempPath()), false);
        var ai = new AiHelper(() => state);
        AiReply Call(string tool, object a) => ai.Call("maps", tool, System.Text.Json.JsonSerializer.SerializeToElement(a));
        check(Call("tune_summary", new { }).Text.Contains("Map switching is on. The driver picks one of 4 maps"), "maps: the AI helper is told about the maps");
        string own2 = MapSwitching.NameIn(req, 2);
        check(Call("read_table", new { table = own2 }) is { Error: false } read && read.Text.Contains(own2) && !Call("read_table", new { table = own2, version = "saved" }).Error, "maps: and can read one");
        check(doc.Table(own2)!.Codec.Read(doc.Comparable(doc.Saved)).SequenceEqual(stock.Values(stock.Table(req)!)), "maps: before map switching went on, every map was the one there was");
        var blocked = AiLimits.Judge(doc, new[] { new AiTableChange(MapSwitching.NameIn("Target Boost", 2), "test", new[] { new AiCell(0, 0, 1) }) }, new AiCar(), null, Array.Empty<AiLog>(), Array.Empty<AiLog>());
        check(!blocked.Ok, "maps: a change it puts forward for map 2 is refused");

        // ---- ROMs it won't touch
        var other = (byte[])rom.Clone(); other[0x100000] ^= 1;
        check(maps.WhyNot(other)?.Contains("another tool") == true && Throws(() => Open(other).SetMapSwitching(true)), "maps: it refuses a ROM whose program was changed");
        var full = (byte[])rom.Clone(); full[0x20D000] = 0;
        check(maps.WhyNot(full)?.Contains("already stored") == true, "maps: it refuses when the space it needs is in use");
        var moved2 = (byte[])rom.Clone(); moved2[0x6B1F0 + 17] ^= 1;
        check(maps.WhyNot(moved2) != null, "maps: it refuses when a table has been moved");
        var half = (byte[])doc.Work.Clone(); half[0x20CC30] ^= 1;
        check(maps.StateOf(half) == FeatureState.Damaged, "maps: a ROM with a changed byte in the added code counts as damaged");
        var hook = (byte[])doc.Work.Clone(); Array.Copy(rom, 0x1C93C0, hook, 0x1C93C0, 8);
        check(maps.StateOf(hook) == FeatureState.Damaged && maps.StateOf(rom) == FeatureState.Off, "maps: so does one with part of it missing");
        var dam = Open(half);
        check(!dam.MapsOn && dam.StateOf(maps) == FeatureState.Damaged && TuneChecks.Run(dam).Contains(MapSwitching.Broken) && Throws(() => dam.SetMapSwitching(true)), "maps: and RayTuned says so and leaves it alone");
        check(MapSwitching.For("LF9G001T") == null && MapSwitching.For("LF79110N") == null && MapSwitching.For(new byte[0x200000]) == null, "maps: a calibration it hasn't been worked out for doesn't get it");
        check(MapSwitching.For(rom[..0x200000]) == null, "maps: nor does a read that stops after 2 MB");
    }

    private static bool Throws(Action a) { try { a(); return false; } catch (InvalidOperationException) { return true; } }
}
