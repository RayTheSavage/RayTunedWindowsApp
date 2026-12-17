// Checks RayTuned.Core against the real ROMs and definitions in "Documents\GT86 Files" (never bundled).
// Prints PASS/FAIL per check and exits 1 if anything failed.
using RayTuned.Core;

var root = args.Length > 0 ? args[0] : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "GT86 Files");
int pass = 0, fail = 0;
void Check(bool ok, string what)
{
    if (ok) pass++; else fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
}

string wrxRoms = Path.Combine(root, "wrx-2015-2021", "stock-roms");
string wrxOwn = Path.Combine(root, "wrx-2015-2021", "raytuned-defs", "own");
string frsRoms = Path.Combine(root, "brz-frs-stock-roms", "roms");
string frsEf = Path.Combine(root, "brz-frs-definitions", "EcuFlash", "subaru standard");

// ---- Scaling expressions ----
Check(Math.Abs(new ScalingExpr("(x-128)/2").Eval(130) - 1) < 1e-12, "scaling (x-128)/2");
Check(Math.Abs(new ScalingExpr("x*0.0078125+-1").Eval(256) - 1) < 1e-12, "scaling with +-");
Check(Math.Abs(new ScalingExpr("1.5e2*x").Eval(2) - 300) < 1e-9, "scaling with exponent");
try { new ScalingExpr("x; DROP"); Check(false, "scaling rejects junk"); } catch (FormatException) { Check(true, "scaling rejects junk"); }

// ---- Stock ROMs classify as stock ----
foreach (var dir in new[] { wrxRoms, frsRoms })
{
    if (!Directory.Exists(dir)) { Console.WriteLine($"SKIP  {dir} not found"); continue; }
    int stock = 0, total = 0;
    var others = new List<string>();
    foreach (var f in Directory.GetFiles(dir, "*.bin"))
    {
        var rom = File.ReadAllBytes(f);
        if (RomLayout.For(rom) == null) continue;
        total++;
        var s = RomCheck.Classify(rom);
        if (s.Kind == RomKind.Stock) stock++; else others.Add($"{Path.GetFileName(f)}={s.Kind}");
    }
    Console.WriteLine($"      {Path.GetFileName(dir)}: {stock}/{total} stock. Others: {string.Join(", ", others)}");
    Check(stock >= (dir == wrxRoms ? 10 : 43), $"stock ROMs recognised in {Path.GetFileName(Path.GetDirectoryName(dir))}");
}

// ---- WRX: own definition, edit, build, re-check ----
void RoundTrip(string romPath, string defFolder, string tableHint)
{
    var lib = new DefinitionLibrary();
    lib.Folders.Add(defFolder);
    lib.Refresh();
    var rom = File.ReadAllBytes(romPath);
    var match = lib.MatchesFor(rom).FirstOrDefault();
    Check(match != null, $"{Path.GetFileName(romPath)}: definition found ({match?.SourceFile})");
    if (match == null) return;
    var def = lib.Resolve(match);
    var doc = new TuneDocument(romPath, rom, def);
    Check(doc.CanEdit, $"{Path.GetFileName(romPath)}: editable ({doc.Status.Kind})");
    int opened = 0, failed = 0, switches = 0;
    foreach (var t in def.Tables)
    {
        if (doc.IsSwitch(t)) { if (doc.Switch(t.Name) != null) switches++; else failed++; }
        else if (doc.Table(t.Name) != null) opened++; else failed++;
    }
    Console.WriteLine($"      {def.Tables.Count} tables: {opened} tables + {switches} switches open, {failed} can't");
    Check(opened > 100, $"{Path.GetFileName(romPath)}: tables open");

    // Pick a 3D table to edit.
    var table = def.Tables.Select(t => doc.Table(t.Name)).OfType<RomTable>()
        .Where(t => t.Rows > 2 && t.Cols > 2)
        .OrderByDescending(t => t.Name.Contains(tableHint, StringComparison.OrdinalIgnoreCase))
        .First();
    var v = doc.Values(table);
    var sel = new CellRange(0, 0, 1, 1);
    try { doc.SetValues(table, TableTools.Nudge(table, v, sel, 1), "test nudge"); }
    catch (ArgumentException) { doc.SetValues(table, TableTools.Nudge(table, v, sel, -1), "test nudge"); } // already at the top
    Check(doc.IsChanged(table) && doc.ChangedTables().Contains(table.Name), $"edit marks {table.Name} changed");
    doc.Undo();
    Check(!doc.IsChanged(table), "undo puts it back");
    doc.Redo();

    try { doc.SetValues(table, new[] { (0, 1e12) }, "too big"); Check(false, "huge value refused"); }
    catch (ArgumentException e) { Check(!doc.Values(table)[0].Equals(1e12), $"huge value refused: {e.Message}"); }

    // A switch, if this definition has one that reads as a known option.
    var sw = def.Tables.Where(doc.IsSwitch).Select(t => doc.Switch(t.Name)).OfType<SwitchTable>()
        .FirstOrDefault(s => s.Current(doc.Work) >= 0 && s.Options.Count > 1 && !(st0(s)));
    bool st0(SwitchTable s) => doc.Status.Layout!.TouchesProtected(s.Address, s.Length);
    if (sw != null)
    {
        int cur = sw.Current(doc.Work);
        doc.SetSwitch(sw, (cur + 1) % sw.Options.Count);
        Check(doc.IsChanged(sw) && sw.Current(doc.Work) == (cur + 1) % sw.Options.Count, $"switch \"{sw.Name}\" flips to {sw.Options[sw.Current(doc.Work)].Name}");
    }

    var tuned = doc.BuildTune();
    var st = RomCheck.Classify(tuned);
    // A finished tune carries no RayTuned marking: no signature block, and it reads back as a plain edited ROM.
    Check(st.Kind == RomKind.Unverified, $"saved tune carries no RayTuned marking ({st.Kind})");
    Check(RayTuneBlock.Find(tuned) == null, "no RAYTUNES signature is written into the tune");
    var layout = st.Layout!;
    Check(layout.Checksum.IsValid(tuned), "the saved tune's factory checksums are valid");
    bool protectedSame = layout.DoNotTouch.All(r =>
    {
        var area = layout.Checksum.Area(rom);
        for (int i = r.Start; i <= r.End; i++)
            if (tuned[i] != rom[i] && !(i >= area.Start && i <= area.End)) return false;
        return true;
    });
    Check(protectedSame, "protected areas untouched (checksum bytes aside)");

    // Re-open the tune: with no signature it reads as Unverified, so it edits only in expert mode. The edits
    // survive the round-trip through the file; it just no longer knows its factory base (by design now).
    var doc2 = new TuneDocument("tuned.bin", tuned, def);
    Check(!doc2.CanEdit && doc2.Status.Kind == RomKind.Unverified, "a reopened unmarked tune is view-only until expert mode");
    doc2.SetExpertMode(true);
    Check(doc2.CanEdit, "expert mode makes the reopened tune editable");
    var t2 = doc2.Table(table.Name)!;
    Check(doc2.Values(t2).SequenceEqual(doc.Values(table)), "the saved edits survive the round-trip");
    doc2.SetValues(t2, TableTools.Nudge(t2, doc2.Values(t2), new CellRange(2, 2, 2, 2), -1), "second edit");
    var tuned2 = doc2.BuildTune();
    Check(RomCheck.Classify(tuned2).Kind == RomKind.Unverified && RayTuneBlock.Find(tuned2) == null, "a second save is still unmarked");
}

var wrxRom = Path.Combine(wrxRoms, "LF75300H.bin");
if (File.Exists(wrxRom) && Directory.Exists(wrxOwn)) RoundTrip(wrxRom, wrxOwn, "timing");
else Console.WriteLine("SKIP  WRX round trip (files not found)");

var frsRom = Path.Combine(frsRoms, "ZA1JD00C.bin");
if (!File.Exists(frsRom)) frsRom = Directory.Exists(frsRoms) ? Directory.GetFiles(frsRoms, "*ZA1JD00C*").FirstOrDefault() ?? "" : "";
if (File.Exists(frsRom) && Directory.Exists(frsEf)) RoundTrip(frsRom, frsEf, "fuel");
else Console.WriteLine("SKIP  FR-S round trip (files not found)");

// ---- H4 NA (FR-S / BRZ / 86) definitions: the RomRaider platform file the in-app updater downloads splits
// into per-cal defs that match a real BRZ ROM and open its tables. Exercises the whole def pipeline offline. ----
{
    string h4naRR = @"C:\Users\Raymond\Desktop\GitHub Source Files\subaru-h4na-defs-0.1.5-beta\definitions\romraider\H4NA_BRZ_SH72531_RomRaider.xml";
    var brzBin = File.Exists(frsRom) ? frsRom : Path.Combine(frsRoms, "ZA1JD00C.bin");
    if (File.Exists(h4naRR) && File.Exists(brzBin))
    {
        var tmp = Path.Combine(Path.GetTempPath(), "raytuned-h4na-split");
        try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
        using (var fs = File.OpenRead(h4naRR))
        {
            int n = DefinitionsDownloader.SplitStreamAsync(fs, tmp).GetAwaiter().GetResult();
            Check(n > 1, $"H4 NA RomRaider file splits into per-cal defs ({n})");
        }
        var lib = new DefinitionLibrary();
        lib.Folders.Add(tmp);
        lib.Refresh();
        var brzRom = File.ReadAllBytes(brzBin);
        var match = lib.MatchesFor(brzRom).FirstOrDefault();
        Check(match != null, $"downloaded H4 NA def matches a real BRZ ROM ({Path.GetFileName(brzBin)} -> {match?.SourceFile})");
        if (match != null)
        {
            var def = lib.Resolve(match);
            var doc = new TuneDocument(brzBin, brzRom, def);
            int opened = def.Tables.Count(t => !doc.IsSwitch(t) && doc.Table(t.Name) != null);
            Check(opened > 100, $"BRZ opens its tables from the split H4 NA def ({opened})");
        }
        try { Directory.Delete(tmp, true); } catch { }
    }
    else Console.WriteLine("SKIP  H4 NA RomRaider split test (source file or BRZ ROM not found)");
}

// ---- BitwiseSwitch (on/off calibration switches like "EGR Enable") ----
{
    // Two switches sharing one byte, as the FA20DIT defs do (EGR Enable is bit 5 of a byte it shares).
    var xml =
        """
        <rom>
          <romid><xmlid>SW</xmlid></romid>
          <table type="BitwiseSwitch" name="EGR Enable" category="Switches" address="0x10"><bit position="5" name="Enabled"/></table>
          <table type="BitwiseSwitch" name="Byte-mate" category="Switches" address="0x10"><bit position="6" name="On"/></table>
          <table type="BitwiseSwitch" name="Two bits" category="Switches" address="0x11"><bit position="0" name="a"/><bit position="1" name="b"/></table>
        </rom>
        """;
    var parsed = DefinitionReader.Parse(xml).First();
    var def = DefinitionResolver.Resolve(parsed, new[] { parsed });
    var egrDef = def.Tables.First(t => t.Name == "EGR Enable");
    Check(egrDef.Bits.Count == 1 && egrDef.Bits[0].Position == 5 && egrDef.Bits[0].Name == "Enabled", "BitwiseSwitch <bit> is parsed");
    Check(SwitchTable.IsSwitch(def, egrDef), "a BitwiseSwitch reads as a switch");

    var egr = SwitchTable.Open(def, "EGR Enable");
    var mate = SwitchTable.Open(def, "Byte-mate");
    Check(egr.IsBitwise && egr.Mask == 0x20 && egr.Length == 1, "EGR Enable maps to bit 5 (mask 0x20)");
    Check(egr.Options.Count == 2 && egr.Options[1].Name == "Enabled", "the on state keeps the definition's bit name");

    var rom = new byte[0x20];
    rom[0x10] = 0x40;                 // the byte-mate (bit 6) already on, EGR off
    Check(egr.Current(rom) == 0 && mate.Current(rom) == 1, "reads EGR off while its byte-mate is on");
    var on = egr.NewBytes(rom, 1);
    Check(on.Length == 1 && on[0] == 0x60, "turning EGR on sets only bit 5, keeping the byte-mate's bit 6");
    rom[0x10] = on[0];
    Check(egr.Current(rom) == 1 && mate.Current(rom) == 1, "EGR now on, byte-mate untouched");
    Check(egr.NewBytes(rom, 0)[0] == 0x40, "turning EGR off clears only bit 5");

    // A multi-bit BitwiseSwitch can't be reduced to a single on/off, so it's refused (read-only), not guessed.
    bool readOnly = false;
    try { SwitchTable.Open(def, "Two bits"); } catch (InvalidDataException) { readOnly = true; }
    Check(readOnly, "a multi-bit switch is refused (read-only) rather than guessed");
}

// ---- Log channel selection (the "Choose channels to log" picker) ----
{
    var catalog = StandardParams.All; // stand-in for an ECU's available catalog
    var chosen = StandardParams.Chosen(catalog, new HashSet<string> { "rpm", "boost", "coolant" });
    var ids = chosen.Select(p => p.Id).ToHashSet();
    Check(ids.Contains("rpm") && ids.Contains("boost") && ids.Contains("coolant"), "picked channels are logged");
    Check(ids.Contains("map") && ids.Contains("baro"), "a derived pick (boost) pulls in its inputs (map, baro)");
    Check(StandardParams.Chosen(catalog, new HashSet<string>()).Count == 0, "no picks -> empty (caller falls back to automatic)");
    Check(StandardParams.Chosen(catalog, new HashSet<string> { "nonesuch" }).Count == 0, "unknown ids -> empty (stale pick ignored)");
}

// ---- Tools ----
{
    var def = new ResolvedDefinition
    {
        RomId = new RomId { XmlId = "T" },
        Scalings = new() { ["s"] = new Scaling { Name = "s", ToExpr = "x", FromExpr = "x", StorageType = "uint8" } },
        Tables = new() { new TableDef { Name = "t", Type = "3D", Address = 0, Axes = new() { new TableDef { Name = "X", Type = "X Axis", Elements = 3, StaticData = new() { "a", "b", "c" } }, new TableDef { Name = "Y", Type = "Y Axis", Elements = 3, StaticData = new() { "a", "b", "c" } } }, Scaling = "s" } },
        MissingIncludes = new(),
    };
    var t = RomTable.Open(def, "t");
    var v = new double[] { 0, 0, 10, 0, 0, 0, 20, 0, 40 };
    var r = TableTools.Interpolate(t, v, new CellRange(0, 0, 2, 2), null, null).ToDictionary(p => p.Item1, p => p.Item2);
    Check(Math.Abs(r[1] - 5) < 1e-9 && Math.Abs(r[4] - 17.5) < 1e-9 && Math.Abs(r[7] - 30) < 1e-9, "interpolate fills from corners");
    var p = TableTools.Paste(t, new CellRange(1, 1, 1, 1), "1\t2\n3\t4\t5");
    Check(p.Count == 4 && p[0] == (4, 1.0) && p[3] == (8, 4.0), "paste clips to the table");
}

