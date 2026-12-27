using RayTuned.Core;

/// <summary>Boost by gear: the factory's own torque limit for each gear, found in the ROM and shown as a table.</summary>
static class GearChecks
{
    private const int At = 0x25A16;

    public static void Run(Action<bool, string> check, byte[] rom, ResolvedDefinition def)
    {
        TuneDocument Open(byte[] r, StockStore? store = null) => new("gears.bin", (byte[])r.Clone(), def, store);
        static int Nm(byte[] r, int cell) => (int)Math.Round(Bytes.U16(r, At + 2 * cell) / 80.0 - 200);
        var doc = Open(rom);
        check(GearTorque.Find(rom) == At && doc.GearLimits is { Rows: 7, Cols: 1, X: null } && doc.Definition.Tables.Count(x => x.Name == GearTorque.Table || x.Address == At) == 1, "gears: the table is found in the ROM, and the definition has it once");
        if (doc.GearLimits is not { } t) return;
        check(t.Y!.Labels(rom).SequenceEqual(new[] { "Stopped", "1st", "2nd", "3rd", "4th", "5th", "6th" }) && t.Codec.Units == doc.Table("Maximum Torque (DAM)")!.Codec.Units, $"gears: a row for each gear, in the units of the table beside it ({t.Codec.Units})");
        check(doc.Values(t).All(v => Math.Abs(v - 258.1) < 0.1) && Enumerable.Range(0, 8).All(i => Nm(rom, i) == 350) && !doc.IsChanged(t) && doc.ChangedTables().Count == 0, "gears: it's 350 Nm in every gear from the factory, and nothing counts as changed");
        check(doc.Definition.Tables.Single(x => x.Name == t.Name) is { Level: 1 } d && d.Category == doc.Definition.Tables.First(x => x.Name == "Maximum Torque (DAM)").Category, "gears: it's with the other torque limits");
        check(t.Codec.Scaling is { Min: > 70 and < 80, Max: > 430 and < 450 }, "gears: it takes 100 to 600 Nm");

        // ---- changing it
        const double Lb = 0.7375621;
        void Set(TuneDocument x, int gear, double nm) => x.SetValues(x.GearLimits!, new[] { (gear, nm * Lb) }, "test");
        Set(doc, 3, 280);
        check(Nm(doc.Work, 3) == 280 && Enumerable.Range(0, rom.Length).Count(i => rom[i] != doc.Work[i]) <= 2 && doc.ChangedTables().SequenceEqual(new[] { GearTorque.Table }), "gears: 3rd at 280 Nm changes those two bytes and nothing else");
        check(TuneChecks.Run(doc).Count == 0 && AddedCode.In(doc.Work) is (null, FeatureState.Off), "gears: it's not added code, so there's nothing to warn about");
        // What the ROM's own program aimed for in the emulator, in 3rd at 4,000 rpm, with its intake temperature correction set to 1. (With the
        // factory's correction, 122/128 in the 49 °F air it was given, it aimed for 195.9, 176.3 and 157.3.)
        double Boost(TuneDocument x, double nm, int map = 1) => GearTorque.BoostWith(x, nm * Lb, map) is { } b && b.Last(p => p.Rpm <= 4000) is var lo && b.First(p => p.Rpm >= 4000) is var hi
            ? lo.Boost + (hi.Rpm > lo.Rpm ? (hi.Boost - lo.Boost) * (4000 - lo.Rpm) / (hi.Rpm - lo.Rpm) : 0) : double.NaN;
        var drove = new[] { (350, 205.6), (320, 185.0), (280, 165.0) };
        check(drove.All(x => Math.Abs(Boost(doc, x.Item1) - (x.Item2 - 101.325) * 0.1450377) < 0.02), $"gears: the boost it says a torque comes to is what the ECU's program aimed for ({string.Join(", ", drove.Select(x => $"{x.Item1} Nm {Boost(doc, x.Item1):0.0}"))} psi)");
        doc.Undo();
        check(doc.Work.SequenceEqual(rom), "gears: undo puts it back");
        bool refused = false; try { Set(doc, 1, 50); } catch (ArgumentException) { refused = true; }
        check(refused && doc.Work.SequenceEqual(rom), "gears: a torque too low to drive with is refused");

        // ---- saved, opened again, and compared
        Set(doc, 1, 250); Set(doc, 2, 300);
        var dir = Path.Combine(Path.GetTempPath(), "raytuned-gears-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new StockStore(dir); store.Remember(rom);
            var again = Open(doc.BuildTune(), store);
            check(RomLayout.Wrx2_5Mb.Checksum.IsValid(again.Work) && again.IsChanged(again.GearLimits!) && Math.Abs(again.Values(again.GearLimits!)[1] - 250 * Lb) < 0.05, "gears: a saved tune opens with its limits");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
        check(RomCompare.Differences(doc, Open(rom)) is [{ Name: GearTorque.Table, CanCopy: true }], "gears: comparing with another ROM lists it like any table");

        // ---- with each of the others, whichever comes first
        foreach (var (name, on, off) in new (string, Action<TuneDocument>, Action<TuneDocument>)[] {
            ("launch control", d => d.SetLaunchControl(new(4000)), d => d.SetLaunchControl(null)),
            ("rolling launch", d => d.SetRollingLaunch(new(4000)), d => d.SetRollingLaunch(null)),
            ("map switching", d => d.SetMapSwitching(true, null, true, true), d => d.SetMapSwitching(false)) })
        {
            var first = Open(rom); Set(first, 3, 280); on(first);
            var last = Open(rom); on(last); Set(last, 3, 280);
            check(first.Work.SequenceEqual(last.Work) && first.Added != null && first.Added.StateOf(first.Work) == FeatureState.On && first.GearLimits != null && first.IsChanged(first.GearLimits), $"gears: with {name} the order makes no difference, and both work");
            off(first);
            check(Nm(first.Work, 3) == 280 && first.ChangedTables().SequenceEqual(new[] { GearTorque.Table }), $"gears: turning {name} off leaves the limits");
            check(!TuneChecks.Run(last).Any(w => w.Contains(GearTorque.Table) && w.Contains("Stopped")), $"gears: with {name}, a limit in 3rd says nothing about a launch from a stop");
        }

        // ---- a launch that waits for more boost than its gear aims for
        List<string> About(TuneDocument d) => TuneChecks.Run(d).Where(w => w.Contains(GearTorque.Table)).ToList();
        var wait = Open(rom); wait.SetRollingLaunch(new(4000));
        check(About(wait).Count == 0, "gears: no warning with the factory's limits");
        Set(wait, 0, 200);
        check(About(wait) is [var one] && one.StartsWith("Launch Boost Target: is 7.1 psi") && one.Contains("at Stopped"), $"gears: a low limit for a standing car gets a warning about the launch boost ({string.Join(" | ", About(wait))})");
        wait.Undo(); Set(wait, 1, 200); Set(wait, 2, 340);
        check(About(wait) is [var two] && two.StartsWith("Rolling Launch Boost Target") && two.Contains("at 1st ") && !two.Contains("2nd"), $"gears: one for 1st only matters to a rolling launch ({string.Join(" | ", About(wait))})");
        var maps = Open(rom); maps.SetMapSwitching(true, null, true, true); Set(maps, 0, 200);
        maps.SetValues(maps.Table("Launch Boost Target")!, new[] { (1, 0.0) }, "test");
        check(About(maps).Count == 3 && !About(maps).Any(w => w.Contains("map 2")), $"gears: with map switching, each map's launch is looked at by itself ({About(maps).Count})");
        var milder = maps.Table(MapSwitching.NameIn("Target Boost", 2))!;
        maps.SetValues(milder, maps.Values(milder).Select((v, i) => (i, Math.Max(v - 2, -10))).ToArray(), "test");
        check(Math.Abs(Boost(maps, 350, 2) - (Boost(maps, 350) - 2)) < 0.1, "gears: the boost for a map comes from that map's own table");

        // ---- the AI helper can read it, but not change it
        var state = new AiState(maps, Array.Empty<string>(), null, new AiCar(), null, null, new StockStore(Path.GetTempPath()), false);
        check(new AiHelper(() => state).Call("gears", "tune_summary", System.Text.Json.JsonSerializer.SerializeToElement(new { })).Text.Contains("Boost by gear is in use") && !AiLimits.Allowed(maps).Contains(GearTorque.Table), "gears: the AI helper is told about it, and can't change it");

        // ---- where it isn't offered
        ResolvedDefinition For(string? box, List<TableDef>? tables = null) => new() { RomId = def.RomId with { Transmission = box }, Scalings = def.Scalings, Tables = tables ?? def.Tables, MissingIncludes = def.MissingIncludes, SourceFile = def.SourceFile, Format = def.Format };
        check(new[] { "CVT", "AT/CVT", "", null }.All(b => GearTorque.AddTo(For(b), rom) is (_, null)) && new[] { "MT", "6MT" }.All(b => GearTorque.AddTo(For(b), rom) is (_, GearTorque.Table)), "gears: only for a manual gearbox, because the ECU doesn't use it for others");
        ResolvedDefinition Newer(string id) => new() { RomId = def.RomId with { InternalIdString = id }, Scalings = def.Scalings, Tables = def.Tables, MissingIncludes = def.MissingIncludes, SourceFile = def.SourceFile, Format = def.Format };
        check(new[] { "LHBH000A", "LV9N101C", "ZA1JK00G" }.All(id => GearTorque.AddTo(Newer(id), rom) is (_, null)), "gears: only for the calibrations whose program was read, so not for a 2022 or newer WRX");
        // Jengacat's definitions have it since December 2026, with eight rows numbered 0 to 7. The window counted on seven and crashed.
        var listed = new ResolvedDefinition
        {
            RomId = def.RomId, MissingIncludes = def.MissingIncludes, SourceFile = def.SourceFile, Format = def.Format,
            Scalings = new(def.Scalings) { ["listed"] = new() { Name = "listed", Units = "ft-lb", ToExpr = "(x/80-200)*0.7375621", FromExpr = "(x/0.7375621+200)*80", Format = "0.0", StorageType = "uint16", Endian = "big" },
                ["gear"] = new() { Name = "gear", Units = "gear", ToExpr = "x", FromExpr = "x", Format = "0", StorageType = "uint8", Endian = "big" } },
            Tables = def.Tables.Where(x => x.Name != GearTorque.Table).Append(new()
            {
                Name = GearTorque.Table, Type = "2D", Level = 3, Scaling = "listed", Address = At, Category = "Torque & Throttle//Torque Limits & Engine Protection",
                Axes = new() { new TableDef { Name = "Gear", Type = "Y Axis", Elements = 8, Scaling = "gear", Address = At + 16 } },
            }).ToList(),
        };
        var theirs = new TuneDocument("gears.bin", (byte[])rom.Clone(), listed, null);
        check(theirs.GearLimits is { Rows: 7, Cols: 1 } g && g.Y!.Labels(rom).SequenceEqual(GearTorque.Rows) && g.Codec.Address == At && theirs.Definition.Tables.Count(x => x.Name == GearTorque.Table) == 1, "gears: a definition that has the table already gets the same seven named rows, once");
        theirs.SetMapSwitching(true, null, true, true);
        theirs.SetValues(theirs.GearLimits!, Enumerable.Range(0, 7).Select(i => (i, 200 * Lb)).ToArray(), "test");
        check(About(theirs).Count > 0 && theirs.Definition.Tables.Count(x => x.Name == GearTorque.Table) == 1, "gears: and saving works there with every gear lowered");
        check(GearTorque.AddTo(theirs.Definition, rom) is (var twice, GearTorque.Table) && twice.Tables.Count == theirs.Definition.Tables.Count, "gears: opening a tune with a definition that already went through this doesn't add it twice");
        var named = new List<TableDef>(def.Tables) { new() { Name = "Torque Limit (Gear)", Type = "2D", Scaling = def.Tables.First(x => x.Name == "Maximum Torque (DAM)").Scaling, Address = At, Axes = new() { new TableDef { Name = "Gear", Type = "Static Y Axis", StaticData = GearTorque.Rows.ToList() } } } };
        check(GearTorque.AddTo(For("MT", named), rom) is ({ } same, GearTorque.Table) && same.Tables.Count(x => x.Address == At) == 1, "gears: one that has it under another name doesn't show it twice");
        var moved = (byte[])rom.Clone(); moved[At + 16] = 9;
        check(GearTorque.Find(moved) == null && Open(moved).GearLimits == null && GearTorque.Find(new byte[0x280000]) == null && GearTorque.Find(rom[..0x20000]) == null, "gears: a ROM without it, or part of one, doesn't get it");
    }

    /// <summary>The same table in the other WRX ROMs: at its own address in each, and offered for the manuals.</summary>
    public static void Others(Action<bool, string> check, DefinitionLibrary lib, IEnumerable<string> files)
    {
        var known = new Dictionary<string, int>
        {
            ["LF75200S"] = 0x1D476, ["LF75300H"] = 0x1DEFA, ["LF75300S"] = 0x1DEFA, ["LF75301K"] = 0x1DEFA, ["LF75400S"] = 0x1DEFA, ["LF75402S"] = 0x1DEFA, ["LF75403S"] = 0x1DEFA, ["LF75402H"] = 0x1DEFA, ["LF75404S"] = 0x1DEFA, ["LF75404H"] = 0x1DEFA, ["LF79002P"] = 0x23C2A, ["LF79100P"] = 0x243EA, ["LF79101P"] = 0x243EA, ["LF79103P"] = 0x243EA,
            ["LF9C001P"] = 0x2442A, ["LF9C100P"] = 0x2442A, ["LF9C101P"] = 0x2442A, ["LF9C102P"] = 0x2442A, ["LF9D010h"] = 0x257B6, ["LF9D012h"] = 0x257B6, ["LF9G001T"] = 0x25A16, ["LF9G003T"] = 0x25A16, ["LF9K000E"] = 0x25A16,
            ["LF75500T"] = 0x1DEFA, ["LF79110N"] = 0x243EA, ["LF9C200N"] = 0x2442A, ["LF9D030g"] = 0x257B6, ["LF9G002S"] = 0x25A16, ["LF9K000D"] = 0x25A16,
        };
        int manual = 0, other = 0; var wrong = new List<string>(); var seen = new HashSet<string>();
        foreach (var f in files)
        {
            var rom = File.ReadAllBytes(f);
            if (lib.MatchesFor(rom).FirstOrDefault() is not { } m || m.RomId.InternalIdString is not { } id || !known.TryGetValue(id, out int at) || !seen.Add(id)) continue;
            var doc = new TuneDocument(f, rom, lib.Resolve(m), null);
            bool mt = m.RomId.Transmission?.EndsWith("MT") == true;
            if (GearTorque.Find(rom) != at || (doc.GearLimits != null) != mt || mt && (doc.GearLimits!.Codec.Address != at || doc.Values(doc.GearLimits).Any(v => Math.Abs(v - 258.1) > 0.1) || GearTorque.BoostWith(doc, 258.15) == null)) wrong.Add(id);
            if (mt) manual++; else other++;
        }
        if (seen.Count == 0) { Console.WriteLine("SKIP  gears: no other WRX ROMs here"); return; }
        check(wrong.Count == 0 && manual > 0, $"gears: {manual} other manual ROMs have it at their own address, and {other} automatics aren't offered it{(wrong.Count > 0 ? ": wrong in " + string.Join(", ", wrong) : "")}");
    }
}