// ---- ISO-TP framing round-trip ----
{
    var payload = new byte[100];
    for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 7 + 3);
    var frames = IsoTp.Segment(0x7E0, payload);
    // First frame 0x10, rest 0x2n consecutive; reassemble by hand the way the ECU would.
    var reassembled = new List<byte>();
    reassembled.AddRange(frames[0].Data.Skip(2)); // 6 bytes after the 2-byte header
    foreach (var f in frames.Skip(1)) reassembled.AddRange(f.Data.Skip(1));
    Check(frames[0].Data[0] == 0x10 && reassembled.Take(100).SequenceEqual(payload), "ISO-TP segments and reassembles a 100-byte message");
    var single = IsoTp.Segment(0x7E0, new byte[] { 0xBF });
    Check(single.Count == 1 && single[0].Data[0] == 0x01 && single[0].Data.Length == 8, "ISO-TP single frame is padded to 8 bytes");
}

// ---- Simulator: connect, identify, back up the ROM (exercises ISO-TP both directions) ----
{
    var backup = SimulatedRom.Stock();
    var session = new EcuSession(new SimulatedTransport(new SimulatedEcu(() => backup)));
    var info = session.ConnectAsync().GetAwaiter().GetResult();
    Check(info.Vin == SimulatedEcu.Vin, "sim connect reads the VIN (multi-frame)");
    Check(info.Vehicle.Platform == Platform.WrxVa, "sim VIN identifies a 2016 WRX");
    Check(info.SupportedPids.Contains(0x42) && info.RomId != null, "sim reports supported PIDs and an SSM ROM ID");
    Check(info.IsSubaruEcu, "sim is recognised as a Subaru ECU");

    var rom = session.BackupRomAsync().GetAwaiter().GetResult();
    Check(rom.Rom.Length == SimulatedRom.Size && rom.Rom.AsSpan().SequenceEqual(backup), "sim ROM backup reads all 0x140000 bytes, twice, matching");
    session.CloseAsync().GetAwaiter().GetResult();
}

// ---- Vehicle detection from VIN (2015–2026 WRX) ----
Check(VehicleDetector.Detect("JF1VA1C60G9812345").Platform == Platform.WrxVa, "2016 WRX -> WrxVa");
Check(VehicleDetector.Detect("JF1VA1C60L9812345").Platform == Platform.WrxVaLate, "2020 WRX -> WrxVaLate (2.5MB)");
Check(VehicleDetector.Detect("JF1VA2C60G9812345").Platform == Platform.WrxStiVa, "2016 STI -> WrxStiVa");
{
    var vb = VehicleDetector.Detect("JF1VB2C60T9812345"); // 2026
    Check(vb.Platform == Platform.WrxVb && vb.Year == 2026, "2026 WRX (VB) -> WrxVb, year 2026");
}
Check(VehicleDetector.Detect("1HGCM82633A004352").Platform == Platform.Other, "non-Subaru VIN -> Other");
Check(VehicleDetector.Detect("too-short").Platform == Platform.Unknown, "bad VIN -> Unknown");
Check(VehicleDetector.Detect("JF1VA1C60G9812345").TuningSupported && !VehicleDetector.Detect("JF1VB2C60T9812345").TuningSupported,
    "tuning supported on VA, not yet on VB");

// ---- Live data: parameter catalog, address book, polling engine, CSV logging ----
{
    // Parameter decoders turn raw bytes into the right physical value.
    double Dec(string id, params int[] bytes) => StandardParams.Get(id)!.Decode(bytes.Select(b => (byte)b).ToArray());
    Check(Math.Abs(Dec("rpm", 0x2E, 0xE0) - 3000) < 1e-6, "rpm decode (0x2EE0/4 = 3000)");
    Check(Math.Abs(Dec("timing", 158) - 15) < 1e-6, "timing decode (158/2-64 = 15)");
    Check(Math.Abs(Dec("ssmDam", 16) - 1.0) < 1e-6, "SSM DAM decode (16/16 = 1.0)");
    Check(Math.Abs(StandardParams.TargetBoostPsi(0xBF71) - 15.0) < 0.2, "SSM target boost ≈ 15 psi");
    Check(StandardParams.Get("boost")!.Source is ParamSource.Derived, "boost is a derived parameter");

    // SSM address book: standard FA20DIT values are ROM-independent; boost block needs the cal ID.
    Check(SsmAddressBook.Address("4A10C0D007", "ssmDam") == 0xF9, "FA20DIT DAM address is ROM-independent");
    Check(SsmAddressBook.Address("4A10C0D007", "targetBoost") == null, "target boost needs a cal ID");
    Check(SsmAddressBook.Address("4A10C0D007", "targetBoost", "LF75300H") == 0xF8B396 + 0x2A, "target boost address from cal ID");

    // Availability honours supported PIDs and known SSM addresses.
    var pids = new HashSet<int> { 0x0C, 0x0B, 0x33, 0x0E };
    Check(StandardParams.IsAvailable(StandardParams.Get("rpm")!, pids), "rpm available when PID 0x0C present");
    Check(StandardParams.IsAvailable(StandardParams.Get("boost")!, pids), "boost available when MAP+baro present");
    Check(!StandardParams.IsAvailable(StandardParams.Get("maf")!, pids), "maf unavailable without PID 0x10");

    // WithInputs pulls in a derived parameter's dependencies.
    var withInputs = StandardParams.WithInputs(new[] { StandardParams.Get("boost")! });
    Check(withInputs.Any(p => p.Id == "map") && withInputs.Any(p => p.Id == "baro"), "logging boost also logs MAP and baro");

    // Poll the simulator and check decoded live values, then log to CSV.
    var sim = new EcuSession(new SimulatedTransport(new SimulatedEcu()));
    var info = sim.ConnectAsync().GetAwaiter().GetResult();
    var available = StandardParams.Available(info.SupportedPids, info.RomId, info.CalId);
    Check(available.Count > 20, $"sim offers a full parameter set ({available.Count})");
    Check(available.Any(p => p.Source is ParamSource.Ssm), "sim offers SSM parameters (ROM ID SIM01)");

    var chosen = StandardParams.WithInputs(new[]
    {
        StandardParams.Get("rpm")!, StandardParams.Get("boost")!, StandardParams.Get("afr")!,
        StandardParams.Get("timing")!, StandardParams.Get("stft")!, StandardParams.Get("ltft")!,
        StandardParams.Get("ssmDam")!,
    });
    var engine = new LogEngine(sim.Ecu, info, chosen);
    var sample = engine.ReadOnceAsync().GetAwaiter().GetResult();
    Check(Math.Abs(sample["rpm"] - 3000) < 1e-6, "engine reads 3000 rpm over OBD");
    Check(Math.Abs(sample["boost"] - 11.6) < 0.2, "engine computes boost ≈ 11.6 psi from MAP-baro");
    Check(Math.Abs(sample["afr"] - 14.7) < 0.1, "engine computes AFR ≈ 14.7 from lambda");
    // stft and ltft sit either side of the 4-byte lambda PID in one request: a regression guard
    // against mis-reading the multi-byte PID length and swallowing the next value.
    Check(sample.ContainsKey("stft") && sample.ContainsKey("ltft"), "engine reads both fuel trims around the 4-byte lambda PID");
    Check(Math.Abs(sample["ssmDam"] - 1.0) < 1e-6, "engine reads DAM 1.0 over SSM (0xA8)");

    var logDir = Path.Combine(Path.GetTempPath(), "raytuned_logtest_" + Guid.NewGuid().ToString("N"));
    var logger = new DataLogger(logDir);
    var writer = logger.Start(chosen, info, "test");
    for (int i = 0; i < 5; i++) writer.Write(new LogSample(i * 20, engine.ReadOnceAsync().GetAwaiter().GetResult()));
    writer.Close();
    sim.CloseAsync().GetAwaiter().GetResult();

    var lines = File.ReadAllLines(writer.CsvPath);
    Check(lines.Length == 6 && lines[0].StartsWith("Time (msec),Engine Speed (rpm)"), "CSV has a header and 5 rows, RomRaider-style");
    Check(lines[0].Contains("Boost (psi)") && lines[0].Contains("Knock Learning (DAM)"), "CSV columns match chosen parameters");
    var meta = File.ReadAllText(DataLogger.MetaFor(writer.CsvPath));
    Check(meta.Contains("\"romId\": \"53494D3031\"") && meta.Contains("\"samples\": 5"), "meta.json records ROM ID and sample count");
    try { Directory.Delete(logDir, true); } catch { /* temp cleanup */ }
}

// ---- UDS logging: scaling modulo, SUBUDS plan/parse, Mode22, end-to-end over the simulator ----
{
    // ScalingExpr now supports % (signed-byte conversions use it).
    Check(Math.Abs(new ScalingExpr("((x+128)%256-128)*0.3515625").Eval(252) - (-1.40625)) < 1e-9, "scaling supports % (signed byte)");
    try { new ScalingExpr("x; DROP"); Check(false, "scaling still rejects junk"); } catch (FormatException) { Check(true, "scaling still rejects junk"); }

    // SUBUDS plan packs RAM addresses into dynamic identifiers.
    var plan = SubUds.Plan(new List<SubUds.Need> { new("a", 0xFFF8A79A, 1), new("b", 0xFFF8A7A7, 1) });
    Check(plan.Dids.Count == 1 && plan.Dids[0] == 0xF300, "SUBUDS plan builds one identifier starting at F300");
    Check(plan.ReplyLength == 5, "SUBUDS reply layout is 0x62 + echo + two single bytes");

    // Mode22 parse splits a reply by known lengths.
    var parsed = Mode22.Parse(new byte[] { 0x62, 0xF4, 0x0C, 0x2E, 0xE0 }, new List<(int, int)> { (0xF40C, 2) });
    Check(parsed != null && parsed[0xF40C].SequenceEqual(new byte[] { 0x2E, 0xE0 }), "Mode22 parses a DID reply");

    // Parse the real RomRaider SUBUDS definition for the 2015-2021 WRX, if present.
    string subudsFile = Path.Combine(root, "wrx-2015-2021", "subaru-dit-defs", "logger", "DIT_Logger_SUBUDS.xml");
    if (File.Exists(subudsFile))
    {
        var defs = SubUdsDef.ParseFile(subudsFile);
        Check(defs.Count > 50, $"SUBUDS def parses ({defs.Count} params)");

        // The robust finder (direct File.Exists first, then a name scan) locates the def without the plain
        // *SUBUDS*.xml recursive glob, which was seen to miss a present file in one long-running process.
        var subudsDir = Path.GetDirectoryName(subudsFile)!;
        var found = SubUdsDef.FindSubUdsFile(subudsDir);
        Check(found != null && Path.GetFileName(found).Contains("SUBUDS", StringComparison.OrdinalIgnoreCase),
            "FindSubUdsFile locates the SUBUDS def (robust, not the plain glob)");
        Check(SubUdsDef.LoadFromFolders(new List<string> { subudsDir }).Count == defs.Count,
            "LoadFromFolders finds the same SUBUDS def via the robust finder");
        // Match the knock channels by NAME, not ecuparam id: upstream has renumbered ids (L04/L05 → E10/E12),
        // so id-based assertions are brittle. FBKC/FLKC names are stable.
        var fbkc = defs.FirstOrDefault(d => d.Name.Contains("Feedback Knock"));
        Check(fbkc != null, "SUBUDS def has Feedback Knock Correction");
        var forEcu = SubUdsDef.ForEcu(defs, "A629A07407"); // an ECU id listed in the file
        Check(forEcu.Any(p => p.Name.Contains("Feedback Knock")) && forEcu.Any(p => p.Name.Contains("Fine Learning Knock")),
            "SUBUDS knock corrections available for a real ECU id");
        var tunedId = SubUdsDef.ForEcu(defs, "A629A074FF"); // a flashed (Cobb) ROM bumps the last byte; base layout unchanged
        Check(tunedId.Any(p => p.Name.Contains("Feedback Knock")), "SUBUDS matches a flashed/Cobb ROM ID by its first 4 bytes");

        // The owner's real Cobb-flashed 2020 WRX reports CD29B07087. The def groups the stock CD29B07207 with
        // CD29B07007/CD29A07107/CD29B07107 at one shared address, so the longest-leading-run resolver matches the
        // flashed id to that group and lands on the same RAM addresses.
        var stockCd29 = SubUdsDef.ForEcu(defs, "CD29B07207");
        var cobbCd29 = SubUdsDef.ForEcu(defs, "CD29B07087");
        Check(cobbCd29.Any(p => p.Name.Contains("Feedback Knock")) && cobbCd29.Any(p => p.Name.Contains("Fine Learning Knock")),
            "SUBUDS matches the owner's Cobb ROM ID CD29B07087 (near-match)");
        // FBKC/FLKC default on, resolved by name — independent of the ecuparam id scheme.
        Check(cobbCd29.Where(p => p.Name.Contains("Feedback Knock") || p.Name.Contains("Fine Learning Knock")).All(p => p.DefaultOn)
              && cobbCd29.Any(p => p.DefaultOn),
            "FBKC/FLKC default on (name-based, not id-based)");
        var sFbkc = stockCd29.FirstOrDefault(p => p.Name.Contains("Feedback Knock"));
        var cFbkc = cobbCd29.FirstOrDefault(p => p.Name.Contains("Feedback Knock"));
        Check(sFbkc != null && cFbkc != null && (cFbkc.Source as ParamSource.SubUds)?.Address == (sFbkc.Source as ParamSource.SubUds)?.Address,
            "Cobb CD29B07087 resolves to the SAME FBKC RAM address as stock CD29B07207");

        // Safety: a near-match must not guess when the shortened prefix spans different addresses, and an ID
        // sharing nothing with the def resolves to nothing (falls back to OBD/SSM rather than wrong RAM).
        Check(SubUdsDef.ForEcu(defs, "FFFFFFFFFF").Count == 0, "an unknown ECU id matches no SUBUDS params (no bad guess)");
    }
    else Console.WriteLine("SKIP  DIT_Logger_SUBUDS.xml not found");

    // H4 NA (FR-S / BRZ / 86) SUBUDS logging: the H4NA logger is embedded and merged with the DIT one. Its
    // params are 4-byte IEEE-754 floats keyed by ECU id, so a BRZ ECU resolves H4 NA addresses and a WRX ECU
    // still resolves its own — no cross-contamination from the merge.
    {
        var embedded = SubUdsDef.LoadEmbedded();
        Check(embedded.Count > 100, $"embedded SUBUDS defs merge DIT + H4 NA ({embedded.Count})");

        var brz = SubUdsDef.ForEcu(embedded, "86E4307007"); // an FR-S/BRZ/86 ECU id listed in H4NA_Logger_SUBUDS.xml
        Check(brz.Count > 10, $"H4 NA ECU resolves SUBUDS params ({brz.Count})");
        var rpm = brz.FirstOrDefault(p => p.Id == "subuds_P8"); // Engine Speed, expr "x", storagetype float
        Check(rpm != null && (rpm.Source as ParamSource.SubUds) is { Length: 4 }, "H4 NA Engine Speed is a 4-byte float param");
        // 3000.0f big-endian in RAM = 45 3B 80 00; expr "x" → 3000 rpm. Proves float reassembly + endianness.
        Check(rpm != null && Math.Abs(rpm.Decode(new byte[] { 0x45, 0x3B, 0x80, 0x00 }) - 3000) < 1e-3,
            "H4 NA float RAM decodes big-endian IEEE-754 (3000 rpm)");

        var wrx = SubUdsDef.ForEcu(embedded, "CD29B07207");
        Check(wrx.Any(p => p.Name.Contains("Feedback Knock")), "merged set still resolves WRX DIT params for a WRX ECU id");
        Check(SubUdsDef.ForEcu(embedded, "FFFFFFFFFF").Count == 0, "an unknown ECU id matches nothing in the merged set");
    }

    // End to end: poll FBKC/FLKC/engine-speed over SUBUDS and a generic DID over Mode22, on the simulator.
    var sim = new EcuSession(new SimulatedTransport(new SimulatedEcu()));
    var info = sim.ConnectAsync().GetAwaiter().GetResult();
    var subudsParams = SubUdsDef.SimulatorParams();
    Check(subudsParams.Count >= 3 && subudsParams.Any(p => p.Id == "subuds_L04"), "simulator exposes SUBUDS params incl FBKC");

    var cols = new List<LogParam> { StandardParams.Get("rpm")! }.Concat(subudsParams).ToList();
    var engine = new LogEngine(sim.Ecu, info, cols);
    var s = engine.ReadOnceAsync().GetAwaiter().GetResult();
    Check(Math.Abs(s["rpm"] - 3000) < 1e-6, "OBD rpm still read alongside SUBUDS");
    Check(Math.Abs(s["subuds_L04"] - 0.0) < 1e-6, "FBKC reads 0.00 deg over SUBUDS (0x2C define + 0x22 read)");
    Check(Math.Abs(s["subuds_L05"] - (-1.40625)) < 1e-4, "FLKC reads -1.41 deg over SUBUDS (signed byte)");
    Check(Math.Abs(s["subuds_J01"] - 3000) < 1e-6, "SUBUDS engine-speed RAM reads 3000 rpm (big-endian u16)");

    var m22 = new Mode22Reader(sim.Ecu);
    var got = m22.ReadAsync(new List<(int, int)> { (0xF40C, 2) }).GetAwaiter().GetResult();
    Check(got.ContainsKey(0xF40C) && got[0xF40C].Length == 2, "Mode22Reader reads a generic DID from the ECU");

    // ECU identity over UDS (22 F182) matches the SSM ROM ID.
    var udsId = SubUds.IdentifyAsync(sim.Ecu).GetAwaiter().GetResult();
    Check(udsId == info.RomId, "UDS 22 F182 identity matches the SSM ROM ID");

    // Detailed identify reports the id and that no extended session was needed (sim answers in the default session).
    var ident = SubUds.IdentifyDetailedAsync(sim.Ecu).GetAwaiter().GetResult();
    Check(ident.Ok && ident.EcuId == info.RomId, "IdentifyDetailedAsync returns the ECU id");
    Check(!ident.UsedExtendedSession, "IdentifyDetailedAsync gets the id in the default session (no 10 03 needed)");
    Check(ident.RawResponse.Length >= 8 && ident.Nrc == null, "IdentifyDetailedAsync keeps the raw 22 F182 reply");

    // Cold-bus identify: the first multi-frame 22 F182 read right after connect can miss (FlakyTransport drops
    // the first two requests — the default read and the 10 03). A single-shot identify then returns null, which
    // would wrongly force the whole session onto slow OBD/SSM. IdentifyWithRetryAsync retries past the misses.
    const string simId = "53494D3031";
    var coldA = new FlakyTransport(new SimulatedTransport(new SimulatedEcu()), dropSends: 2);
    coldA.OpenAsync().GetAwaiter().GetResult();
    var coldAEcu = new EcuClient(new CanLink(coldA));
    Check(SubUds.IdentifyAsync(coldAEcu).GetAwaiter().GetResult() == null, "a cold-bus miss makes the single-shot identify return null");

    var coldB = new FlakyTransport(new SimulatedTransport(new SimulatedEcu()), dropSends: 2);
    coldB.OpenAsync().GetAwaiter().GetResult();
    var coldBEcu = new EcuClient(new CanLink(coldB));
    Check(SubUds.IdentifyWithRetryAsync(coldBEcu, attempts: 3).GetAwaiter().GetResult() == simId, "IdentifyWithRetryAsync recovers the id after cold-bus misses (keeps SUBUDS off the slow OBD/SSM path)");

    var warm = new FlakyTransport(new SimulatedTransport(new SimulatedEcu()), dropSends: 0);
    warm.OpenAsync().GetAwaiter().GetResult();
    Check(SubUds.IdentifyWithRetryAsync(new EcuClient(new CanLink(warm))).GetAwaiter().GetResult() == simId, "IdentifyWithRetryAsync returns the id on the first try when the bus answers");

    // The on-screen diagnostic probe runs end to end and reaches a parsed verdict.
    var probe = EcuDiag.ProbeIdsAsync(sim.Ecu).GetAwaiter().GetResult();
    Check(probe.Contains("22 F182") && probe.Contains($"=> ECU id = {info.RomId}"), "EcuDiag probe reports the resolved ECU id");
    sim.CloseAsync().GetAwaiter().GetResult();
}

// ---- Flash crypto: SSM4 block cipher and Feistel seed/key, against the bootloader's own vectors ----
{
    string Hex(byte[] b) => Convert.ToHexString(b);
    // SSM4: erased flash (FF FF FF FF) encrypts to 94 14 78 D7 (the one real captured data point).
    var ssm4 = new Ssm4Cipher();
    Check(Hex(ssm4.Encrypt(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF })) == "941478D7", "SSM4 encrypts FF FF FF FF to 94 14 78 D7");
    Check(ssm4.Encrypt(new byte[8]).Length == 8, "SSM4 encrypts in 4-byte quads");

    // Feistel seed/key: seed 11223344 → 58CA0642 / A01E91C4 / 9E8313AC at levels 1 / 3 / 5.
    var seed = new byte[] { 0x11, 0x22, 0x33, 0x44 };
    var prof = EngineProfile.WrxFa20_2015_2021;
    Check(Hex(prof.Algorithm(1).ComputeKey(seed)) == "58CA0642", "Feistel level 1 key matches the test vector");
    Check(Hex(prof.Algorithm(3).ComputeKey(seed)) == "A01E91C4", "Feistel level 3 key matches the test vector");
    Check(Hex(prof.Algorithm(5).ComputeKey(seed)) == "9E8313AC", "Feistel level 5 key matches the test vector");
    Check(EngineProfile.ForCalId("LF75300H") == prof && EngineProfile.ForCalId("ZZ99") == null, "engine profile selected by cal ID prefix");
}

// ---- Flashing: safety gates and an end-to-end write over the simulated bootloader ----
{
    // A real 2 MB WRX stock ROM, if available, is the base for the write test.
    string? stockPath = Directory.Exists(wrxRoms)
        ? Directory.GetFiles(wrxRoms, "*.bin").FirstOrDefault(f => new FileInfo(f).Length == 0x200000 && RomCheck.Classify(File.ReadAllBytes(f)).Kind == RomKind.Stock)
        : null;
    if (stockPath == null) Console.WriteLine("SKIP  no 2 MB WRX stock ROM for the flash test");
    else
    {
        var stock = File.ReadAllBytes(stockPath);
        Check(stock[0x6000] == 0x55 && stock[0x6001] == 0x55 && stock[0x6002] == 0xFF && stock[0x6003] == 0xFF,
            "WRX stock ROM has the SH72543 signature (55 55 FF FF) at 0x6000");

        // End to end: flash the stock ROM back onto a matching ECU, check the exact encrypted bytes landed.
        var ecu = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        var session = new EcuSession(new SimulatedTransport(ecu));
        session.ConnectAsync().GetAwaiter().GetResult();
        var backup = new RomBackup(stock, null);
        int written = EcuFlasher.FlashAsync(session, stock, backup, 13.0).GetAwaiter().GetResult();
        Check(written == FlashRegion.RomCode2Mb.Size, $"flash wrote the whole 2 MB code region (0x{written:X})");
        var expected = new Ssm4Cipher().Encrypt(stock[0x6000..]);
        Check(ecu.WrittenCode().AsSpan().SequenceEqual(expected), "ECU received the SSM4-encrypted code region, byte-for-byte");
        session.CloseAsync().GetAwaiter().GetResult();

        string? Reason(Func<Task> act) { try { act().GetAwaiter().GetResult(); return null; } catch (FlashException e) { return e.Message; } }

        // The app no longer makes a backup — a tuner supplies the user's file — so a flash with NO backup works.
        var nb = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        var nbSession = new EcuSession(new SimulatedTransport(nb));
        nbSession.ConnectAsync().GetAwaiter().GetResult();
        Check(Reason(() => EcuFlasher.FlashAsync(nbSession, stock, null, 13.0)) == null && nb.WrittenCode().Length == FlashRegion.RomCode2Mb.Size,
            "flash works with no backup supplied (tuner workflow)");
        nbSession.CloseAsync().GetAwaiter().GetResult();

        // Restore: writing a saved backup back to the ECU (recovery) sends that backup's code region.
        var rEcu = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        var rSession = new EcuSession(new SimulatedTransport(rEcu));
        rSession.ConnectAsync().GetAwaiter().GetResult();
        int restored = EcuFlasher.RestoreAsync(rSession, new RomBackup(stock, null), 13.0).GetAwaiter().GetResult();
        Check(restored == FlashRegion.RomCode2Mb.Size && rEcu.WrittenCode().AsSpan().SequenceEqual(expected), "restore writes the backup's code region back to the ECU");
        Check(Reason(() => EcuFlasher.RestoreAsync(rSession, new RomBackup(stock, 0x100000), 13.0))?.Contains("incomplete") == true, "restore refused for an incomplete backup");
        rSession.CloseAsync().GetAwaiter().GetResult();

        // FastECU read path: extended session + SecurityAccess unlock + UDS 0x23 reads the whole 2 MB ROM.
        var rdEcu = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        var rdSession = new EcuSession(new SimulatedTransport(rdEcu));
        rdSession.ConnectAsync().GetAwaiter().GetResult();
        var oneBlock = UdsFlash.ReadMemoryByAddressAsync(rdSession.Ecu, 0x6000, 0x400).GetAwaiter().GetResult();
        Check(oneBlock.Length == 0x400 && oneBlock.AsSpan().SequenceEqual(stock.AsSpan(0x6000, 0x400)), "UDS 0x23 reads a 1024-byte block at the right address");
        var udsRom = RomReader.ReadViaUdsAsync(rdSession.Ecu, EngineProfile.WrxFa20_2015_2021, 0x200000).GetAwaiter().GetResult();
        Check(udsRom.AsSpan().SequenceEqual(stock), "FastECU UDS read (10 03 + unlock + 0x23) returns the full 2 MB ROM");
        int reqBefore = rdEcu.ReadMemoryRequests;
        var udsBackup = RomReader.BackupViaUdsAsync(rdSession.Ecu, EngineProfile.WrxFa20_2015_2021, 0x200000).GetAwaiter().GetResult();
        int onePass = (0x200000 + 0x0FF0 - 1) / 0x0FF0;
        int reqs = rdEcu.ReadMemoryRequests - reqBefore;
        Check(udsBackup.Rom.AsSpan().SequenceEqual(stock) && udsBackup.StoppedAt == null && reqs == onePass,
            $"fast ROM read: one pass of 4,080-byte blocks ({reqs} requests, not 2 × 2,048), vouched for by the ROM's own checksum");
        Check(RomReader.SelfVerifies(stock), "fast ROM read: a stock 2 MB WRX image self-verifies (Sum16 + markers)");

        // A link that can't carry a 4 KB burst: the read steps down and still returns the whole ROM.
        rdEcu.MaxReadLength = 0x400;
        var notes = new List<string>();
        var stepped = RomReader.ReadViaUdsAsync(rdSession.Ecu, EngineProfile.WrxFa20_2015_2021, 0x200000, onNote: notes.Add).GetAwaiter().GetResult();
        Check(stepped.AsSpan().SequenceEqual(stock) && notes.Any(n => n.Contains("1024-byte")),
            "fast ROM read: steps down 4,080 → 1,024 when the big block is refused, and still reads it all");
        rdEcu.MaxReadLength = 0x80;
        notes.Clear();
        var stepped2 = RomReader.ReadViaUdsAsync(rdSession.Ecu, EngineProfile.WrxFa20_2015_2021, 0x10000, onNote: notes.Add).GetAwaiter().GetResult();
        Check(stepped2.AsSpan().SequenceEqual(stock.AsSpan(0, 0x10000)) && notes.Any(n => n.Contains("128-byte")),
            "fast ROM read: steps all the way down to 128-byte blocks if it has to");
        rdEcu.MaxReadLength = null;
        rdSession.CloseAsync().GetAwaiter().GetResult();

        // A ROM whose checksum doesn't add up can't vouch for itself: read a second time and compared.
        var unfixed = (byte[])stock.Clone();
        unfixed[0x100000] ^= 0x5A;
        var ufEcu = new SimulatedEcu(() => unfixed);
        var ufSession = new EcuSession(new SimulatedTransport(ufEcu));
        ufSession.ConnectAsync().GetAwaiter().GetResult();
        var ufBackup = RomReader.BackupViaUdsAsync(ufSession.Ecu, EngineProfile.WrxFa20_2015_2021, 0x200000).GetAwaiter().GetResult();
        Check(!RomReader.SelfVerifies(unfixed) && ufBackup.Rom.AsSpan().SequenceEqual(unfixed) && ufEcu.ReadMemoryRequests == 2 * onePass,
            "fast ROM read: an image with a bad checksum is read twice and compared");
        ufSession.CloseAsync().GetAwaiter().GetResult();

        // Cancelling mid-read still leaves the session (10 01) so the bus is clean for whatever comes next.
        var cxEcu = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        var cxSession = new EcuSession(new SimulatedTransport(cxEcu));
        cxSession.ConnectAsync().GetAwaiter().GetResult();
        using (var cx = new CancellationTokenSource())
        {
            bool cancelled = false;
            try { RomReader.ReadViaUdsAsync(cxSession.Ecu, EngineProfile.WrxFa20_2015_2021, 0x200000, onProgress: p => { if (p > 0.1) cx.Cancel(); }, ct: cx.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { cancelled = true; }
            var afterCancel = UdsFlash.ReadMemoryByAddressAsync(cxSession.Ecu, 0, 4).GetAwaiter().GetResult();
            Check(cancelled && afterCancel.Length == 4, "fast ROM read: a cancel stops cleanly and the ECU still answers right after");
        }
        cxSession.CloseAsync().GetAwaiter().GetResult();

        // fd801dc boot-loop recovery: an ECU stuck in its onboard kernel is rewritten with NO session/key traffic.
        var blEcu = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        blEcu.SetInKernel(true);
        var blSession = new EcuSession(new SimulatedTransport(blEcu));
        bool normalConnectFails = false;
        try { blSession.ConnectAsync().GetAwaiter().GetResult(); } catch (NoEcuAnswerException) { normalConnectFails = true; }
        Check(normalConnectFails, "boot-loop recovery: a kernel-stuck ECU doesn't answer a normal connect (why recovery needs its own way in)");
        blSession.CloseAsync().GetAwaiter().GetResult();
        blSession = new EcuSession(new SimulatedTransport(blEcu));
        blSession.OpenForRecoveryAsync().GetAwaiter().GetResult();
        var blNotes = new List<string>();
        int blWritten = EcuFlasher.RecoverAsync(blSession, new RomBackup(stock, null), blNotes.Add).GetAwaiter().GetResult();
        Check(blWritten == FlashRegion.RomCode2Mb.Size && blEcu.SecurityAccessSeen == 0 && blEcu.WrittenCode().AsSpan().SequenceEqual(expected)
              && blNotes.Any(n => n.Contains("Kernel found")),
            "boot-loop recovery: opened without identify, kernel found by a bare 0x34, backup written back with no session/key traffic");
        blSession.CloseAsync().GetAwaiter().GetResult();

        string? RecoverReason(SimulatedEcu e2, RomBackup b)
        {
            var s2 = new EcuSession(new SimulatedTransport(e2));
            s2.OpenForRecoveryAsync().GetAwaiter().GetResult();
            try { return Reason(() => EcuFlasher.RecoverAsync(s2, b)); }
            finally { s2.CloseAsync().GetAwaiter().GetResult(); }
        }
        var healthy = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        Check(RecoverReason(healthy, new RomBackup(stock, null))?.Contains("isn't stuck in its kernel") == true && healthy.WrittenCode().Length == 0,
            "boot-loop recovery: refused on a healthy ECU (bare 0x34 refused), nothing written");
        var badBackup = (byte[])stock.Clone();
        badBackup[0x100000] ^= 0x5A;
        var stuck2 = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        stuck2.SetInKernel(true);
        Check(RecoverReason(stuck2, new RomBackup(badBackup, null))?.Contains("valid factory checksums") == true && stuck2.WrittenCode().Length == 0,
            "boot-loop recovery: refused for a backup whose checksums don't add up, nothing written");
        Check(RecoverReason(stuck2, new RomBackup(stock[..0x100000], 0x100000))?.Contains("incomplete") == true && stuck2.WrittenCode().Length == 0,
            "boot-loop recovery: refused for an incomplete backup, nothing written");

        // In-car kernel entry (FastECU's in_car): bench 10 43 refused → quiet the car → key in session 03 → 10 02 → write → wake.
        bool SameFrames(IEnumerable<(int Id, byte[] Payload)> got, IEnumerable<(int Id, byte[] Payload, int WaitMs)> want) =>
            got.Select(f => (f.Id, CanBytes.ToHex(f.Payload))).SequenceEqual(want.Select(f => (f.Id, CanBytes.ToHex(f.Payload))));
        var quiet = SubaruFlasher.QuietFrames;
        var awake = SubaruFlasher.AwakeFrames;

        var car = new SimulatedEcu(() => stock) { EngineRpm = 0, InCar = true };
        var carSession = new EcuSession(new SimulatedTransport(car));
        carSession.ConnectAsync().GetAwaiter().GetResult();
        var carNotes = new List<string>();
        int carWritten = EcuFlasher.FlashAsync(carSession, stock, null, 13.0, carNotes.Add).GetAwaiter().GetResult();
        Check(carWritten == FlashRegion.RomCode2Mb.Size && car.WrittenCode().AsSpan().SequenceEqual(expected) && carNotes.Any(n => n.Contains("in-car way")),
            "in-car entry: bench 10 43 refused → quiet → key → 10 02 → the whole code region written");
        Check(SameFrames(car.Broadcasts, quiet.Concat(awake)),
            "in-car entry: FastECU's exact 9 quiet frames before, and 3 wake frames after the write");
        carSession.CloseAsync().GetAwaiter().GetResult();

        var deaf = new SimulatedEcu(() => stock) { EngineRpm = 0, InCar = true, IgnoresFunctionalSession = true };
        var deafSession = new EcuSession(new SimulatedTransport(deaf));
        deafSession.ConnectAsync().GetAwaiter().GetResult();
        var deafNotes = new List<string>();
        int deafWritten = EcuFlasher.FlashAsync(deafSession, stock, null, 13.0, deafNotes.Add).GetAwaiter().GetResult();
        Check(deafWritten == FlashRegion.RomCode2Mb.Size && deaf.WrittenCode().AsSpan().SequenceEqual(expected) && deafNotes.Any(n => n.Contains("(10 03) directly")),
            "in-car entry: an ECU that ignored the broadcast 10 03 gets 7E0 10 03 directly, then writes");
        deafSession.CloseAsync().GetAwaiter().GetResult();

        var blocked = new SimulatedEcu(() => stock) { EngineRpm = 0, InCar = true, RefuseProgrammingNrc = 0x22 };
        var blockedSession = new EcuSession(new SimulatedTransport(blocked));
        blockedSession.ConnectAsync().GetAwaiter().GetResult();
        Check(Reason(() => EcuFlasher.FlashAsync(blockedSession, stock, null, 13.0))?.Contains("conditions not correct") == true
              && blocked.WrittenCode().Length == 0 && SameFrames(blocked.Broadcasts.TakeLast(awake.Length), awake),
            "in-car entry: 10 02 refused (NRC 0x22) stops before the erase, and the car is still woken");
        blockedSession.CloseAsync().GetAwaiter().GetResult();

        var bench = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        var benchSession = new EcuSession(new SimulatedTransport(bench));
        benchSession.ConnectAsync().GetAwaiter().GetResult();
        EcuFlasher.FlashAsync(benchSession, stock, null, 13.0).GetAwaiter().GetResult();
        Check(bench.Broadcasts.Count == 0 && bench.WrittenCode().AsSpan().SequenceEqual(expected),
            "bench ECU: 10 43 / 10 42 taken, no broadcast frames sent to the car");
        benchSession.CloseAsync().GetAwaiter().GetResult();

        // Hardware checksum verify (31 01 02 02 01): NRC 0x22 fails fast; anything else is retried (up to 20).
        string? VerifyReason(SimulatedEcu e2)
        {
            var s2 = new EcuSession(new SimulatedTransport(e2));
            s2.ConnectAsync().GetAwaiter().GetResult();
            try { return Reason(() => EcuFlasher.FlashAsync(s2, stock, null, 13.0)); }
            finally { s2.CloseAsync().GetAwaiter().GetResult(); }
        }
        var mismatch = new SimulatedEcu(() => stock) { EngineRpm = 0, ChecksumNrc = 0x22 };
        Check(VerifyReason(mismatch)?.Contains("does not add up (NRC 0x22)") == true && mismatch.ChecksumRequests == 1,
            "checksum verify: NRC 0x22 (flash doesn't add up) stops after one request, no 20 retries");
        var flaky = new SimulatedEcu(() => stock) { EngineRpm = 0, ChecksumNrc = 0x24, ChecksumFailures = 3 };
        Check(VerifyReason(flaky) == null && flaky.ChecksumRequests == 4 && flaky.WrittenCode().AsSpan().SequenceEqual(expected),
            "checksum verify: another refusal is retried, and passes on the 4th try");
        var stubborn = new SimulatedEcu(() => stock) { EngineRpm = 0, ChecksumNrc = 0x24 };
        Check(VerifyReason(stubborn)?.Contains("never verified") == true && stubborn.ChecksumRequests == 20,
            "checksum verify: a refusal that never clears gives up after 20 tries");

        // Flash preflight: engine must be off (RPM == 0).
        var running = new SimulatedEcu(() => stock); // default 3000 rpm
        var runSession = new EcuSession(new SimulatedTransport(running));
        runSession.ConnectAsync().GetAwaiter().GetResult();
        Check(Reason(() => EcuFlasher.FlashAsync(runSession, stock, null, 13.0))?.Contains("engine is running (3000 rpm)") == true && running.WrittenCode().Length == 0,
            "flash preflight: refused while the engine is running, nothing written");
        runSession.CloseAsync().GetAwaiter().GetResult();

        // fd801dc wrong-model guard: a 2 MB ROM on a 2.5 MB ECU is refused before the erase, nothing written.
        var rom25 = new byte[0x280000];
        Array.Fill(rom25, (byte)0xFF);
        Bytes.Put16(rom25, 0x6000, 0x5555); Bytes.Put16(rom25, 0x6010, 0xABCD); Bytes.Put16(rom25, 0x006C, 0xABCD);
        Bytes.Put16(rom25, 0x27FFF2, 0xAAAA); Bytes.Put16(rom25, 0x27FFE0, 0x5AA5); Bytes.Put16(rom25, 0x27FFE2, 0x5AA5);
        System.Text.Encoding.ASCII.GetBytes("LF9G002T").CopyTo(rom25, 0x30000);
        RomLayout.Wrx2_5Mb.Checksum.Fix(rom25);
        var wmEcu = new SimulatedEcu(() => rom25) { EngineRpm = 0 };
        var wmSession = new EcuSession(new SimulatedTransport(wmEcu));
        wmSession.ConnectAsync().GetAwaiter().GetResult();
        Check(Reason(() => EcuFlasher.FlashAsync(wmSession, stock, null, 13.0))?.Contains("wrong ROM") == true && wmEcu.WrittenCode().Length == 0,
            "wrong-model guard: a 2 MB ROM on a 2.5 MB ECU is refused, nothing written");
        wmSession.CloseAsync().GetAwaiter().GetResult();

        // Gate: a wired cable is required (never Bluetooth).
        var btSession = new EcuSession(new CanLink(new SimulatedTransport(new SimulatedEcu(() => stock) { EngineRpm = 0 }), wired: false));
        btSession.ConnectAsync().GetAwaiter().GetResult();
        Check(Reason(() => EcuFlasher.FlashAsync(btSession, stock, backup, 13.0))?.Contains("Bluetooth") == true, "flash refused over a non-wired link");

        var ok = new EcuSession(new SimulatedTransport(new SimulatedEcu(() => stock) { EngineRpm = 0 }));
        ok.ConnectAsync().GetAwaiter().GetResult();

        // Gate: a structurally broken ROM (markers gone) can't be made valid — refused. (A valid tune for a
        // known calibration is allowed: the tuner chooses what to write.)
        var broken = (byte[])stock.Clone();
        Bytes.Put16(broken, 0x6000, 0x1234); // wreck the 0x5555 marker; Fix only touches the correction word
        Check(Reason(() => EcuFlasher.FlashAsync(ok, broken, backup, 13.0))?.Contains("couldn't be made valid") == true, "flash refused for a ROM whose checksums can't be made valid");

        // Gate: a supplied backup that isn't a valid full ROM for this ECU is rejected.
        Check(Reason(() => EcuFlasher.FlashAsync(ok, stock, new RomBackup(broken, null), 13.0))?.Contains("don't add up") == true, "flash refused when the backup file is corrupt / another tool's");
        Check(Reason(() => EcuFlasher.FlashAsync(ok, stock, new RomBackup(stock, 0x100000), 13.0))?.Contains("restore") == true, "flash refused when the supplied backup is incomplete");

        // Gate: low battery voltage.
        Check(Reason(() => EcuFlasher.FlashAsync(ok, stock, backup, 11.0))?.Contains("too low") == true, "flash refused on low battery voltage");

        // Gate: another tool's encrypted file.
        var enc = (byte[])stock.Clone();
        new byte[] { 0xF1, 0x35, 0xFA, 0x11 }.CopyTo(enc, 0x6000);
        Check(Reason(() => EcuFlasher.FlashAsync(ok, enc, backup, 13.0))?.Contains("encrypted") == true, "flash refused for another tool's encrypted file");
        ok.CloseAsync().GetAwaiter().GetResult();
    }

    // ---- 2.5 MB (2019–2021 WRX, SH72544): synthesize a valid image and flash it end-to-end. ----
    {
        var rom = new byte[0x280000];
        Array.Fill(rom, (byte)0xFF);
        Bytes.Put16(rom, 0x6000, 0x5555);                 // boot signature word (55 55 FF FF at 0x6000)
        Bytes.Put16(rom, 0x6010, 0xABCD); Bytes.Put16(rom, 0x006C, 0xABCD); // word 0x006C == word 0x6010
        Bytes.Put16(rom, 0x27FFF2, 0xAAAA);
        Bytes.Put16(rom, 0x27FFE0, 0x5AA5); Bytes.Put16(rom, 0x27FFE2, 0x5AA5);
        System.Text.Encoding.ASCII.GetBytes("LF9G002T").CopyTo(rom, 0x30000); // a 2.5 MB WRX calibration ID
        RomLayout.Wrx2_5Mb.Checksum.Fix(rom);
        Check(RomLayout.Wrx2_5Mb.Checksum.IsValid(rom), "synthesized 2.5 MB image checksums valid");

        var image = WritePreflight.PrepareImage(rom);
        Check(image != null && image.Region == FlashRegion.RomCode2_5Mb && image.CalId == "LF9G002T", "PrepareImage recognises a 2.5 MB ROM and its cal ID");

        var ecu = new SimulatedEcu(() => rom) { EngineRpm = 0 };
        var session = new EcuSession(new SimulatedTransport(ecu));
        session.ConnectAsync().GetAwaiter().GetResult();
        int written = EcuFlasher.FlashAsync(session, rom, null, 13.0).GetAwaiter().GetResult();
        Check(written == FlashRegion.RomCode2_5Mb.Size, $"flash wrote the whole 2.5 MB code region (0x{written:X})");
        Check(ecu.WrittenCode().AsSpan().SequenceEqual(new Ssm4Cipher().Encrypt(rom[0x6000..])), "2.5 MB ECU received the SSM4-encrypted code region, byte-for-byte");
        session.CloseAsync().GetAwaiter().GetResult();
    }
}

// ---- TuningEssentials: pick the headline WRX maps to auto-star ----
{
    var defs = new List<TableDef>
    {
        new() { Name = "MAF Sensor Scaling", Level = 1 },
        new() { Name = "Base Timing (EGR Off, TGV Open)", Level = 1 },
        new() { Name = "Target Boost", Level = 1 },
        new() { Name = "Requested Torque (Drive Mode 2, Sport, Monitor)", Level = 1 }, // read-only mirror
        new() { Name = "(P0068) MAP/MAF - Throttle Position Correlation", Level = 1 }, // trouble code
        new() { Name = "Some Advanced Thing", Level = 3 },
    };
    var picked = TuningEssentials.Pick(defs);
    Check(picked.Contains("MAF Sensor Scaling") && picked.Contains("Base Timing (EGR Off, TGV Open)") && picked.Contains("Target Boost"),
        "essentials include the headline level-1 maps");
    Check(!picked.Any(n => n.Contains("Monitor")), "essentials skip read-only Monitor mirrors");
    Check(!picked.Any(n => n.StartsWith("(P")), "essentials skip diagnostic trouble-code tables");
    Check(!picked.Contains("Some Advanced Thing"), "essentials skip non-level-1 tables when a def ranks them");

    // A definition that doesn't rank its tables: fall back to matching the core maps by name.
    var noLevels = new List<TableDef>
    {
        new() { Name = "MAF Sensor Scaling" },
        new() { Name = "Wastegate Duty Initial" },
        new() { Name = "Random Diagnostic Counter" },
    };
    var fb = TuningEssentials.Pick(noLevels);
    Check(fb.Contains("MAF Sensor Scaling") && fb.Contains("Wastegate Duty Initial") && !fb.Contains("Random Diagnostic Counter"),
        "essentials fall back to name matching when no levels are set");
}

// ---- Trouble codes (OBD-II mode 03/07/0A read, mode 04 clear) ----
{
    // Encoding: the two raw bytes map to J2012 text.
    Check(TroubleCodes.DecodeDtc(0x01, 0x71) == "P0171", "DTC 01 71 decodes to P0171");
    Check(TroubleCodes.DecodeDtc(0x43, 0x0A) == "C030A", "DTC high 2 bits pick the letter (C...)");
    Check(TroubleCodes.DecodeDtc(0xD2, 0xEF) == "U12EF", "DTC decodes network letter + hex nibbles");

    // Parsing handles the ISO-CAN count byte, raw pairs, and 00 00 padding.
    var withCount = TroubleCodes.ParseDtcs(new byte[] { 0x43, 0x02, 0x01, 0x71, 0x03, 0x00 }, 0x43, DtcKind.Stored);
    Check(withCount.Count == 2 && withCount[0].Code == "P0171" && withCount[1].Code == "P0300", "parse: SID + count byte + pairs");
    var noCount = TroubleCodes.ParseDtcs(new byte[] { 0x43, 0x01, 0x71, 0x04, 0x20 }, 0x43, DtcKind.Stored);
    Check(noCount.Count == 2 && noCount[1].Code == "P0420", "parse: no count byte, straight pairs");
    var padded = TroubleCodes.ParseDtcs(new byte[] { 0x43, 0x00, 0x01, 0x71, 0x00, 0x00 }, 0x43, DtcKind.Stored);
    Check(padded.Count == 1 && padded[0].Code == "P0171", "parse: 00 00 padding pairs are dropped");
    Check(TroubleCodes.ParseDtcs(new byte[] { 0x7F, 0x03, 0x11 }, 0x43, DtcKind.Stored).Count == 0, "parse: a 7F refusal yields no codes");

    // Descriptions: exact catalog hit, misfire family, and generic fallback.
    Check(DtcCatalog.Describe("P0420").Contains("Catalyst"), "catalog describes P0420");
    Check(DtcCatalog.Describe("P0302") == "Cylinder 2 misfire detected", "catalog derives per-cylinder misfire");
    Check(DtcCatalog.Describe("P1234").Contains("manufacturer-specific"), "unknown P1xxx reads as manufacturer-specific");
    Check(DtcCatalog.Describe("U0101").Contains("Network"), "unknown U code reads as network/communication");

    // End to end on the simulator: read seeded codes, then clear, then read none.
    var dtcSim = new EcuSession(new SimulatedTransport(new SimulatedEcu()));
    dtcSim.ConnectAsync().GetAwaiter().GetResult();
    var codes = TroubleCodes.ReadAllAsync(dtcSim.Ecu).GetAwaiter().GetResult();
    Check(codes.Any(c => c.Code == "P0171" && c.Kind == DtcKind.Stored), "sim read: stored P0171 present");
    Check(codes.Any(c => c.Code == "P0420" && c.Kind == DtcKind.Pending), "sim read: pending P0420 present");
    Check(TroubleCodes.ClearAsync(dtcSim.Ecu).GetAwaiter().GetResult(), "sim clear acknowledged (mode 04 -> 44)");
    Check(TroubleCodes.ReadAllAsync(dtcSim.Ecu).GetAwaiter().GetResult().Count == 0, "sim read after clear: no codes");
    dtcSim.CloseAsync().GetAwaiter().GetResult();
}

// ---- Log viewer: nearest-row scrub lookup + channel range ----
{
    var t = new double[] { 0.0, 0.1, 0.2, 0.35, 0.5 };
    Check(LogSeries.NearestRow(t, 0.2) == 2, "NearestRow finds an exact timestamp");
    Check(LogSeries.NearestRow(t, 0.26) == 2, "NearestRow rounds to the closer sample (0.26 -> 0.2)");
    Check(LogSeries.NearestRow(t, 0.44) == 4, "NearestRow rounds up to the closer sample (0.44 -> 0.5)");
    Check(LogSeries.NearestRow(t, -5) == 0 && LogSeries.NearestRow(t, 99) == 4, "NearestRow clamps outside the range");
    Check(LogSeries.NearestRow(Array.Empty<double>(), 1) == -1, "NearestRow on an empty series is -1");

    var r = LogSeries.FiniteRange(new[] { double.NaN, 3.0, -1.0, double.NaN, 7.5 });
    Check(r is { Min: -1.0, Max: 7.5 }, "FiniteRange ignores NaN");
    Check(LogSeries.FiniteRange(new[] { double.NaN, double.NaN }) is null, "FiniteRange is null when nothing is finite");

    // Parse a tiny log and resolve channels by role, as the viewer does.
    var log = LoggedData.Parse(new[]
    {
        "Time (msec),Engine Speed (rpm),Air/Fuel Ratio (AFR),Boost (psi)",
        "0,2000,14.7,2.0",
        "100,3000,13.2,10.5",
        "200,4000,11.8,16.0",
    });
    Check(log.RowCount == 3 && Math.Abs(log.TimeS[2] - 0.2) < 1e-9, "log parses rows and re-bases time to seconds");
    int afr = log.Role("afr"), boost = log.Role("boost");
    Check(afr > 0 && boost > 0 && Math.Abs(log.At(2, afr) - 11.8) < 1e-9, "viewer resolves AFR/Boost channels by role");
    int row = LogSeries.NearestRow(log.TimeS, 0.09);
    Check(row == 1 && Math.Abs(log.At(row, boost) - 10.5) < 1e-9, "scrub to 0.09 s reads the 100 ms sample's boost");
}

// ---- 2.5 MB tune editing (2019–2021 WRX): the owner's real LF9G002T ROM through the full editor ----
{
    string rom25Path = @"C:\Users\Raymond\Downloads\ROM_LF9G002T_2026-11-28_14-29-44.bin";
    string defs25 = Path.Combine(root, "wrx-2015-2021", "subaru-dit-defs", "definitions", "ecuflash", "Imperial");
    if (!File.Exists(rom25Path)) Console.WriteLine($"SKIP  {rom25Path} not found");
    else if (!Directory.Exists(defs25)) Console.WriteLine($"SKIP  {defs25} not found");
    else
    {
        var rom = File.ReadAllBytes(rom25Path);
        Check(rom.Length == 0x280000, "LF9G002T ROM is 2.5 MB");
        Check(RomLayout.For(rom) == RomLayout.Wrx2_5Mb, "2.5 MB ROM maps to the Wrx2_5Mb layout");
        Check(RomLayout.Wrx2_5Mb.CalId(rom) == "LF9G002T", "cal ID reads as LF9G002T");
        var status = RomCheck.Classify(rom);
        Check(status.Kind == RomKind.Stock, $"2.5 MB LF9G002T is recognised as a factory ROM ({status.Kind})");

        var lib = new DefinitionLibrary();
        lib.Folders.Add(defs25);
        lib.Refresh();
        var match = lib.MatchesFor(rom).FirstOrDefault();
        Check(match != null, $"LF9G002T definition matches the ROM ({Path.GetFileName(match?.SourceFile)})");
        if (match != null)
        {
            var def = lib.Resolve(match);
            var doc = new TuneDocument(rom25Path, rom, def);
            Check(doc.CanEdit, $"2.5 MB stock ROM edits directly, no Expert Mode ({doc.Status.Kind})");
            int opened = def.Tables.Count(t => !doc.IsSwitch(t) && doc.Table(t.Name) != null);
            Check(opened > 50, $"2.5 MB tables open ({opened} of {def.Tables.Count})");

            var table = def.Tables.Select(t => doc.Table(t.Name)).OfType<RomTable>().First(t => t.Rows > 2 && t.Cols > 2);
            var v = doc.Values(table);
            var sel = new CellRange(0, 0, 1, 1);
            try { doc.SetValues(table, TableTools.Nudge(table, v, sel, 1), "test"); }
            catch (ArgumentException) { doc.SetValues(table, TableTools.Nudge(table, v, sel, -1), "test"); }
            Check(doc.IsChanged(table), $"editing {table.Name} works on a 2.5 MB ROM");

            var tuned = doc.BuildTune();
            Check(RomLayout.Wrx2_5Mb.Checksum.IsValid(tuned), "built 2.5 MB tune has valid factory checksums");
            Check(RayTuneBlock.Find(tuned) == null, "2.5 MB tune carries no RayTuned signature");
            Check(!tuned.SequenceEqual(rom) && tuned.Length == rom.Length, "2.5 MB tune is the stock ROM plus the edit, same size");
        }
    }
}

// ---- Cell tracking (map tracing): axis classification, nearest cell, live-value mapping ----
{
    Check(CellTracking.Classify(new TableAxis { Name = "Engine Speed", Units = "RPM" }) == AxisKind.Rpm, "RPM axis classified");
    Check(CellTracking.Classify(new TableAxis { Name = "Engine Load", Units = "g/rev" }) == AxisKind.Load, "load (g/rev) axis classified");
    Check(CellTracking.Classify(new TableAxis { Name = "Manifold Pressure", Units = "psi" }) == AxisKind.Map, "MAP axis classified");
    var axis = new[] { 800.0, 1200, 1600, 2400, 3200, 4000, 4800, 5600 };
    Check(CellTracking.Nearest(axis, 3000) == 4 && CellTracking.Nearest(axis, 820) == 0 && CellTracking.Nearest(axis, 9000) == 7, "nearest axis index found");
    Check(CellTracking.Nearest(new[] { 5600.0, 4000, 2400, 800 }, 2300) == 2, "nearest works on a descending axis");

    // Live load from MAF + RPM when there's no direct load value: 12 g/s at 3000 rpm = 0.24 g/rev.
    double? Get(string role) => role switch { "maf" => 12.0, "rpm" => 3000.0, _ => null };
    Check(Math.Abs(CellTracking.AxisValue(AxisKind.Load, Get)!.Value - 0.24) < 1e-9, "load computed as g/rev from MAF and RPM");

    // Role matching against the simulator's SUBUDS params.
    var subuds = SubUdsDef.SimulatorParams();
    Check(CellTracking.RoleParam("rpm", subuds)?.Name == "Engine Speed", "rpm role matched to Engine Speed");
    Check(CellTracking.RoleParam("maf", subuds)?.Name == "Mass Airflow", "maf role matched to Mass Airflow");
}

// ---- OBDX Pro VX DVI protocol: framing, init frames, filter, parser resync (pinned to the gocan reference) ----
{
    string H(byte[] b) => Convert.ToHexString(b);
    Check(ObdxDvi.Checksum(0x31, new byte[] { 0x01, 0x02 }) == 0xC9, "DVI checksum 0x31 01 02 = C9");
    Check(ObdxDvi.Checksum(0x25, Array.Empty<byte>()) == 0xDA, "DVI checksum 0x25 (no data) = DA");
    Check(H(ObdxDvi.Encode(0x31, 0x01, 0x02)) == "31020102C9", "DVI frame: HS-CAN");
    Check(H(ObdxDvi.Encode(0x34, 0x15, 0x06)) == "34021506AE", "DVI frame: 500 kbit");
    Check(H(ObdxDvi.Encode(0x34, 0x0F, 0x00)) == "34020F00BA", "DVI frame: no TX auto-format");
    Check(H(ObdxDvi.Encode(0x34, 0x0B, 0x00)) == "34020B00BE", "DVI frame: no RX auto-process");
    Check(H(ObdxDvi.Encode(0x24, 0x01, 0x00)) == "24020100D8", "DVI frame: no write-response");
    Check(H(ObdxDvi.Encode(0x31, 0x02, 0x01)) == "31020201C9", "DVI frame: networking on");
    Check(H(ObdxDvi.SendCan(0x7E0, new byte[] { 0x02, 0x01, 0x00, 0, 0, 0, 0, 0 })) == "100C000007E00201000000000000F9", "DVI send CAN frame to 0x7E0");
    Check(H(ObdxDvi.FilterFrame(0, 0x7E8)) == "34110000000001000007E8000007FF00000000C4", "DVI acceptance filter for 0x7E8");

    // Parser: ASCII switch acks ahead of the first binary frame must not stall it (the resync bug).
    var parser = new ObdxDvi.Parser();
    var payload = new byte[] { 0x06, 0x41, 0x00, 0x11, 0x22, 0x33, 0x44 };
    var good = ObdxDvi.Encode(ObdxDvi.CmdRecv, new byte[] { 0, 0, 0x07, 0xE8 }.Concat(payload).ToArray());
    var acks = System.Text.Encoding.ASCII.GetBytes("E0\r\nOK\r\n>OK\r\n>OK\r\n>");
    var stream = acks.Concat(good).ToArray();
    var frames = parser.Feed(stream, stream.Length);
    var can = frames.Select(f => ObdxDvi.RecvCan(f.Cmd, f.Data)).FirstOrDefault(c => c != null);
    Check(can != null && can.Id == 0x7E8 && can.Data.AsSpan().SequenceEqual(payload), "DVI parser resyncs past ASCII acks and decodes the CAN frame");

    // Parser: a single stray byte before a good frame doesn't lose it.
    var p2 = new ObdxDvi.Parser();
    var g2 = ObdxDvi.Encode(ObdxDvi.CmdRecv, new byte[] { 0, 0, 0x07, 0xE8, 0x01, 0x02 });
    var s2 = new byte[] { 0xFF }.Concat(g2).Concat(g2).ToArray();
    var c2 = p2.Feed(s2, s2.Length).Select(f => ObdxDvi.RecvCan(f.Cmd, f.Data)).FirstOrDefault(c => c != null);
    Check(c2 != null && c2.Id == 0x7E8 && c2.Data.AsSpan().SequenceEqual(new byte[] { 0x01, 0x02 }), "DVI parser resyncs past a stray byte");

    // Parser across chunk boundaries: a frame split over two reads still comes out whole.
    var p3 = new ObdxDvi.Parser();
    var g3 = ObdxDvi.Encode(ObdxDvi.CmdRecv, new byte[] { 0, 0, 0x07, 0xE8, 0xAB, 0xCD });
    var first = p3.Feed(g3[..3], 3);
    Check(first.Count == 0, "DVI parser waits for the rest of a split frame");
    var rest = p3.Feed(g3[3..], g3.Length - 3);
    Check(rest.Count == 1 && ObdxDvi.RecvCan(rest[0].Cmd, rest[0].Data)!.Id == 0x7E8, "DVI parser completes a frame split across reads");
}

// ---- Log analysis: parsing, pull detection, virtual dyno, MAF tuner ----
{
    // A tiny synthetic log: Time, RPM, Throttle, Vehicle Speed — one clean WOT pull then a lift.
    var lines = new List<string> { "Time (msec),Engine Speed (rpm),Throttle Position (%),Vehicle Speed (mph)" };
    // Idle for a moment.
    for (int i = 0; i < 5; i++) lines.Add($"{i * 100},900,3,0");
    // Pull: 3000 → 6500 rpm over 2.5 s at WOT, speed rising with rpm.
    for (int i = 0; i <= 25; i++)
    {
        double ms = 500 + i * 100;
        double rpm = 3000 + i * 140;
        double mph = 30 + i * 2.4;
        lines.Add($"{ms:0},{rpm:0},95,{mph:0.0}");
    }
    // Lift off.
    for (int i = 0; i < 5; i++) lines.Add($"{3100 + i * 100},5200,4,70");

    var log = LoggedData.Parse(lines);
    Check(log.RowCount == 36, "log parses every data row");
    Check(log.Role("rpm") == 1 && log.Role("throttle") == 2 && log.Role("speed") == 3, "log finds columns by role");
    Check(Math.Abs(log.TimeS[0]) < 1e-9 && Math.Abs(log.TimeS[1] - 0.1) < 1e-9, "log time re-bases to seconds");

    var pulls = PullDetector.Find(log);
    Check(pulls.Count == 1, "pull detector finds the one WOT run");
    Check(pulls.Count == 1 && pulls[0].RpmStart <= 3100 && pulls[0].RpmEnd >= 6400, "pull spans the rpm range");
    Check(pulls.Count == 1 && Math.Abs(pulls[0].DurationS - 2.5) < 0.2, "pull duration is right");

    // A WOT run at WOT but barely rising (idling throttle blip) is not a pull.
    var flat = new List<string> { "Time (msec),Engine Speed (rpm),Throttle Position (%)" };
    for (int i = 0; i < 20; i++) flat.Add($"{i * 100},3000,95");
    Check(PullDetector.Find(LoggedData.Parse(flat)).Count == 0, "pull detector rejects a flat-rpm WOT stretch");

    // Virtual dyno: constant acceleration, no drag/roll → wheel power must equal m·a·v exactly.
    {
        double mass = 1500, a = 4.0; // kg, m/s²
        int n = 40;
        var t = new double[n]; var v = new double[n]; var rpm = new double[n];
        for (int i = 0; i < n; i++) { t[i] = i * 0.05; v[i] = 2 + a * t[i]; rpm[i] = 3000 + i * 80; }
        var p = new DynoParams { WeightLb = mass / 0.45359237, DragArea = 0, RollingResistance = 0, DrivetrainLoss = 0 };
        var dyno = VirtualDyno.Compute(t, v, rpm, p);
        Check(dyno.HasData, "virtual dyno produces a curve");
        // Check a mid-curve bucket against the exact physics: P = m·a·v at that bucket's speed.
        var mid = dyno.Curve[dyno.Curve.Count / 2];
        double vAtBucket = 2 + a * ((mid.Rpm - 3000) / 80 * 0.05);
        double expectedHp = mass * a * vAtBucket / 745.6999;
        Check(Math.Abs(mid.WheelHp - expectedHp) / expectedHp < 0.05, "virtual dyno wheel power matches m·a·v");
        Check(dyno.PeakCrankHp >= dyno.PeakWheelHp, "crank hp accounts for drivetrain loss");
    }

    // Speed-from-rpm helper: 1:1 overall ratio, 25.96\" tyre → one wheel rev per engine rev.
    {
        double sp = VirtualDyno.SpeedMsFromRpm(600, 1.0, 25.96);
        double expected = 600 / 60.0 * Math.PI * 25.96 * 0.0254; // 10 rev/s × circumference
        Check(Math.Abs(sp - expected) < 1e-6, "speed-from-rpm uses tyre circumference");
    }

    // MAF tuner: open-loop factor is measured/commanded; closed-loop uses the trims.
    var opt = new MafTuneOptions();
    Check(Math.Abs(MafTuner.FactorFor(afr: 12.0, cmd: 11.0, stft: double.NaN, ltft: double.NaN, opt)!.Value - 12.0 / 11.0) < 1e-9,
        "MAF tuner open-loop factor is measured/commanded");
    Check(Math.Abs(MafTuner.FactorFor(afr: 14.7, cmd: 14.7, stft: 5, ltft: 3, opt)!.Value - 1.08) < 1e-9,
        "MAF tuner closed-loop factor is 1 + total trim");

    // Suggest: 10% lean everywhere at 2.0 V should raise that breakpoint ~10%, leave starved cells alone.
    double[] volts = { 1.0, 1.5, 2.0, 2.5, 3.0 };
    double[] cur = { 5, 10, 20, 35, 60 };
    var obs = Enumerable.Range(0, 20).Select(_ => new MafObservation(2.0, 1.10)).ToList();
    var sug = MafTuner.Suggest(volts, cur, obs, opt);
    Check(sug[2].Samples == 20 && Math.Abs(sug[2].Suggested - 22.0) < 1e-6, "MAF tuner scales a well-sampled breakpoint");
    Check(sug[0].Samples == 0 && sug[0].Suggested == sug[0].Current, "MAF tuner leaves an unsampled breakpoint alone");
    // A wild factor is clamped to the max step.
    var wild = Enumerable.Range(0, 20).Select(_ => new MafObservation(2.5, 2.0)).ToList();
    var sugWild = MafTuner.Suggest(volts, cur, wild, opt);
    Check(Math.Abs(sugWild[3].Suggested - 35 * 1.25) < 1e-6, "MAF tuner clamps a change to the max step");
}

// ---- Knock / DAM monitor ----
{
    var m = new KnockMonitor();
    Check(m.Push(new KnockReading(0, 3000, 1.5, Dam: 1.0, Fbkc: 0, Flkc: 0)) == KnockLevel.Good, "knock: clean reading is Good");
    Check(m.Push(new KnockReading(0.1, 3200, 1.6, Dam: 0.94, Fbkc: 0, Flkc: 0)) == KnockLevel.Caution, "knock: DAM off ceiling is Caution");
    Check(m.Push(new KnockReading(0.2, 3400, 1.7, Dam: 1.0, Fbkc: -1.4, Flkc: 0)) == KnockLevel.Caution, "knock: small correction is Caution");
    Check(m.Push(new KnockReading(0.3, 3600, 1.8, Dam: 1.0, Fbkc: -2.8, Flkc: 0)) == KnockLevel.Knock, "knock: correction past the line is Knock");
    Check(m.EventCount == 1 && m.LastEvent!.Channel == "Feedback Knock Correction" && Math.Abs(m.LastEvent.Degrees + 2.8) < 1e-9, "knock: a knock event is logged with its channel and value");

    // Session worst-case tracking.
    Check(m.MinDam == 0.94 && m.WorstFbkc == -2.8, "knock: tracks lowest DAM and deepest correction");

    // Debounce: holding knock across close samples doesn't spam events; a later sample past the gap does.
    m.Push(new KnockReading(0.34, 3600, 1.8, 1.0, -2.9, 0));   // within 0.75 s gap
    Check(m.EventCount == 1, "knock: held knock within the gap doesn't add events");
    m.Push(new KnockReading(1.2, 3700, 1.9, 1.0, -2.6, 0));    // past the gap, still knocking
    Check(m.EventCount == 2, "knock: a fresh event logs after the debounce gap");

    // Recovery.
    Check(m.Push(new KnockReading(2.0, 3800, 2.0, 1.0, 0, 0)) == KnockLevel.Good, "knock: returns to Good when corrections clear");

    // Missing channels: DAM-only still classifies, FLKC absent is fine.
    var m2 = new KnockMonitor();
    Check(m2.Push(new KnockReading(0, 3000, 1.5, Dam: 1.0, Fbkc: null, Flkc: null)) == KnockLevel.Good, "knock: works with only DAM present");

    // PickParam resolves roles by name and keeps FBKC and FLKC apart.
    LogParam P(string name) => new(name, name, "deg", new ParamSource.Obd(0), 1, "Knock", false);
    var avail = new List<LogParam> { P("Feedback Knock Correction"), P("Fine Knock Learning"), StandardParams.Get("ssmDam")! };
    Check(KnockMonitor.PickParam("fbkc", avail)?.Name == "Feedback Knock Correction", "knock: picks Feedback Knock Correction");
    Check(KnockMonitor.PickParam("flkc", avail)?.Name == "Fine Knock Learning", "knock: picks Fine Knock Learning (not the FBKC one)");
    Check(KnockMonitor.PickParam("dam", avail)?.Id == "ssmDam", "knock: picks the DAM parameter");
}

// ---- Log statistics: describe, percentile, histogram, correlation ----
{
    var s = LogStats.Describe(new[] { 2.0, 4.0, 4.0, 4.0, 5.0, 5.0, 7.0, 9.0 })!;
    Check(s.Count == 8 && s.Min == 2 && s.Max == 9, "stats: count/min/max");
    Check(Math.Abs(s.Mean - 5.0) < 1e-9, "stats: mean");
    Check(Math.Abs(s.StdDev - 2.138089935) < 1e-6, "stats: sample standard deviation");
    Check(Math.Abs(s.Median - 4.5) < 1e-9, "stats: median is the 50th percentile");
    Check(LogStats.Describe(new[] { double.NaN, double.NaN }) == null, "stats: all-NaN channel has no stats");

    var only = LogStats.Describe(new[] { double.NaN, 3.0, double.NaN })!;
    Check(only.Count == 1 && only.Mean == 3.0 && only.StdDev == 0, "stats: NaN skipped, single value");

    var sorted = new[] { 1.0, 2, 3, 4, 5 };
    Check(Math.Abs(LogStats.Percentile(sorted, 0.0) - 1) < 1e-9 && Math.Abs(LogStats.Percentile(sorted, 1.0) - 5) < 1e-9, "percentile: ends");
    Check(Math.Abs(LogStats.Percentile(sorted, 0.25) - 2) < 1e-9, "percentile: interpolates");

    var h = LogStats.MakeHistogram(new[] { 0.0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }, bins: 5)!;
    Check(h.BinCount == 5 && h.Total == 11, "histogram: bins and total count");
    Check(h.Counts[^1] >= 1, "histogram: the max value lands in the last bin");
    var flat = LogStats.MakeHistogram(new[] { 3.0, 3.0, 3.0 }, bins: 4)!;
    Check(flat.Total == 3 && flat.BinWidth > 0, "histogram: a flat channel still bins without dividing by zero");
    Check(LogStats.MakeHistogram(new[] { double.NaN }, 4) == null, "histogram: null when nothing is finite");

    var up = new[] { 1.0, 2, 3, 4, 5 };
    var down = new[] { 5.0, 4, 3, 2, 1 };
    Check(Math.Abs(LogStats.Correlation(up, up)!.Value - 1) < 1e-9, "correlation: identical channels = +1");
    Check(Math.Abs(LogStats.Correlation(up, down)!.Value + 1) < 1e-9, "correlation: opposite channels = -1");
    Check(LogStats.Correlation(up, new[] { 2.0, 2, 2, 2, 2 }) == null, "correlation: a flat channel is undefined (null)");
    Check(LogStats.Correlation(new[] { 1.0 }, new[] { 1.0 }) == null, "correlation: needs at least two shared points");
    Check(Math.Abs(LogStats.Correlation(new[] { double.NaN, 1, 2, 3 }, new[] { 9.0, 1, 2, 3 })!.Value - 1) < 1e-9, "correlation: skips rows where either is NaN");

    var m = LogStats.CorrelationMatrix(new IReadOnlyList<double>[] { up, down });
    Check(Math.Abs(m[0, 0] - 1) < 1e-9 && Math.Abs(m[1, 1] - 1) < 1e-9, "correlation matrix: diagonal is 1");
    Check(Math.Abs(m[0, 1] - m[1, 0]) < 1e-12 && Math.Abs(m[0, 1] + 1) < 1e-9, "correlation matrix: symmetric, off-diagonal = -1");
}

// ---- Cell aggregation + per-cell / per-table auto-tune (shared synthetic RPM×load map) ----
{
    // A 3×3 fuel map: X = Engine Speed {2000,3000,4000} rpm, Y = Engine Load {0.5,1.0,1.5} g/rev.
    var def = new ResolvedDefinition
    {
        RomId = new RomId { XmlId = "T" },
        Scalings = new()
        {
            ["data"] = new Scaling { Name = "data", ToExpr = "x", FromExpr = "x", StorageType = "uint8" },
            ["rpm"] = new Scaling { Name = "rpm", ToExpr = "x*1000", FromExpr = "x/1000", StorageType = "uint8", Units = "RPM" },
            ["load"] = new Scaling { Name = "load", ToExpr = "x*0.5", FromExpr = "x*2", StorageType = "uint8", Units = "g/rev" },
        },
        Tables = new()
        {
            new TableDef
            {
                Name = "fuel", Type = "3D", Address = 8, Scaling = "data", SizeX = 3, SizeY = 3,
                Axes = new()
                {
                    new TableDef { Name = "Engine Speed", Type = "X Axis", Address = 0, Elements = 3, Scaling = "rpm" },
                    new TableDef { Name = "Engine Load", Type = "Y Axis", Address = 4, Elements = 3, Scaling = "load" },
                },
            },
        },
        MissingIncludes = new(),
    };
    var rom = new byte[32];
    rom[0] = 2; rom[1] = 3; rom[2] = 4;   // rpm axis -> 2000,3000,4000
    rom[4] = 1; rom[5] = 2; rom[6] = 3;   // load axis -> 0.5,1.0,1.5
    for (int i = 8; i < 17; i++) rom[i] = 100; // data cells all 100
    var table = RomTable.Open(def, "fuel");
    Check(table.Rows == 3 && table.Cols == 3, "synthetic fuel table opens 3×3");
    Check(table.X!.Values(rom)![1] == 3000 && table.Y!.Values(rom)![1] == 1.0, "synthetic axes read 3000 rpm / 1.0 g/rev");

    // CellAggregator: pool an AFR channel onto the map's cells.
    var aggLines = new List<string> { "Time (msec),Engine Speed (rpm),Engine Load (g/rev),Air/Fuel Ratio (AFR)" };
    aggLines.Add("0,3000,1.0,12.0");
    aggLines.Add("100,3000,1.0,13.0");
    aggLines.Add("200,3000,1.0,14.0");
    aggLines.Add("300,2000,0.5,15.0");
    var aggLog = LoggedData.Parse(aggLines);
    var grid = CellAggregator.FromLog(table, rom, aggLog, aggLog.Role("afr"));
    Check(grid.Count(1, 1) == 3 && Math.Abs(grid.Mean(1, 1) - 13.0) < 1e-9, "cell aggregate: 3 samples pool onto cell (1,1), mean 13.0");
    Check(grid.Count(0, 0) == 1 && grid.CellsHit == 2 && grid.TotalSamples == 4, "cell aggregate: hit counts and totals");

    // FuelTableTuner: open-loop lean (12.1 vs 11.0 commanded = +10%) at cell (1,1) → raise it ~10%.
    var fLines = new List<string> { "Time (msec),Engine Speed (rpm),Engine Load (g/rev),Air/Fuel Ratio (AFR),Commanded AFR (AFR)" };
    for (int i = 0; i < 8; i++) fLines.Add($"{i * 100},3000,1.0,12.1,11.0");
    var fLog = LoggedData.Parse(fLines);
    var current = table.Codec.Read(rom); // all 100
    var sug = FuelTableTuner.Suggest(table, rom, fLog, current);
    var c11 = sug.FirstOrDefault(c => c.Row == 1 && c.Col == 1);
    Check(c11 != null && c11.Samples == 8 && Math.Abs(c11.Suggested - 110) < 0.5, "fuel tuner: lean cell raised ~10%");
    Check(sug.All(c => c.Row == 1 && c.Col == 1), "fuel tuner: only the sampled cell is suggested");

    // Clamp: 14.0 vs 10.0 commanded = +40%, capped to +25%.
    var fClamp = new List<string> { "Time (msec),Engine Speed (rpm),Engine Load (g/rev),Air/Fuel Ratio (AFR),Commanded AFR (AFR)" };
    for (int i = 0; i < 8; i++) fClamp.Add($"{i * 100},3000,1.0,14.0,10.0");
    var cc = FuelTableTuner.Suggest(table, rom, LoggedData.Parse(fClamp), current).First(c => c.Row == 1 && c.Col == 1);
    Check(Math.Abs(cc.Suggested - 125) < 0.5, "fuel tuner: a big correction is clamped to the 25% step");

    // Min samples: 3 lean samples (< default 6) → the cell is seen but not moved.
    var fFew = new List<string> { "Time (msec),Engine Speed (rpm),Engine Load (g/rev),Air/Fuel Ratio (AFR),Commanded AFR (AFR)" };
    for (int i = 0; i < 3; i++) fFew.Add($"{i * 100},3000,1.0,12.1,11.0");
    var few = FuelTableTuner.Suggest(table, rom, LoggedData.Parse(fFew), current).First();
    Check(few.Samples == 3 && !few.Changed, "fuel tuner: a thinly-sampled cell is shown but not changed");

    // KnockTimingAdvisor: a cell that pulled 1.5° → suggest 1.5° less timing; cap at 2°.
    var tCur = Enumerable.Repeat(20.0, 9).ToArray();
    var kLines = new List<string> { "Time (msec),Engine Speed (rpm),Engine Load (g/rev),Feedback Knock Correction (deg),Fine Knock Learning (deg)" };
    for (int i = 0; i < 4; i++) kLines.Add($"{i * 100},3000,1.0,-1.5,0");
    var kSug = KnockTimingAdvisor.Suggest(table, rom, LoggedData.Parse(kLines), tCur).First(c => c.Row == 1 && c.Col == 1);
    Check(Math.Abs(kSug.Suggested - 18.5) < 1e-9 && kSug.Changed, "knock timing: pulls the observed 1.5° from the knocking cell");
    var kCap = new List<string> { "Time (msec),Engine Speed (rpm),Engine Load (g/rev),Feedback Knock Correction (deg),Fine Knock Learning (deg)" };
    for (int i = 0; i < 4; i++) kCap.Add($"{i * 100},3000,1.0,-3.0,0");
    var capped = KnockTimingAdvisor.Suggest(table, rom, LoggedData.Parse(kCap), tCur).First(c => c.Row == 1 && c.Col == 1);
    Check(Math.Abs(capped.Suggested - 18.0) < 1e-9, "knock timing: the per-pass pull is capped at 2°");
    var kClean = new List<string> { "Time (msec),Engine Speed (rpm),Engine Load (g/rev),Feedback Knock Correction (deg),Fine Knock Learning (deg)" };
    for (int i = 0; i < 4; i++) kClean.Add($"{i * 100},3000,1.0,0,0");
    Check(KnockTimingAdvisor.Suggest(table, rom, LoggedData.Parse(kClean), tCur).Count == 0, "knock timing: nothing to do when no timing was pulled");

    // OverlayTuner: the single auto-tune entry point the on-table overlay uses. A fuel map routes to the
    // cell-by-cell fuel tuner (same answer); a 1-D MAF-voltage curve routes to the MAF tuner.
    Check(!OverlayTuner.IsMafVoltageTable(table), "overlay tuner: a fuel map is not treated as a MAF curve");
    var routedFuel = OverlayTuner.Suggest(table, rom, fLog, current).FirstOrDefault(c => c.Row == 1 && c.Col == 1);
    Check(routedFuel != null && Math.Abs(routedFuel.Suggested - 110) < 0.5, "overlay tuner: routes a fuel map through the fuel tuner");

    var mafDef = new ResolvedDefinition
    {
        RomId = new RomId { XmlId = "M" },
        Scalings = new()
        {
            ["gps"] = new Scaling { Name = "gps", ToExpr = "x", FromExpr = "x", StorageType = "uint8", Units = "g/s" },
            ["volt"] = new Scaling { Name = "volt", ToExpr = "x*0.02", FromExpr = "x/0.02", StorageType = "uint8", Units = "V" },
        },
        Tables = new()
        {
            new TableDef
            {
                Name = "Mass Airflow Sensor Scaling", Type = "2D", Address = 8, Scaling = "gps", SizeY = 4,
                Axes = new() { new TableDef { Name = "MAF Sensor Voltage", Type = "Y Axis", Address = 0, Elements = 4, Scaling = "volt" } },
            },
        },
        MissingIncludes = new(),
    };
    var mrom = new byte[32];
    mrom[0] = 50; mrom[1] = 100; mrom[2] = 150; mrom[3] = 200;   // voltage axis -> 1,2,3,4 V
    for (int i = 8; i < 12; i++) mrom[i] = 100;                   // g/s values
    var mtable = RomTable.Open(mafDef, "Mass Airflow Sensor Scaling");
    Check(mtable.Rows == 4 && mtable.Cols == 1, "overlay tuner: MAF scaling opens as a 1-D curve");
    Check(OverlayTuner.IsMafVoltageTable(mtable), "overlay tuner: a 1-D MAF voltage curve is detected");
    var mafLog = new List<string> { "Time (msec),MAF Sensor Voltage (V),Air/Fuel Ratio (AFR),Commanded AFR (AFR)" };
    for (int i = 0; i < 12; i++) mafLog.Add($"{i * 100},2.0,12.1,11.0");   // at 2 V, running +10% lean
    var mafRouted = OverlayTuner.Suggest(mtable, mrom, LoggedData.Parse(mafLog), mtable.Codec.Read(mrom));
    Check(mafRouted.Count == 4 && mafRouted.All(c => c.Col == 0), "overlay tuner: a MAF curve yields one suggestion per breakpoint");
    Check(mafRouted.Any(c => c.Changed && c.Suggested > c.Current), "overlay tuner: the MAF breakpoint seeing lean data is raised");
}

// ---- Intelligent log analyzer: surface knock, lean, trims, boost; stay quiet on a clean log ----
{
    var lines = new List<string>
    {
        "Time (msec),Engine Speed (rpm),Throttle Position (%),Air/Fuel Ratio (AFR),Commanded AFR (AFR)," +
        "Short Term Fuel Trim (%),Long Term Fuel Trim (%),Feedback Knock Correction (deg),Fine Knock Learning (deg)," +
        "Target Boost (psi),Boost (psi)",
    };
    // A WOT pull that runs lean, trims high, overshoots boost, then knocks.
    for (int i = 0; i < 10; i++)
    {
        double ms = i * 100, rpm = 3000 + i * 200;
        double fbkc = i >= 7 ? -2.9 : 0;      // knock late in the pull
        lines.Add($"{ms:0},{rpm:0},95,12.8,11.5,8,6,{fbkc:0.0},0,18.0,20.0");
    }
    var log = LoggedData.Parse(lines);
    var insights = LogAnalyzer.Analyze(log);
    Check(insights.Any(i => i.Category == "Knock" && i.Severity == InsightSeverity.Warning), "analyzer: flags knock events as a warning");
    Check(insights.Any(i => i.Category == "Fueling" && i.Title.Contains("Lean")), "analyzer: flags lean at WOT");
    Check(insights.Any(i => i.Category == "Fuel trims"), "analyzer: flags fuel trims out of range");
    Check(insights.Any(i => i.Category == "Boost" && i.Title.Contains("overshoot")), "analyzer: flags boost overshoot");
    Check(insights.Any(i => i.Table == "MAF Sensor Scaling") && insights.Any(i => i.Table == "Base Timing"),
        "analyzer: ties findings to the tables to change");
    Check(insights[0].Severity == InsightSeverity.Warning, "analyzer: most serious finding is ranked first");

    // A clean cruise log: at target, no knock, trims tiny, boost tracking → no warnings.
    var clean = new List<string>
    {
        "Time (msec),Engine Speed (rpm),Throttle Position (%),Air/Fuel Ratio (AFR),Commanded AFR (AFR)," +
        "Short Term Fuel Trim (%),Long Term Fuel Trim (%),Feedback Knock Correction (deg),Fine Knock Learning (deg)," +
        "Target Boost (psi),Boost (psi)",
    };
    for (int i = 0; i < 10; i++) clean.Add($"{i * 100},{2500 + i * 100},95,14.7,14.7,2,1,0,0,15.0,15.0");
    var cleanInsights = LogAnalyzer.Analyze(LoggedData.Parse(clean));
    Check(!cleanInsights.Any(i => i.Severity == InsightSeverity.Warning), "analyzer: a clean log raises no warnings");

    // Missing channels: a bare RPM/throttle log just finds nothing rather than throwing.
    var bare = LoggedData.Parse(new[] { "Time (msec),Engine Speed (rpm),Throttle Position (%)", "0,3000,95", "100,3500,95" });
    Check(LogAnalyzer.Analyze(bare).Count == 0, "analyzer: no channels to judge means no (and no crash) findings");
}

// ---- Wideband: ASCII serial decode, reading conversions, controller presets ----
{
    // Number extraction from a messy line.
    var nums = AsciiWidebandParser.ExtractNumbers("A14.70,L0.998,-2.5 end");
    Check(nums.Count == 3 && Math.Abs(nums[0] - 14.70) < 1e-9 && Math.Abs(nums[2] + 2.5) < 1e-9,
        "wideband ASCII: pulls every signed decimal off a line in order");

    // AFR-per-line decode, split across Feed calls (partial line buffered).
    var aem = new AsciiWidebandParser("AEM", 9600, valueIsLambda: false);
    Check(aem.Feed(System.Text.Encoding.ASCII.GetBytes("14.")).Count == 0, "wideband ASCII: a partial line yields nothing yet");
    var r = aem.Feed(System.Text.Encoding.ASCII.GetBytes("70\r\n"));
    Check(r.Count == 1 && Math.Abs(r[0].Afr - 14.70) < 1e-9 && Math.Abs(r[0].Lambda - 14.70 / 14.7) < 1e-9 && r[0].Valid,
        "wideband ASCII: completes the line across feeds and converts AFR→lambda");

    // Lambda-per-line decode (14Point7 style).
    var sp = new AsciiWidebandParser("Spartan", 9600, valueIsLambda: true);
    var lr = sp.Feed(System.Text.Encoding.ASCII.GetBytes("0.850\n"));
    Check(lr.Count == 1 && Math.Abs(lr[0].Lambda - 0.850) < 1e-9 && Math.Abs(lr[0].Afr - 0.850 * 14.7) < 1e-9,
        "wideband ASCII: lambda line converts to AFR");

    // Two readings in one feed; an implausible value is flagged invalid.
    var multi = new AsciiWidebandParser("g", 9600, valueIsLambda: true).Feed(System.Text.Encoding.ASCII.GetBytes("1.00\n5.0\n"));
    Check(multi.Count == 2 && multi[0].Valid && !multi[1].Valid, "wideband ASCII: emits per line; out-of-range lambda is invalid");

    // Stoich affects the AFR conversion (E85 ~9.8).
    var e85 = WidebandReading.FromLambda(1.0, stoich: 9.8);
    Check(Math.Abs(e85.Afr - 9.8) < 1e-9, "wideband: stoich sets the AFR for lambda=1");

    // Controller presets: ASCII ones build a parser; Innovate's binary stream does not (pending verification).
    Check(WidebandControllers.Create("aem") is AsciiWidebandParser, "wideband presets: AEM builds an ASCII parser");
    Check(WidebandControllers.Create("innovate") is null, "wideband presets: Innovate MTS has no shipped decoder yet");
    Check(WidebandControllers.Find("14point7")!.ValueIsLambda && WidebandControllers.Find("aem")!.Ascii,
        "wideband presets: 14Point7 is lambda, AEM is ASCII");
}

// ---- LogMeta: parse the .meta.json sidecar and match it to a ROM ----
{
    var metaJson = @"{
      ""format"": ""raytuned-log"", ""app"": ""RayTuned 0.1.0"", ""csvFile"": ""x.csv"", ""samples"": 1234,
      ""vehicle"": { ""model"": ""WRX"", ""platform"": ""WrxVa"", ""vin"": ""JF1VA..."", ""romId"": ""4B4C9D30"", ""calId"": ""LF9G002T"" },
      ""interface"": ""OBDX Pro VX"", ""timeColumn"": ""Time (msec)"",
      ""columns"": [ {""id"":""rpm"",""name"":""Engine Speed"",""unit"":""rpm"",""header"":""Engine Speed (rpm)"",""decimals"":0,""source"":""OBD2 PID 0x0C""} ]
    }";
    var m = LogMeta.Parse(metaJson);
    Check(m != null && m.RomId == "4B4C9D30" && m.CalId == "LF9G002T" && m.Samples == 1234, "log meta: parses vehicle + samples");
    Check(m!.Columns.Count == 1 && m.Columns[0].Id == "rpm" && m.Columns[0].Header == "Engine Speed (rpm)", "log meta: parses columns");
    Check(m.MatchesRom("4b4c9d30", "LF9G002T") == true, "log meta: matches the same ROM (case-insensitive)");
    Check(m.MatchesRom("DEADBEEF", "LF75300H") == false, "log meta: a different cal ID is a mismatch");
    Check(m.MatchesRom(null, null) == null, "log meta: nothing to compare means no verdict");
    Check(LogMeta.Parse("not json") == null && LogMeta.Parse("") == null, "log meta: junk/empty parse to null, not a crash");

    // AFR role matching now covers SUBUDS lambda channels and a dedicated wideband column.
    var subuds = LoggedData.Parse(new[] { "Time (msec),Engine Speed (rpm),A/F Sensor Lambda (lambda),Closed Loop Lambda (lambda)", "0,3000,1.0,0.95" });
    Check(subuds.Role("afr") == 2, "log roles: SUBUDS 'A/F Sensor Lambda' resolves as afr");
    Check(subuds.Role("cmdAfr") == 3, "log roles: SUBUDS 'Closed Loop Lambda' resolves as cmdAfr");
    var wb = LoggedData.Parse(new[] { "Time (msec),Engine Speed (rpm),Wideband AFR (AFR)", "0,3000,14.7" });
    Check(wb.Role("afr") == 2, "log roles: a 'Wideband' column resolves as afr");

    // With both an ECU A/F sensor and an external wideband column, afr prefers the wideband wherever it sits.
    var both = LoggedData.Parse(new[] { "Time (msec),Engine Speed (rpm),A/F Sensor Lambda (lambda),Wideband AFR (AFR)", "0,3000,1.0,14.7" });
    Check(both.Role("afr") == 3, "log roles: a wideband column wins over the ECU A/F sensor");
}

// ---- Live-CSV recorder: write a RomRaider-style log with an external Wideband column, read it back ----
{
    var dir = Path.Combine(Path.GetTempPath(), "raytuned-rec-" + Guid.NewGuid().ToString("N"));
    try
    {
        var rpm = StandardParams.Get("rpm")!;
        var ecuAfr = new LogParam("ssmAf", "A/F Sensor Lambda", "lambda", new ParamSource.Ssm("ssmAf", 1), 3, "Fueling", true);
        var wbCol = new LogParam("wbafr", "Wideband AFR", "AFR", new ParamSource.External("AEM X-Series"), 2, "Fueling", true);
        var info = new EcuInfo("OBDX Pro VX", "JF1VA...", "4B4C9D30", null, new HashSet<int>(), "LF9G002T");

        var writer = new DataLogger(dir).Start(new[] { rpm, ecuAfr, wbCol }, info, "9.9-test");
        double[] wbAfr = { 14.70, 12.55, 11.80 };
        for (int i = 0; i < 3; i++)
            writer.Write(new LogSample(i * 100, new Dictionary<string, double>
                { ["rpm"] = 3000 + i * 500, ["ssmAf"] = 1.0, ["wbafr"] = wbAfr[i] }));
        var csvPath = writer.CsvPath;
        writer.Close();

        var log = LoggedData.Load(csvPath);
        Check(log.RowCount == 3 && log.Find("wideband afr") >= 0, "recorder: writes the Wideband column to the CSV");
        Check(log.Role("afr") == log.Find("wideband afr"), "recorder: the saved wideband is what the auto-tuner reads as afr");
        var afrCol = log.Column(log.Role("afr"));
        Check(Math.Abs(afrCol[1] - 12.55) < 1e-6, "recorder: wideband values round-trip through the CSV");

        var meta = LogMeta.ForCsv(csvPath);
        Check(meta != null && meta.CalId == "LF9G002T", "recorder: writes a .meta.json with the calibration");
        Check(meta!.Columns.Any(c => c.Id == "wbafr" && c.Source != null && c.Source.Contains("external")),
            "recorder: the meta marks the wideband column as an external source");
    }
    finally { try { Directory.Delete(dir, true); } catch { } }
}

// ---- FR-S / BRZ / 86 Denso SH72531 bootloader cryptography (ported from FastECU) ----
{
    // The payload cipher is a Feistel network; decrypt reverses the encrypt round keys, so a round trip
    // over any whole number of 4-byte words returns the original bytes. This guards the port's inner loop.
    var rnd = new Random(0x72531);
    var plain = new byte[0x400];
    rnd.NextBytes(plain);
    var enc = DensoSh72531.EncryptPayload(plain);
    var dec = DensoSh72531.DecryptPayload(enc);
    Check(enc.Length == plain.Length && dec.AsSpan().SequenceEqual(plain), "SH72531 payload cipher round-trips (decrypt∘encrypt = identity)");
    Check(!enc.AsSpan().SequenceEqual(plain), "SH72531 payload cipher actually scrambles the data");

    // A word of zeroes is not left as zeroes, and the transform is deterministic.
    var z = DensoSh72531.EncryptPayload(new byte[4]);
    Check(z.Length == 4 && !(z[0] == 0 && z[1] == 0 && z[2] == 0 && z[3] == 0), "SH72531 cipher maps 0x00000000 to non-zero");
    Check(DensoSh72531.EncryptPayload(new byte[4]).AsSpan().SequenceEqual(z), "SH72531 cipher is deterministic");

    // Trailing bytes that don't fill a 4-byte word are dropped, exactly as FastECU's len &= ~3 does.
    Check(DensoSh72531.EncryptPayload(new byte[6]).Length == 4, "SH72531 cipher drops a partial trailing word");

    // SecurityAccess key: 4 bytes in, 4 bytes out, deterministic, and not a pass-through of the seed.
    var seed = new byte[] { 0x12, 0x34, 0x56, 0x78 };
    var key = DensoSh72531.SeedKey(seed);
    Check(key.Length == 4, "SH72531 seed→key returns 4 bytes");
    Check(DensoSh72531.SeedKey(seed).AsSpan().SequenceEqual(key), "SH72531 seed→key is deterministic");
    Check(!key.AsSpan().SequenceEqual(seed), "SH72531 seed→key is not the identity");
    Check(!DensoSh72531.SeedKey(new byte[] { 0x12, 0x34, 0x56, 0x79 }).AsSpan().SequenceEqual(key), "SH72531 seed→key depends on every seed byte");

    // Routing: a BRZ cal id is recognised as SH72531 and has no WRX engine profile, so a backup takes the
    // on-board-kernel read, not the WRX UDS read or plain SSM.
    Check(DensoSh72531Flasher.IsFa20Sh72531("ZA1JD00C"), "SH72531 detector recognises a BRZ/86 cal id");
    Check(!DensoSh72531Flasher.IsFa20Sh72531("LF9G002T"), "SH72531 detector ignores a WRX cal id");
    Check(!DensoSh72531Flasher.IsFa20Sh72531(null), "SH72531 detector handles a missing cal id");
    Check(EngineProfile.ForCalId("ZA1JD00C") == null, "a BRZ cal id has no WRX engine profile, so a backup routes to the OBK read");
}

// ---- SH72531 write guardrails: every refusal here happens before any ECU command is sent ----
{
    var ecu = new EcuClient(new CanLink(new SimulatedTransport(new SimulatedEcu())));

    try { DensoSh72531Flasher.WriteRomAsync(ecu, new byte[0x100000]).GetAwaiter().GetResult(); Check(false, "SH72531 write refuses a wrong-size image"); }
    catch (FlashException) { Check(true, "SH72531 write refuses a wrong-size image"); }

    var brzBin = @"C:\Users\Raymond\Documents\GT86 Files\brz-frs-stock-roms\roms\ZA1JD00C.bin";
    if (File.Exists(brzBin))
    {
        var stock = File.ReadAllBytes(brzBin);
        if (stock.Length == DensoSh72531Flasher.RomSize)
        {
            var dbw = new SubaruDbwChecksum(0x13F500, 0x13F5E8);
            Check(dbw.IsValid(stock), "stock BRZ ROM has a valid subarudbw checksum");

            var bad = (byte[])stock.Clone();
            bad[0x9000] ^= 0xFF;
            if (!dbw.IsValid(bad))
            {
                try { DensoSh72531Flasher.WriteRomAsync(ecu, bad).GetAwaiter().GetResult(); Check(false, "SH72531 write refuses a bad-checksum image"); }
                catch (FlashException e) { Check(e.Message.Contains("checksum", StringComparison.OrdinalIgnoreCase), "SH72531 write refuses an image whose checksum isn't valid"); }
            }

            var bt = new EcuClient(new CanLink(new SimulatedTransport(new SimulatedEcu(() => stock) { EngineRpm = 0 }), wired: false));
            try { DensoSh72531Flasher.WriteRomAsync(bt, stock).GetAwaiter().GetResult(); Check(false, "SH72531 write refuses a non-cable link"); }
            catch (FlashException e) { Check(e.Message.Contains("cable", StringComparison.OrdinalIgnoreCase), "SH72531 write refuses a non-cable (e.g. Bluetooth) link"); }
        }
    }
    else Console.WriteLine("SKIP  SH72531 checksum/link guardrail test (BRZ ROM not found)");
}

// ---- Fast logging: hybrid UDS 0x2A periodic + 0x22 overflow (2015–2021 WRX) ----
{
    // Plan: neighbours share a ≤ 7-byte window; every window is ONE contiguous range (the SH7254x quirk).
    var rpm = new SubUds.Need("rpm", 0xFFF8C0F8, 2);
    var maf = new SubUds.Need("maf", 0xFFF8C0FC, 2);
    var p1 = SubUdsPeriodicPlan.Build(new[] { maf, rpm });
    Check(p1.Windows.Count == 1 && p1.Windows[0] == new RamRange(0xFFF8C0F8, 6) && p1.Overflow == null,
        "fast plan: RPM + MAF 4 bytes apart share one 6-byte window, nothing overflows");
    var frame = new byte[] { 0x00, 0x2E, 0xE0, 0x00, 0x00, 0x04, 0xB0, 0x00 };
    var dec = p1.Decode(new[] { frame });
    Check(dec["rpm"].SequenceEqual(new byte[] { 0x2E, 0xE0 }) && dec["maf"].SequenceEqual(new byte[] { 0x04, 0xB0 }),
        "fast plan: a value at address a sits at frame byte 1 + (a − window start)");

    // More than five windows: the five that matter most get the 100 Hz slots, the rest go to 0x22 F300.
    string[] names = { "Coolant Temperature", "Engine Speed", "Intake Air Temperature", "Feedback Knock Correction",
                       "Battery Voltage", "Ignition Timing", "Throttle Position", "Manifold Relative Pressure" };
    var spread = names.Select((n, i) => new SubUds.Need(n, 0xFFF80000 + i * 0x100, 1)).ToList();
    spread.Add(new SubUds.Need("Big Block", 0xFFF90000, 12)); // longer than a window: always 0x22
    var p2 = SubUdsPeriodicPlan.Build(spread, FastSlotPriority.Weight);
    var fastKeys = p2.FastKeys.ToHashSet();
    Check(p2.Windows.Count == 5 && p2.Windows.All(w => w.Length <= 7), "fast plan: capped at 5 windows of ≤ 7 bytes");
    Check(new[] { "Engine Speed", "Feedback Knock Correction", "Ignition Timing", "Throttle Position", "Manifold Relative Pressure" }.All(fastKeys.Contains),
        "fast plan: RPM, feedback knock, timing, throttle and boost win the fast slots");
    Check(p2.OverflowNeeds.Select(n => n.Key).OrderBy(k => k).SequenceEqual(new[] { "Battery Voltage", "Big Block", "Coolant Temperature", "Intake Air Temperature" }),
        "fast plan: temperatures, battery and the 12-byte block go to the 0x22 overflow");
    Check(p2.Windows.Zip(p2.Windows.Skip(1)).All(t => t.First.Address < t.Second.Address), "fast plan: slots ordered by address (F200…F204)");
    Check(FastSlotPriority.Weight("Target Boost") < FastSlotPriority.Weight("Manifold Relative Pressure"),
        "fast plan: target boost ranks below actual boost");

    // Stream against the simulated ECU, which enforces the real rules (L5 or 7F 2A 33, one PDID per request,
    // 5 slots, only range[0] streamed).
    var simTx = new SimulatedTransport(new SimulatedEcu());
    var simSession = new EcuSession(simTx);
    var simInfo = simSession.ConnectAsync().GetAwaiter().GetResult();
    Check(simInfo.UdsEcuId == "53494D3031" && simInfo.SsmInitHex == null && simInfo.RomId == simInfo.UdsEcuId,
        "fast connect: 22 F182 answers first, so the slow SSM init is skipped");

    var simNeeds = new[]
    {
        new SubUds.Need("fbk", 0xFFF8A79A, 1), new SubUds.Need("flk", 0xFFF8A7A7, 1),
        new SubUds.Need("rpm", 0xFFF8B496, 2), new SubUds.Need("maf", 0xFFF8B4A0, 2),
        new SubUds.Need("ect", 0xFFF8B4A4, 1), new SubUds.Need("tps", 0xFFF8B4A5, 1), new SubUds.Need("map", 0xFFF8B4A6, 1),
    };
    var simPlan = SubUdsPeriodicPlan.Build(simNeeds);
    Check(simPlan.Windows.Count == 4 && simPlan.Overflow == null, "fast plan: the simulator set fits 4 slots (MAF/ECT/TPS/MAP in one 7-byte window)");
    var stream = SubUdsPeriodicStream.StartAsync(simSession.Ecu, simTx, EngineProfile.WrxFa20_2015_2021, simPlan).GetAwaiter().GetResult();
    Check(simTx.Ecu.ActivePeriodic == 4, "fast stream: L5 unlock, defines and 2A 03 accepted — 4 PDIDs streaming");
    var sw1 = stream.NextSweepAsync(1000).GetAwaiter().GetResult();
    Check(sw1 != null && sw1.Values["rpm"].SequenceEqual(new byte[] { 0x2E, 0xE0 }) && sw1.Values["map"].SequenceEqual(new byte[] { 0xD0 }),
        "fast stream: a sweep decodes RPM and boost from the periodic frames");
    simTx.Ecu.PokeRam(0xFFF8B496, 0x3A);
    PeriodicSweep? moved = null;
    for (int i = 0; i < 20 && moved == null; i++)
    {
        var s = stream.NextSweepAsync(1000).GetAwaiter().GetResult();
        if (s != null && s.Values["rpm"][0] == 0x3A) moved = s;
    }
    Check(moved != null && !moved.Raw.SequenceEqual(sw1!.Raw), "fast stream: a RAM change shows up in the next sweeps");
    stream.StopAsync().GetAwaiter().GetResult();
    Check(simTx.Ecu.ActivePeriodic == 0, "fast stream: teardown (2A 04 / 2C 03 / 10 01) stops every PDID");
    simTx.Ecu.PokeRam(0xFFF8B496, 0x2E);

    // The engine end to end: SUBUDS + an OBD value, cal id with a level-5 key → fast path; rows deduplicated.
    var simParams = SubUdsDef.SimulatorParams();
    var coolantObd = StandardParams.Available(simInfo.SupportedPids, simInfo.RomId, simInfo.CalId).FirstOrDefault(p => p.Source is ParamSource.Obd o && o.Pid == 0x05);
    var logged = simParams.Concat(coolantObd != null ? new[] { coolantObd } : Array.Empty<LogParam>()).ToList();
    var wrxInfo = simInfo with { CalId = "LF9G002T" };
    var eng = new LogEngine(simSession.Ecu, wrxInfo, logged);
    Check(eng.FastEligible, "fast engine: eligible (SUBUDS values, L5 key for LF9G, periodic-capable cable)");
    var rows = new List<LogSample>();
    bool sawFast = false; double streamHz = 0;
    using (var runCts = new CancellationTokenSource(1300))
    {
        try
        {
            eng.RunAsync(s => { lock (rows) rows.Add(s); if (eng.FastActive) { sawFast = true; streamHz = Math.Max(streamHz, eng.StreamHz); } }, ct: runCts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { }
    }
    var rpmParam = simParams.First(p => p.Name.Contains("Engine Speed", StringComparison.OrdinalIgnoreCase));
    Check(sawFast && eng.FastFallbackReason == null, $"fast engine: ran on the 0x2A stream ({eng.FastNote})");
    Check(rows.Any(r => r.Values.TryGetValue(rpmParam.Id, out var v) && Math.Abs(v - 3000) < 1), "fast engine: rows carry RPM 3000 from the stream");
    Check(coolantObd == null || rows.Any(r => r.Values.ContainsKey(coolantObd.Id)), "fast engine: OBD values arrive from the background refresh");
    Check(rows.Count is >= 2 and <= 12, $"fast engine: unchanged sweeps are not written ({rows.Count} rows over 1.3 s, heartbeat only)");
    Check(streamHz > 20, $"fast engine: raw stream well above the row rate ({streamHz:F0} Hz sweeps)");
    Check(simTx.Ecu.ActivePeriodic == 0, "fast engine: stopping logging tears the stream down");

    // An ECU that refuses 0x2A: permanent fallback to plain 0x22 — logging carries on.
    simTx.Ecu.RefusePeriodic = true;
    var eng2 = new LogEngine(simSession.Ecu, wrxInfo, simParams);
    var rows2 = new List<LogSample>();
    using (var runCts = new CancellationTokenSource(800))
    {
        try { eng2.RunAsync(s => { lock (rows2) rows2.Add(s); }, ct: runCts.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
    }
    Check(eng2.FastFallbackReason != null && !eng2.FastEligible, $"fast engine: a refusal falls back for good ({eng2.FastFallbackReason})");
    Check(rows2.Any(r => r.Values.TryGetValue(rpmParam.Id, out var v) && Math.Abs(v - 3000) < 1), "fast engine: plain 0x22 logging still delivers RPM after the fallback");
    simTx.Ecu.RefusePeriodic = false;

    // Not a WRX with a level-5 key (the simulator's own cal id): never tries the fast path.
    Check(!new LogEngine(simSession.Ecu, simInfo, simParams).FastEligible, "fast engine: a calibration without a level-5 key stays on 0x22");
    simSession.CloseAsync().GetAwaiter().GetResult();
}

Console.WriteLine($"\n{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;

// A transport that swallows the first N requests (no answer), so the reads time out — simulating the cold-bus
// miss on the first multi-frame 22 F182 right after connect. After the quota it delegates to the real inner.
sealed class FlakyTransport : ICanTransport
{
    private readonly ICanTransport _inner;
    private int _dropSends;
    public FlakyTransport(ICanTransport inner, int dropSends) { _inner = inner; _dropSends = dropSends; }
    public string DisplayName => _inner.DisplayName;
    public Action<string>? TrafficListener { get => _inner.TrafficListener; set => _inner.TrafficListener = value; }
    public Task OpenAsync(int bitrate = 500_000, CancellationToken ct = default) => _inner.OpenAsync(bitrate, ct);
    public Task CloseAsync() => _inner.CloseAsync();
    public void ClearReceive() => _inner.ClearReceive();
    public Task<CanFrame?> ReceiveAsync(long timeoutMs, CancellationToken ct = default) => _inner.ReceiveAsync(timeoutMs, ct);
    public Task SendAsync(CanFrame frame, CancellationToken ct = default)
    {
        if (_dropSends > 0) { _dropSends--; return Task.CompletedTask; } // swallow: no answer, the read times out
        return _inner.SendAsync(frame, ct);
    }
}
