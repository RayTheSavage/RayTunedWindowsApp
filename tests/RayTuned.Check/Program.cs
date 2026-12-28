// Checks RayTuned.Core against the real ROMs and definitions in "Documents\GT86 Files" (never bundled).
// Prints PASS/FAIL per check and exits 1 if anything failed.
using RayTuned.Core;

// "--part flash" (or roms, logging, features and so on) runs one group; the groups share nothing, so tests/run-checks.ps1 runs them side by side.
int partAt = Array.IndexOf(args, "--part");
string? partName = partAt >= 0 ? args[partAt + 1] : null;
if (partName is not (null or "flash" or "flash2" or "roms" or "logging" or "rest" or "brz" or "brz2" or "cars" or "cars15" or "cars40" or "files" or "defs" or "features" or "ai" or "maps" or "others" or "others2" or "others3" or "others4" or "light" or "pops" or "cvt" or "na")) { Console.WriteLine($"Unknown part {partName}"); return 2; }
bool Part(string name) => partName == null || partName == name;
var rootArg = args.Where((_, i) => partAt < 0 || (i != partAt && i != partAt + 1)).FirstOrDefault();
var root = rootArg ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "GT86 Files");
int pass = 0, fail = 0;
object counting = new();
void Check(bool ok, string what)
{
    lock (counting) { if (ok) pass++; else fail++; }
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
}

string wrxRoms = Path.Combine(root, "wrx-2015-2021", "stock-roms");
string wrxOwn = Path.Combine(root, "wrx-2015-2021", "raytuned-defs", "own");
string frsRoms = Path.Combine(root, "brz-frs-stock-roms", "roms");
// Every Subaru ROM there is, of any market. Nearly two thousand files, so only the ones a check needs are opened.
string masterRoms = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Stock ROMS (Master)", "Subaru");
string[] master = Directory.Exists(masterRoms) ? Directory.GetFiles(masterRoms, "*", SearchOption.AllDirectories) : Array.Empty<string>();
// The calibrations whose ROM is only there.
string[] alone = { "LF75301K", "LF75400S", "LF75402S", "LF75403S", "LF75402H", "LF79101P", "LF9C101P", "LF9G001T" };
var added = master.Where(f => alone.Any(Path.GetFileName(f).StartsWith)).ToList();
string frsEf = Path.Combine(root, "brz-frs-definitions", "EcuFlash", "subaru standard");

// ---- Scaling expressions ----
Check(Math.Abs(new ScalingExpr("(x-128)/2").Eval(130) - 1) < 1e-12, "scaling (x-128)/2");
Check(Math.Abs(new ScalingExpr("x*0.0078125+-1").Eval(256) - 1) < 1e-12, "scaling with +-");
Check(Math.Abs(new ScalingExpr("1.5e2*x").Eval(2) - 300) < 1e-9, "scaling with exponent");
try { new ScalingExpr("x; DROP"); Check(false, "scaling rejects junk"); } catch (FormatException) { Check(true, "scaling rejects junk"); }

// ---- Stock ROMs classify as stock ----
if (Part("roms")) foreach (var dir in new[] { wrxRoms, frsRoms })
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

    // Re-open the tune with no factory copy on hand: it reads as Unverified (not on the list) but, with its matching
    // definition and valid checksums, opens ready to edit — "stock" is then the file as opened.
    var doc2 = new TuneDocument("tuned.bin", tuned, def);
    Check(doc2.CanEdit && doc2.Status.Kind == RomKind.Unverified, "a reopened unmarked tune opens ready to edit, no expert mode");
    Check(doc2.IsUnlistedOriginal(tuned) && !doc2.IsUnlistedOriginal(rom), "a ROM that isn't on the factory list is protected from being saved over");
    Check(!doc.IsUnlistedOriginal(rom), "a listed factory ROM isn't treated as unlisted");
    var t2 = doc2.Table(table.Name)!;
    Check(doc2.Values(t2).SequenceEqual(doc.Values(table)), "the saved edits survive the round-trip");
    Check(!doc2.IsChanged(t2), "with no factory copy, changes count from the file as opened");

    // With this PC's copy of the factory ROM, the same file is recognised as a tune of it and compared to real stock.
    var stockDir = Path.Combine(Path.GetTempPath(), "rt-stock-" + Guid.NewGuid().ToString("N")[..8]);
    try
    {
        var store = new StockStore(stockDir);
        Check(store.Remember(rom) && !store.Remember(tuned), "the stock store keeps factory ROMs only (not a tune)");
        var doc3 = new TuneDocument("tuned.bin", tuned, def, store);
        Check(doc3.Status.Kind == RomKind.Tuned && doc3.CanEdit, $"a tune of a factory ROM on this PC is recognised as one ({doc3.Status.Kind})");
        var t3 = doc3.Table(table.Name)!;
        Check(doc3.IsChanged(t3) && doc3.ChangedTables().Contains(table.Name), "its edited table shows as changed from real stock");
        Check(doc3.StockValues(t3).SequenceEqual(doc3.StockValues(t3)) && doc3.StockValues(t3).SequenceEqual(new TuneDocument(romPath, rom, def).Values(t3)),
            "Back to stock / Show stock values use the factory ROM's values");
        Check(doc3.FactoryRom != null && doc3.FactoryRom.AsSpan().SequenceEqual(rom), "Save factory ROM gives back the exact factory file");
        doc3.RevertTable(t3);
        Check(!doc3.IsChanged(t3), "Back to stock puts the table back to the factory values");

        // A ROM that also differs in a protected area (code / boot) is not a tune of the factory ROM: stays Unverified.
        var layout0 = doc3.Status.Layout!;
        var area0 = layout0.Checksum.Area(rom);
        var (ps, pe) = layout0.DoNotTouch.First(r => r.End < area0.Start || r.Start > area0.End);
        var patched = (byte[])tuned.Clone();
        int pa = Math.Min(pe, ps + 0x200);
        patched[pa] ^= 0x01;
        layout0.Checksum.Fix(patched);
        Check(RomCheck.Classify(patched, store).Kind == RomKind.Unverified, "a ROM changed in a protected area isn't linked to the factory ROM");
    }
    finally { try { Directory.Delete(stockDir, true); } catch { } }

    doc2.SetValues(t2, TableTools.Nudge(t2, doc2.Values(t2), new CellRange(2, 2, 2, 2), -1), "second edit");
    var tuned2 = doc2.BuildTune();
    Check(RomCheck.Classify(tuned2).Kind == RomKind.Unverified && RayTuneBlock.Find(tuned2) == null, "a second save is still unmarked");
}

var wrxRom = Path.Combine(wrxRoms, "LF75300H.bin");
if (!Part("roms")) { }
else if (File.Exists(wrxRom) && Directory.Exists(wrxOwn)) RoundTrip(wrxRom, wrxOwn, "timing");
else Console.WriteLine("SKIP  WRX round trip (files not found)");

var frsRom = Path.Combine(frsRoms, "ZA1JD00C.bin");
if (!File.Exists(frsRom)) frsRom = Directory.Exists(frsRoms) ? Directory.GetFiles(frsRoms, "*ZA1JD00C*").FirstOrDefault() ?? "" : "";
if (!Part("roms")) { }
else if (File.Exists(frsRom) && Directory.Exists(frsEf)) RoundTrip(frsRom, frsEf, "fuel");
else Console.WriteLine("SKIP  FR-S round trip (files not found)");

// ---- H4 NA (FR-S / BRZ / 86) definitions: the RomRaider platform file the in-app updater downloads splits
// into per-cal defs that match a real BRZ ROM and open its tables. Exercises the whole def pipeline offline. ----
if (Part("roms"))
{
    string h4naRR = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "GitHub Source Files", "subaru-h4na-defs-0.1.5-beta", "definitions", "romraider", "H4NA_BRZ_SH72531_RomRaider.xml");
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
if (Part("roms"))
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
    var def = DefinitionResolver.Resolve(parsed, _ => null);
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
if (Part("rest"))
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
if (Part("rest"))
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
    Check(TableTools.Paste(t, new CellRange(0, 0, 1, 2), "12.5\r\n").SequenceEqual(new[] { 0, 1, 2, 3, 4, 5 }.Select(i => (i, 12.5))), "pasting one value fills the selection");
    Check(TableTools.Paste(t, new CellRange(0, 0, 0, 0), "[Selection3D]\n1\t2\n3\t4").SequenceEqual(new[] { (0, 1.0), (1, 2.0), (3, 3.0), (4, 4.0) }), "cells copied in RomRaider paste");
    try { TableTools.Paste(t, new CellRange(0, 0, 0, 0), "[Table3D]\n1\t2\n3\t4"); Check(false, "a whole RomRaider table is refused"); }
    catch (FormatException e) { Check(e.Message.Contains("Copy only the cells"), "a whole RomRaider table is refused, with what to do"); }
}

// ---- Interpolating across rows or down columns; logger definition install ----
if (Part("rest"))
{
    var d = new ResolvedDefinition { RomId = new RomId { XmlId = "I" }, Scalings = new() { ["d"] = new Scaling { Name = "d", ToExpr = "x", FromExpr = "x", StorageType = "uint8" } },
        Tables = new() { new TableDef { Name = "t", Type = "3D", Address = 0, Scaling = "d", SizeX = 3, SizeY = 3, Axes = new() { new TableDef { Name = "x", Type = "Static X Axis", StaticData = new() { "1", "2", "3" } }, new TableDef { Name = "y", Type = "Static Y Axis", StaticData = new() { "1", "2", "3" } } } } }, MissingIncludes = new() };
    var t = RomTable.Open(d, "t");
    var v = new double[] { 0, 9, 10, 0, 9, 20, 40, 9, 60 };
    var all = new CellRange(0, 0, 2, 2);
    var across = TableTools.InterpolateAcross(t, v, all, null).ToDictionary(x => x.Item1, x => x.Item2);
    Check(across[1] == 5 && across[4] == 10 && across[7] == 50 && across[3] == 0, "interpolate across works row by row");
    var down = TableTools.InterpolateDown(t, v, all, null).ToDictionary(x => x.Item1, x => x.Item2);
    Check(down[3] == 20 && down[5] == 35 && down[1] == 9, "interpolate down works column by column");

    var file = Path.Combine(Path.GetTempPath(), "raytuned-logger-" + Guid.NewGuid().ToString("N") + ".xml");
    File.WriteAllText(file, "old");
    try { DefinitionsDownloader.InstallLogger(System.Text.Encoding.UTF8.GetBytes("<html>not found</html>"), file); Check(false, "a bad logger download is refused"); }
    catch (Exception) { Check(File.ReadAllText(file) == "old", "a bad logger download is refused and the old file kept"); }
    File.Delete(file); File.Delete(file + ".new");

    // The pretend drive reads like a car: a pull with knock in it, and closed-loop cruising.
    var buf = new LiveBuffer(SubUdsDef.SimulatorDriveParams());
    Check(new[] { "rpm", "maf", "mafv", "boost", "targetBoost", "afr", "stft", "ltft", "dam", "fbkc", "flkc", "pedal", "coolant", "load", "targetTorque", "timing", "throttle", "wgdc", "clTarget", "rail", "railTarget", "injPw", "inCam", "inCamTarget", "exCam", "exCamTarget", "iat", "baro", "speed" }.All(r => buf.Channels.Has(r)), "simulated drive has every channel the tools use");
}

// ---- Updating definitions: whole platforms only, and nothing of the user's is touched ----
if (Part("rest"))
{
    var dir = Path.Combine(Path.GetTempPath(), "raytuned-install-" + Guid.NewGuid().ToString("N"));
    string live = Path.Combine(dir, "live");
    Directory.CreateDirectory(live);
    int Install(string platform, params string[] ids)
    {
        var staged = Path.Combine(dir, Guid.NewGuid().ToString("N"));
        var xml = "<roms>" + string.Concat(ids.Select(i => $"<rom><romid><xmlid>{i}</xmlid></romid></rom>")) + "</roms>";
        DefinitionsDownloader.SplitStreamAsync(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml)), staged).GetAwaiter().GetResult();
        return DefinitionsDownloader.InstallPlatform(staged, platform, live);
    }
    string Live() => string.Join(" ", Directory.GetFiles(live).Select(f => Path.GetFileName(f)!).Where(n => n != "installed.json").OrderBy(n => n, StringComparer.Ordinal));
    File.WriteAllText(Path.Combine(live, "MINE.xml"), "mine");
    File.WriteAllText(Path.Combine(live, "OLD.xml"), "from before there was a list");
    Check(Install("A", "BASE", "CAL1", "CAL2") == 3 && Install("B", "CAL3") == 1 && Live() == "BASE.xml CAL1.xml CAL2.xml CAL3.xml MINE.xml OLD.xml", "definitions install beside what's already there");
    Install("A", "BASE", "CAL1", "CAL9");
    Check(Live() == "BASE.xml CAL1.xml CAL3.xml CAL9.xml MINE.xml OLD.xml", "an update removes only what an earlier update put there and is gone upstream");
    Install("A", "BASE", "CAL9"); Install("B", "CAL1");
    Check(Live() == "BASE.xml CAL1.xml CAL9.xml MINE.xml OLD.xml", "a calibration that moves to another file is kept");
    try { Install("A"); Check(false, "an empty platform file is refused"); }
    catch (InvalidDataException) { Check(Live() == "BASE.xml CAL1.xml CAL9.xml MINE.xml OLD.xml", "an empty platform file is refused and the old definitions stay"); }
    Directory.Delete(dir, true);
}

// ---- Cables: J2534 status codes, faults, cut-off frames, and a wideband that goes quiet ----
if (Part("rest"))
{
    Check(J2534Status.OnRead(0x09, 0) == J2534Read.Nothing && J2534Status.OnRead(0x10, 0) == J2534Read.Nothing && J2534Status.OnRead(0, 0) == J2534Read.Nothing, "J2534: a quiet bus isn't an error (0x09 timeout, 0x10 empty)");
    Check(J2534Status.OnRead(0, 1) == J2534Read.Frame && J2534Status.OnRead(0x12, 1) == J2534Read.Frame && J2534Status.OnRead(0x09, 1) == J2534Read.Frame, "J2534: a frame that arrives with an overflow or timeout warning is used");
    Check(J2534Status.OnRead(0x08, 0) == J2534Read.Gone && J2534Status.OnRead(0x1A, 0) == J2534Read.Gone && J2534Status.OnRead(0x07, 0) == J2534Read.Fault && J2534Status.OnRead(0x11, 0) == J2534Read.Fault, "J2534: an unplugged cable ends reading, any other fault is tried again");
    Check(new[] { 0x7E8, 0x7AA, 0x7B8, 0x76B, 0x770, 0x775 }.All(CanIds.IsDiagnostic) && !new[] { 0x140, 0x360, 0x6FF, 0x800, 0x18DAF110 }.Any(CanIds.IsDiagnostic), "only the diagnostic part of the bus is kept");

    foreach (var (e, what) in new (Exception, string)[] { (new IOException("x"), "a USB fault"), (new TimeoutException(), "a stuck port"), (new InvalidOperationException("closed"), "a closed port"), (new UnauthorizedAccessException(), "a lost port"), (new OperationCanceledException(), "a port that vanished") })
    {
        var link = new CanLink(new BadCable(new SimulatedTransport(new SimulatedEcu())) { FailEvery = 1, Error = e });
        try { link.RequestAsync(0x7E0, 0x7E8, new byte[] { 0x3E, 0x00 }, 200).GetAwaiter().GetResult(); Check(false, $"{what} is reported as the cable"); }
        catch (Exception x) { Check(x is CableException && x.InnerException == e, $"{what} is reported as the cable"); }
    }
    {
        using var c = new CancellationTokenSource(); c.Cancel();
        var link = new CanLink(new BadCable(new SimulatedTransport(new SimulatedEcu())) { FailEvery = 1, Error = new OperationCanceledException() });
        try { link.RequestAsync(0x7E0, 0x7E8, new byte[] { 0x3E, 0x00 }, 200, c.Token).GetAwaiter().GetResult(); Check(false, "a cancel stays a cancel"); }
        catch (Exception x) { Check(x is OperationCanceledException, "a cancel stays a cancel"); }
    }
    foreach (var cut in new[] { new byte[] { 0x07, 0x62 }, new byte[] { 0x10 }, new byte[] { 0x10, 0x20 } })
    {
        var iso = new IsoTp(new OneFrame(new CanFrame(0x7E8, cut)));
        try { iso.ReceiveAsync(0x7E0, 0x7E8, 100).GetAwaiter().GetResult(); Check(false, "a cut-off frame is refused"); }
        catch (Exception x) { Check(x is IsoTpException && x.Message.Contains("Cut-off"), $"a cut-off frame is a clear error ({CanBytes.ToHex(cut)})"); }
    }

    // The key goes off (or the cable comes out) while logging, then it comes back: no blank rows, and logging carries on.
    {
        var cable = new BadCable(new SimulatedTransport(new SimulatedEcu()));
        var s = new EcuSession(cable);
        var info = s.ConnectAsync().GetAwaiter().GetResult();
        var engine = new LogEngine(s.Ecu, info, new[] { StandardParams.Get("rpm")!, StandardParams.Get("coolant")! });
        var rows = new List<LogSample>();
        using var stop = new CancellationTokenSource();
        var run = engine.RunAsync(r => { lock (rows) rows.Add(r); }, 5, ct: stop.Token);
        int Rows() { lock (rows) return rows.Count; }
        bool Reaches(int n) { for (int i = 0; i < 300 && Rows() < n; i++) Thread.Sleep(10); return Rows() >= n; }
        bool started = Reaches(5);
        cable.Unplugged = true;
        Thread.Sleep(250);
        int quiet = Rows();
        Thread.Sleep(500);
        Check(started && Rows() == quiet && rows.All(r => r.Values.Count > 0), "logging: a car that stops answering adds no blank rows");
        cable.Unplugged = false;
        Check(Reaches(quiet + 5), "logging: it carries on when the car answers again");
        stop.Cancel();
        run.GetAwaiter().GetResult();
    }

    var latch = new WidebandLatch();
    Check(!latch.At(50).Valid, "wideband: nothing before the first reading");
    latch.Set(WidebandReading.FromAfr(12.5), 1000);
    Check(latch.At(1900).Afr == 12.5 && !latch.At(2100).Valid, "wideband: a reading more than a second old isn't used");
    latch.Set(WidebandReading.FromAfr(11.8), 3000); latch.Set(WidebandReading.None, 3100);
    Check(latch.At(3200).Afr == 11.8 && !latch.At(4050).Valid, "wideband: error frames don't keep an old reading alive");
    latch.Set(WidebandReading.FromAfr(11.8), 5000); latch.Clear();
    Check(!latch.At(5001).Valid, "wideband: unplugging clears it at once");
}

// ---- ISO-TP framing round-trip ----
if (Part("rest"))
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
if (Part("rest"))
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
foreach (var (vin, name) in new[] { ("JF2SJGAC8EH412345", "2014 Subaru Forester"), ("4S4WMAAD5K3412345", "2019 Subaru Ascent"), ("JF2GPACC8DH212345", "2013 Subaru XV / Crosstrek"), ("4S3GTAA62J3712345", "2018 Subaru Impreza"), ("4S4BTGND5L3112345", "2020 Subaru Outback"), ("JF1XX1A60G9812345", "2016 Subaru") })
    Check(VehicleDetector.Detect(vin) is { Platform: Platform.OtherSubaru } v && v.Name == name, $"VIN {vin[..5]}… -> {name}");

// ---- Live data: parameter catalog, address book, polling engine, CSV logging ----
if (Part("logging"))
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
if (Part("logging"))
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
        var tunedId = SubUdsDef.ForEcu(defs, "A629A074FF", "LF75500G"); // a flashed (Cobb) ROM changes the last byte; the calibration says which it was
        Check(tunedId.Any(p => p.Name.Contains("Feedback Knock")), "SUBUDS matches a flashed/Cobb ROM ID by its calibration");

        // The owner's real Cobb-flashed 2020 WRX reports CD29B07087. Its calibration, LF9G002T, is CD29B07107 stock.
        var stockCd29 = SubUdsDef.ForEcu(defs, "CD29B07107");
        var cobbCd29 = SubUdsDef.ForEcu(defs, "CD29B07087", "LF9G002T");
        Check(cobbCd29.Any(p => p.Name.Contains("Feedback Knock")) && cobbCd29.Any(p => p.Name.Contains("Fine Learning Knock")),
            "SUBUDS matches the owner's Cobb ROM ID CD29B07087");
        // FBKC/FLKC default on, resolved by name — independent of the ecuparam id scheme.
        Check(cobbCd29.Where(p => p.Name.Contains("Feedback Knock") || p.Name.Contains("Fine Learning Knock")).All(p => p.DefaultOn)
              && cobbCd29.Any(p => p.DefaultOn),
            "FBKC/FLKC default on (name-based, not id-based)");
        var sFbkc = stockCd29.FirstOrDefault(p => p.Name.Contains("Feedback Knock"));
        var cFbkc = cobbCd29.FirstOrDefault(p => p.Name.Contains("Feedback Knock"));
        Check(sFbkc != null && cFbkc != null && (cFbkc.Source as ParamSource.SubUds)?.Address == (sFbkc.Source as ParamSource.SubUds)?.Address,
            "Cobb CD29B07087 resolves to the SAME FBKC RAM address as stock CD29B07107");

        // An ID sharing nothing with the def resolves to nothing (falls back to OBD/SSM rather than wrong RAM). LoggerMatchChecks has the rest.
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
        Check(ChannelMap.ForParams(brz).DamWord == "IAM" && !brz.Any(p => (p.Name + p.Unit).Contains("DAM")) && ChannelMap.ForParams(SubUdsDef.ForEcu(embedded, "CD29B07207")).DamWord == "DAM", "a real FR-S, BRZ or 86 is told about IAM, and a WRX about DAM");
        var rpm = brz.FirstOrDefault(p => p.Id == "subuds_P8"); // Engine Speed, expr "x", storagetype float
        Check(rpm != null && (rpm.Source as ParamSource.SubUds) is { Length: 4 }, "H4 NA Engine Speed is a 4-byte float param");
        // 3000.0f big-endian in RAM = 45 3B 80 00; expr "x" → 3000 rpm. Proves float reassembly + endianness.
        Check(rpm != null && Math.Abs(rpm.Decode(new byte[] { 0x45, 0x3B, 0x80, 0x00 }) - 3000) < 1e-3,
            "H4 NA float RAM decodes big-endian IEEE-754 (3000 rpm)");

        var wrx = SubUdsDef.ForEcu(embedded, "CD29B07207");
        Check(wrx.Any(p => p.Name.Contains("Feedback Knock")), "merged set still resolves WRX DIT params for a WRX ECU id");
        Check(SubUdsDef.ForEcu(embedded, "FFFFFFFFFF").Count == 0, "an unknown ECU id matches nothing in the merged set");
    }

    // The channels logged until the user picks: enough to tune from, on every car there's a logger definition for.
    {
        var all = SubUdsDef.LoadEmbedded();
        var ids = all.SelectMany(d => d.Addresses.Keys).Distinct().Where(k => k.Length == 10).ToList();
        (List<string> Fast, List<LogParam> Picked) Slots(List<LogParam> set)
        {
            var needs = set.Where(p => p.Source is ParamSource.SubUds).Select(p => { var u = (ParamSource.SubUds)p.Source; return new SubUds.Need(p.Id, u.Address, u.Length); }).ToList();
            var names = set.ToDictionary(p => p.Id, p => p.Name);
            return (SubUdsPeriodicPlan.Build(needs, k => FastSlotPriority.Weight(names[k])).FastKeys.ToList(), set);
        }
        var bad = new List<string>();
        int cams = 0, wrxs = 0;
        foreach (var id in ids)
        {
            var catalog = SubUdsDef.ForEcu(all, id);
            var has = ChannelMap.ForParams(catalog);
            var (fast, picked) = Slots(DefaultChannels.Pick(catalog));
            var gotMap = ChannelMap.ForParams(picked);
            // Whatever the car has of these is in the set, and it's the same channel the tables and checks will find.
            foreach (var r in DefaultChannels.Jobs.SelectMany(j => j.Roles))
                if (has.Col(r) >= 0 && (gotMap.Col(r) < 0 || picked[gotMap.Col(r)].Id != catalog[has.Col(r)].Id)) bad.Add($"{id}: {r}");
            foreach (var r in new[] { "rpm", "maf", "pedal", "throttle", "timing", "stft", "ltft", "afr", "dam", "fbkc", "coolant", "iat", "baro" })
                if (gotMap.Col(r) < 0 && has.Col(r) >= 0) bad.Add($"{id}: no {r}");
            if (gotMap.Col("inCam") >= 0 && gotMap.Col("inCamTarget") >= 0) cams++;
            if (picked.Count is < 8 or > 32) bad.Add($"{id}: {picked.Count} channels");
            // The turbo cars with the fast stream: the extra channels take no slot from what moves in a pull.
            if (gotMap.Col("clTarget") >= 0 && gotMap.Col("exCam") >= 0)
            {
                wrxs++;
                foreach (var r in new[] { "rpm", "maf", "boost", "timing", "fbkc" }) if (!fast.Contains(picked[gotMap.Col(r)].Id)) bad.Add($"{id}: {r} isn't fast");
            }
        }
        Check(ids.Count > 600 && bad.Count == 0, $"default channels: right on {ids.Count} ECUs{(bad.Count > 0 ? ", but " + string.Join("; ", bad.Take(6)) : "")}");
        Check(cams > 400 && wrxs > 250, $"default channels: intake cam and its target on {cams} ECUs; {wrxs} turbo ones keep their main channels in the fast slots");

        var wrx = Slots(DefaultChannels.Pick(SubUdsDef.ForEcu(all, "CD29B07207")));
        string[] tune = { "Engine Speed", "Mass Airflow", "MAF Sensor Voltage", "Accelerator Pedal", "Throttle Position", "Target Torque", "Manifold Relative Pressure", "Target Boost", "Wastegate Duty (Full Resolution)",
            "A/F Sensor Lambda", "Closed Loop Target (Lambda)", "Fuel Rail Pressure", "Target Fuel Rail Pressure", "Injector Pulse Width (Injector 1)", "Ignition Timing", "Knock Learning (DAM)", "Feedback Knock Correction", "Fine Learning Knock Correction",
            "Intake Cam Advance Bank 1", "Intake Cam Target", "Exhaust Cam Retard Bank 1", "Exhaust Cam Target", "Coolant Temperature", "Intake Air Temperature", "Barometric Pressure", "Vehicle Speed" };
        var missing = tune.Where(n => wrx.Picked.All(p => p.Name != n)).ToList();
        Check(missing.Count == 0, $"default channels: a 2020 WRX logs fuel, boost, timing, knock and cams with their targets ({wrx.Picked.Count} channels{(missing.Count > 0 ? ", missing " + string.Join(", ", missing) : "")})");
        Check(wrx.Fast.Contains(wrx.Picked.First(p => p.Name == "A/F Sensor Lambda").Id) && !wrx.Fast.Contains(wrx.Picked.First(p => p.Name == "Closed Loop Target (Lambda)").Id), "default channels: the A/F sensor is read fast, not its closed-loop goal");
        Check(ChannelMap.ForParams(wrx.Picked).Col("cmdAfr") == -1, "default channels: a WRX's closed-loop target still isn't taken for the commanded fuel");

        // A slow value beside a fast one rides along, but doesn't win the slot from something that matters more.
        var needs = new List<SubUds.Need> { new("a", 0x100, 1), new("slow1", 0x101, 1), new("slow2", 0x102, 1) };
        for (int i = 0; i < 5; i++) needs.Add(new SubUds.Need("b" + i, 0x200 + i * 0x100, 2));
        var shared = SubUdsPeriodicPlan.Build(needs, k => k == "a" ? 60 : k.StartsWith('b') ? 70 : 0);
        Check(Enumerable.Range(0, 5).All(i => shared.FastKeys.Contains("b" + i)) && !shared.FastKeys.Contains("a"), "fast plan: slow neighbours don't push a more important channel out");

        // Without a logger definition: a calculated channel brings what it's calculated from, and everything has a value.
        var plain = new EcuSession(new SimulatedTransport());
        var carInfo = plain.ConnectAsync().GetAwaiter().GetResult();
        var set = DefaultChannels.Pick(StandardParams.Available(carInfo.SupportedPids, carInfo.RomId, carInfo.CalId));
        var read = new LogEngine(plain.Ecu, carInfo, set).ReadOnceAsync().GetAwaiter().GetResult();
        var silent = set.Where(p => !read.ContainsKey(p.Id)).Select(p => p.Name).ToList();
        Check(set.Count >= 12 && silent.Count == 0, $"default channels: all {set.Count} standard OBD-II ones have a value{(silent.Count > 0 ? ", but not " + string.Join(", ", silent) : "")}");
        Check(!set.Any(p => p.Id is "speed" or "oil" or "rail"), "default channels: standard OBD-II stays short, because there every extra slows them all");
        plain.CloseAsync().GetAwaiter().GetResult();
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
    EthanolChecks.Run(Check);
    LoggerMatchChecks.Run(Check, new[] { frsRoms, wrxRoms, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "party pack") }.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.bin", SearchOption.AllDirectories))
        .Concat(master.Where(f => Path.GetFileName(f) is var n && (n.StartsWith("L") || n.StartsWith("AF") || n.StartsWith("AV")))));
}

// ---- Flash crypto: SSM4 block cipher and Feistel seed/key, against the bootloader's own vectors ----
if (Part("rest"))
{
    string Hex(byte[] b) => Convert.ToHexString(b);
    // SSM4: erased flash (FF FF FF FF) encrypts to 94 14 78 D7 (the one real captured data point).
    var ssm4 = new Ssm4Cipher();
    Check(Hex(ssm4.Encrypt(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF })) == "941478D7", "SSM4 encrypts FF FF FF FF to 94 14 78 D7");
    Check(ssm4.Encrypt(new byte[8]).Length == 8, "SSM4 encrypts in 4-byte quads");
    // Worked out with the steps in FastECU's source. 55 55 FF FF is where every ROM's code starts.
    Check(Hex(ssm4.Encrypt(new byte[] { 0, 0, 0, 0, 0x01, 0x23, 0x45, 0x67, 0x55, 0x55, 0xFF, 0xFF })) == "98A49DE74AD6E9C9F135FA11", "SSM4 gives what FastECU's source gives");
    Check(Hex(EngineProfile.HitachiTurbo.Algorithm(1).ComputeKey(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF })) == "DE446FC3", "the level 1 key is the one FastECU's source gives");

    // Feistel seed/key: seed 11223344 → 58CA0642 / A01E91C4 / 9E8313AC at levels 1 / 3 / 5.
    var seed = new byte[] { 0x11, 0x22, 0x33, 0x44 };
    var prof = EngineProfile.HitachiTurbo;
    Check(Hex(prof.Algorithm(1).ComputeKey(seed)) == "58CA0642", "Feistel level 1 key matches the test vector");
    Check(Hex(prof.Algorithm(3).ComputeKey(seed)) == "A01E91C4", "Feistel level 3 key matches the test vector");
    Check(Hex(prof.Algorithm(5).ComputeKey(seed)) == "9E8313AC", "Feistel level 5 key matches the test vector");
    Check(EngineProfile.ForCalId("LF75300H") == prof && EngineProfile.ForCalId("ZZ99") == null, "engine profile selected by cal ID prefix");
}

// ---- Flashing: safety gates and an end-to-end write over the simulated bootloader ----
if (Part("flash") || Part("flash2"))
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

        var expected = new Ssm4Cipher().Encrypt(stock[0x6000..]);
        var backup = new RomBackup(stock, null);
        string? Reason(Func<Task> act) { try { act().GetAwaiter().GetResult(); return null; } catch (FlashException e) { return e.Message; } }
        if (Part("flash"))
        {
        // End to end: flash the stock ROM back onto a matching ECU, check the exact encrypted bytes landed.
        var ecu = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        var session = new EcuSession(new SimulatedTransport(ecu));
        session.ConnectAsync().GetAwaiter().GetResult();
        int written = EcuFlasher.FlashAsync(session, stock, backup, 13.0).GetAwaiter().GetResult();
        Check(written == RomLayout.Wrx2Mb.CodeLength, $"flash wrote the whole 2 MB code region (0x{written:X})");
        Check(ecu.WrittenCode().AsSpan().SequenceEqual(expected), "ECU received the SSM4-encrypted code region, byte-for-byte");
        session.CloseAsync().GetAwaiter().GetResult();


        // A cable that hiccups while the ECU is being written: each step is tried again, and every byte still lands.
        {
            var hEcu = new SimulatedEcu(() => stock) { EngineRpm = 0 };
            var cable = new BadCable(new SimulatedTransport(hEcu));
            var hs = new EcuSession(cable);
            hs.ConnectAsync().GetAwaiter().GetResult();
            var why = Reason(() => EcuFlasher.FlashAsync(hs, stock, null, 13.0, null, p => cable.FailEvery = p is > 0 and < 1 ? 40_009 : 0));
            Check(why == null && cable.Faults >= 5 && hEcu.WrittenCode().AsSpan().SequenceEqual(expected), $"flash carries on after {cable.Faults} cable faults, byte-for-byte {why}");
            cable.Faults = 0;
            why = Reason(() => EcuFlasher.FlashAsync(hs, stock, null, 13.0, null, p => cable.Unplugged = p > 0.5));
            Check(why?.Contains("Stopping rather than risk") == true && why.Contains("cable stopped responding"), $"flash with the cable pulled out stops and says so ({why})");
        }

        // An erase takes a while, and the ECU says "busy" (7F 31 78) until it's done. FastECU waits through any number of
        // those and through silence between them; so does the Android app. Giving up here would leave the ECU erased.
        foreach (var (busy, gapMs, what) in new[] { (60, 0, "60 busy answers"), (3, 5_200, "5.2 quiet seconds after a busy answer"), (1, 12_000, "12 quiet seconds after a busy answer") })
        {
            var bEcu = new SimulatedEcu(() => stock) { EngineRpm = 0 };
            var bs = new EcuSession(new BusyRoutines(new SimulatedTransport(bEcu), busy, gapMs));
            bs.ConnectAsync().GetAwaiter().GetResult();
            string? why; try { why = Reason(() => EcuFlasher.FlashAsync(bs, stock, null, 13.0)); } catch (IsoTpException e) { why = "(not a write error) " + e.Message; }
            Check(why == null && bEcu.WrittenCode().AsSpan().SequenceEqual(expected), $"slow erase: {what}, then the whole write {why}");
            bs.CloseAsync().GetAwaiter().GetResult();
        }

        // The app no longer makes a backup — a tuner supplies the user's file — so a flash with NO backup works.
        var nb = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        var nbSession = new EcuSession(new SimulatedTransport(nb));
        nbSession.ConnectAsync().GetAwaiter().GetResult();
        Check(Reason(() => EcuFlasher.FlashAsync(nbSession, stock, null, 13.0)) == null && nb.WrittenCode().Length == RomLayout.Wrx2Mb.CodeLength,
            "flash works with no backup supplied (tuner workflow)");

        // Another calibration's ROM (same silicon, valid checksums) must be refused unless it's explicitly allowed.
        var otherPath = Directory.GetFiles(wrxRoms, "*.bin").FirstOrDefault(f => new FileInfo(f).Length == 0x200000 && RomLayout.Wrx2Mb.CalId(File.ReadAllBytes(f)) is string c && c != nb.CalId && RomLayout.Wrx2Mb.Checksum.IsValid(File.ReadAllBytes(f)));
        if (otherPath != null)
        {
            var other = File.ReadAllBytes(otherPath);
            var gate = new SimulatedEcu(() => stock) { EngineRpm = 0 };
            var gateSession = new EcuSession(new SimulatedTransport(gate));
            gateSession.ConnectAsync().GetAwaiter().GetResult();
            Check(Reason(() => EcuFlasher.FlashAsync(gateSession, other, null, 13.0))?.Contains("connected ECU is") == true && gate.WrittenCode().Length == 0,
                "flash refused, nothing written: the file is another calibration's");
            Check(Reason(() => EcuFlasher.RestoreAsync(gateSession, new RomBackup(other, null), 13.0))?.Contains("connected ECU is") == true, "restore refused for another calibration's backup");
            Check(Reason(() => EcuFlasher.FlashAsync(gateSession, other, null, 13.0, allowDifferentCalId: true)) == null, "a different calibration can be written when explicitly allowed");
            gateSession.CloseAsync().GetAwaiter().GetResult();
        }
        nbSession.CloseAsync().GetAwaiter().GetResult();

        // Restore: writing a saved backup back to the ECU (recovery) sends that backup's code region.
        var rEcu = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        var rSession = new EcuSession(new SimulatedTransport(rEcu));
        rSession.ConnectAsync().GetAwaiter().GetResult();
        int restored = EcuFlasher.RestoreAsync(rSession, new RomBackup(stock, null), 13.0).GetAwaiter().GetResult();
        Check(restored == RomLayout.Wrx2Mb.CodeLength && rEcu.WrittenCode().AsSpan().SequenceEqual(expected), "restore writes the backup's code region back to the ECU");
        Check(Reason(() => EcuFlasher.RestoreAsync(rSession, new RomBackup(stock, 0x100000), 13.0))?.Contains("incomplete") == true, "restore refused for an incomplete backup");
        rSession.CloseAsync().GetAwaiter().GetResult();

        }
        if (Part("flash2"))
        {
        // FastECU read path: extended session + SecurityAccess unlock + UDS 0x23 reads the whole 2 MB ROM.
        var rdEcu = new SimulatedEcu(() => stock) { EngineRpm = 0 };
        var rdSession = new EcuSession(new SimulatedTransport(rdEcu));
        rdSession.ConnectAsync().GetAwaiter().GetResult();
        var oneBlock = UdsFlash.ReadMemoryByAddressAsync(rdSession.Ecu, 0x6000, 0x400).GetAwaiter().GetResult();
        Check(oneBlock.Length == 0x400 && oneBlock.AsSpan().SequenceEqual(stock.AsSpan(0x6000, 0x400)), "UDS 0x23 reads a 1024-byte block at the right address");
        var udsRom = RomReader.ReadViaUdsAsync(rdSession.Ecu, EngineProfile.HitachiTurbo, 0x200000).GetAwaiter().GetResult();
        Check(udsRom.AsSpan().SequenceEqual(stock), "FastECU UDS read (10 03 + unlock + 0x23) returns the full 2 MB ROM");
        int reqBefore = rdEcu.ReadMemoryRequests;
        var udsBackup = RomReader.BackupViaUdsAsync(rdSession.Ecu, EngineProfile.HitachiTurbo, 0x200000).GetAwaiter().GetResult();
        int onePass = (0x200000 + 0x0FF0 - 1) / 0x0FF0;
        int reqs = rdEcu.ReadMemoryRequests - reqBefore;
        Check(udsBackup.Rom.AsSpan().SequenceEqual(stock) && udsBackup.StoppedAt == null && reqs == onePass,
            $"fast ROM read: one pass of 4,080-byte blocks ({reqs} requests, not 2 × 2,048), vouched for by the ROM's own checksum");
        Check(RomReader.SelfVerifies(stock), "fast ROM read: a stock 2 MB WRX image self-verifies (Sum16 + markers)");

        // A link that can't carry a 4 KB burst: the read steps down and still returns the whole ROM.
        rdEcu.MaxReadLength = 0x400;
        var notes = new List<string>();
        var stepped = RomReader.ReadViaUdsAsync(rdSession.Ecu, EngineProfile.HitachiTurbo, 0x200000, onNote: notes.Add).GetAwaiter().GetResult();
        Check(stepped.AsSpan().SequenceEqual(stock) && notes.Any(n => n.Contains("1024-byte")),
            "fast ROM read: steps down 4,080 → 1,024 when the big block is refused, and still reads it all");
        rdEcu.MaxReadLength = 0x80;
        notes.Clear();
        var stepped2 = RomReader.ReadViaUdsAsync(rdSession.Ecu, EngineProfile.HitachiTurbo, 0x10000, onNote: notes.Add).GetAwaiter().GetResult();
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
        var ufBackup = RomReader.BackupViaUdsAsync(ufSession.Ecu, EngineProfile.HitachiTurbo, 0x200000).GetAwaiter().GetResult();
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
            try { RomReader.ReadViaUdsAsync(cxSession.Ecu, EngineProfile.HitachiTurbo, 0x200000, onProgress: p => { if (p > 0.1) cx.Cancel(); }, ct: cx.Token).GetAwaiter().GetResult(); }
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
        Check(blWritten == RomLayout.Wrx2Mb.CodeLength && blEcu.SecurityAccessSeen == 0 && blEcu.WrittenCode().AsSpan().SequenceEqual(expected)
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
        Check(carWritten == RomLayout.Wrx2Mb.CodeLength && car.WrittenCode().AsSpan().SequenceEqual(expected) && carNotes.Any(n => n.Contains("in-car way")),
            "in-car entry: bench 10 43 refused → quiet → key → 10 02 → the whole code region written");
        Check(SameFrames(car.Broadcasts, quiet.Concat(awake)),
            "in-car entry: FastECU's exact 9 quiet frames before, and 3 wake frames after the write");
        carSession.CloseAsync().GetAwaiter().GetResult();

        var deaf = new SimulatedEcu(() => stock) { EngineRpm = 0, InCar = true, IgnoresFunctionalSession = true };
        var deafSession = new EcuSession(new SimulatedTransport(deaf));
        deafSession.ConnectAsync().GetAwaiter().GetResult();
        var deafNotes = new List<string>();
        int deafWritten = EcuFlasher.FlashAsync(deafSession, stock, null, 13.0, deafNotes.Add).GetAwaiter().GetResult();
        Check(deafWritten == RomLayout.Wrx2Mb.CodeLength && deaf.WrittenCode().AsSpan().SequenceEqual(expected) && deafNotes.Any(n => n.Contains("(10 03) directly")),
            "in-car entry: an ECU that ignored the broadcast 10 03 gets 7E0 10 03 directly, then writes");
        deafSession.CloseAsync().GetAwaiter().GetResult();

        // Same car, but it refuses the early seed request (7F 27 22) instead of ignoring it. The Android app handles both.
        var picky = new SimulatedEcu(() => stock) { EngineRpm = 0, InCar = true, IgnoresFunctionalSession = true, RefusesEarlySeed = true };
        var pickySession = new EcuSession(new SimulatedTransport(picky));
        pickySession.ConnectAsync().GetAwaiter().GetResult();
        Check(Reason(() => EcuFlasher.FlashAsync(pickySession, stock, null, 13.0)) == null && picky.WrittenCode().AsSpan().SequenceEqual(expected),
            "in-car entry: a refused seed request also leads to 7E0 10 03, then the write");
        pickySession.CloseAsync().GetAwaiter().GetResult();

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

        }
        if (Part("flash"))
        {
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
        Check(Reason(() => EcuFlasher.FlashAsync(wmSession, stock, null, 13.0, allowDifferentCalId: true))?.Contains("different kind of ECU") == true && wmEcu.WrittenCode().Length == 0,
            "wrong-model guard: a 2 MB ROM on a 2.5 MB ECU is refused, nothing written");
        Check(Reason(() => SubaruFlasher.WriteRomCodeAsync(wmSession, RomLayout.Wrx2Mb, stock[0x6000..], new Ssm4Cipher(), EngineProfile.HitachiTurbo, 1))?.Contains("wrong ROM") == true && wmEcu.WrittenCode().Length == 0,
            "wrong-model guard: and the ECU itself turns the size down if its calibration isn't known");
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
        Check(image != null && image.Layout == RomLayout.Wrx2_5Mb && image.CalId == "LF9G002T", "PrepareImage recognises a 2.5 MB ROM and its cal ID");

        var ecu = new SimulatedEcu(() => rom) { EngineRpm = 0 };
        var session = new EcuSession(new SimulatedTransport(ecu));
        session.ConnectAsync().GetAwaiter().GetResult();
        int written = EcuFlasher.FlashAsync(session, rom, null, 13.0).GetAwaiter().GetResult();
        Check(written == RomLayout.Wrx2_5Mb.CodeLength, $"flash wrote the whole 2.5 MB code region (0x{written:X})");
        Check(ecu.WrittenCode().AsSpan().SequenceEqual(new Ssm4Cipher().Encrypt(rom[0x6000..])), "2.5 MB ECU received the SSM4-encrypted code region, byte-for-byte");
        session.CloseAsync().GetAwaiter().GetResult();
    }
}

// ---- WRX calibration families: which ECU each is, and a whole read and write on the ones added last ----
byte[] FakeWrx(string calId, int size, int at)
{
    var rom = new byte[size];
    Array.Fill(rom, (byte)0xFF);
    Bytes.Put16(rom, 0x6000, 0x5555);
    Bytes.Put16(rom, 0x6010, 0xABCD); Bytes.Put16(rom, 0x006C, 0xABCD);
    Bytes.Put16(rom, size - 0x0E, 0xAAAA);
    Bytes.Put16(rom, size - 0x20, 0x5AA5); Bytes.Put16(rom, size - 0x1E, 0x5AA5);
    System.Text.Encoding.ASCII.GetBytes(calId).CopyTo(rom, at);
    RomLayout.For(rom)!.Checksum.Fix(rom);
    return rom;
}
if (Part("flash2"))
{
    string? Why(Func<Task> act) { try { act().GetAwaiter().GetResult(); return null; } catch (Exception e) when (e is FlashException or RomReadException) { return e.Message; } }
    EcuSession Open(SimulatedEcu e) { var s = new EcuSession(new SimulatedTransport(e)); s.ConnectAsync().GetAwaiter().GetResult(); return s; }

    foreach (var (cal, size, at, late) in new[] { ("LV9N101C", 0x200000, 0x2AA20, false), ("LF9C001P", 0x200000, 0x38035, false), ("LF9D010h", 0x280000, 0x39CF5, true), ("LF9J001E", 0x280000, 0x3B807, true), ("LF9K000D", 0x280000, 0x3B807, true) })
    {
        var rom = FakeWrx(cal, size, at);
        var ecu = new SimulatedEcu(() => rom) { EngineRpm = 0, NoSsm = late };
        var s = Open(ecu);
        Check(s.Info?.CalId == cal && WritePreflight.PrepareImage(rom)?.CalId == cal, $"{cal}: the car and the file report the same calibration");
        var back = s.BackupRomAsync().GetAwaiter().GetResult();
        Check(back.StoppedAt == null && back.Rom.AsSpan().SequenceEqual(rom), $"{cal}: the backup is the whole {size / 1024.0 / 1024:0.0} MB ROM");
        var why = Why(() => EcuFlasher.FlashAsync(s, rom, back, 13.0));
        Check(why == null && ecu.WrittenCode().AsSpan().SequenceEqual(new Ssm4Cipher().Encrypt(rom[0x6000..])), $"{cal}: written byte for byte{(why == null ? "" : " — " + why)}");
        s.CloseAsync().GetAwaiter().GetResult();
    }

    var r19 = FakeWrx("LF9D010h", 0x280000, 0x39CF5);

    var badKey = new SimulatedEcu(() => r19) { EngineRpm = 0, NoSsm = true, RejectKey = true };
    var s1 = Open(badKey);
    var refused = Why(() => EcuFlasher.FlashAsync(s1, r19, null, 13.0));
    Check(refused?.Contains("couldn't confirm the ECU's type") == true && refused.Contains("Nothing was changed") && badKey.WrittenCode().Length == 0, "type check: an ECU that rejects the key is never written");

    var otherChip = (byte[])r19.Clone(); Bytes.Put16(otherChip, 0x6000, 0x1234);
    foreach (var noSsm in new[] { false, true })
    {
        var wrong = new SimulatedEcu(() => otherChip) { EngineRpm = 0, NoSsm = noSsm };
        var s2 = Open(wrong);
        Check(Why(() => EcuFlasher.FlashAsync(s2, r19, null, 13.0))?.Contains("different signature") == true && wrong.WrittenCode().Length == 0, $"type check: another ECU type is never written ({(noSsm ? "UDS" : "SSM")} read)");
    }

    var stuck = new SimulatedEcu(() => r19) { EngineRpm = 0, NoSsm = true };
    var s3 = Open(stuck);
    stuck.SetInKernel(true);   // the write was cut off; Write again on the same connection
    Check(Why(() => EcuFlasher.FlashAsync(s3, r19, null, 13.0)) == null && stuck.WrittenCode().Length == RomLayout.Wrx2_5Mb.CodeLength && stuck.SecurityAccessSeen == 0, "type check: an ECU waiting in its kernel can still be written again");

    Check(EcuFlasher.IsDifferentCalId("LF9C000b", "LF9C000B") && !EcuFlasher.IsDifferentCalId("LF9D010h", "LF9D010h "), "calibrations that differ only in a capital letter are different");
    Check(WritePreflight.PrepareImage(FakeWrx("LF9D010h", 0x200000, 0x39CF5)) == null, "the first 2 MB of a 2.5 MB ROM isn't a file to write");
}
if (Part("roms"))
{
    var dir = DefinitionsDownloader.DefaultTargetDir;
    var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "L*.xml") : Array.Empty<string>();
    if (files.Length == 0) Console.WriteLine("SKIP  WRX calibrations in the definitions (none downloaded)");
    else
    {
        var bad = new List<string>(); int wrx = 0;
        foreach (var f in files)
        {
            var head = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(f), "<romid>.*?</romid>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
            string T(string n) => System.Text.RegularExpressions.Regex.Match(head, $"<{n}>([^<]*)</{n}>").Groups[1].Value.Trim();
            if (T("model") is not ("WRX" or "WRX S4") || T("memmodel") is not ("SH72543" or "SH72544") || T("internalidstring") is not { Length: 8 } id) continue;
            wrx++;
            int size = T("filesize") == "2560kb" ? 0x280000 : 0x200000;
            var rom = new byte[size];
            System.Text.Encoding.ASCII.GetBytes(id).CopyTo(rom, Convert.ToInt32(T("internalidaddress"), 16));
            if (RomLayout.For(rom)!.CalId(rom) != id || EngineProfile.ForCalId(id) == null || CalFamily.For(id)?.Layout.Size != size) bad.Add(id);
        }
        Check(wrx > 80 && bad.Count == 0, $"every WRX calibration with a definition is found in its ROM, has a key and the right ROM size ({wrx - bad.Count} of {wrx}){(bad.Count > 0 ? ": " + string.Join(", ", bad) : "")}");
    }

    string rom19 = Path.Combine(root, "2019WRX.bin");
    if (File.Exists(rom19)) Check(RomLayout.Wrx2Mb.CalId(File.ReadAllBytes(rom19)) == "LF9D010h", "the real 2019 WRX ROM's calibration is read with its small letter");
    else Console.WriteLine("SKIP  2019 WRX ROM not found");

    static Definition Named(string id, string table, params string[] includes) => new() { RomId = new RomId { XmlId = id }, Includes = includes.ToList(), Scalings = new(), Tables = new() { new TableDef { Name = table, Address = 0x7000 } } };
    var twins = new[] { Named("LF9C000b", "small"), Named("LF9C000B", "capital"), Named("LF9C001X", "own", "LF9C000B") };
    var got = DefinitionResolver.Resolve(twins[2], id => twins.FirstOrDefault(d => d.RomId.XmlId == id));
    Check(got.Tables.Any(t => t.Name == "capital") && got.Tables.All(t => t.Name != "small") && got.MissingIncludes.Count == 0, "a definition based on LF9C000B doesn't pick up LF9C000b's tables");
}

// ---- TuningEssentials: pick the headline WRX maps to auto-star ----
if (Part("roms"))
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

    var starters = TuningEssentials.Starters(defs, 2);
    Check(starters.SequenceEqual(new[] { "MAF Sensor Scaling", "Base Timing (EGR Off, TGV Open)" }), "starters follow the tuning order: airflow before timing");
    Check(!TuningEssentials.Starters(defs.Append(new() { Name = "A/C Cut Pedal Threshold", Level = 1 }), 20).Any(n => n.StartsWith("A/C") || n.StartsWith("(P")), "starters aren't padded with whatever comes first in the alphabet");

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
if (Part("rest"))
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
    // A silent ECU is an error, never "no codes".
    var stuck = new SimulatedEcu(); stuck.SetInKernel(true);
    var silent = new EcuSession(new SimulatedTransport(stuck)); silent.OpenForRecoveryAsync().GetAwaiter().GetResult();
    bool threw = false;
    try { TroubleCodes.ScanAsync(silent.Ecu).GetAwaiter().GetResult(); } catch (IsoTpException) { threw = true; }
    Check(threw, "codes: an ECU that doesn't answer is reported, not shown as no codes");
    dtcSim.CloseAsync().GetAwaiter().GetResult();
}

// ---- Log viewer: nearest-row scrub lookup + channel range ----
if (Part("rest"))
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

// ---- map switching, launch control, rolling launch and boost by gear, on the owner's real LF9G002T ROM ----
string[] shares = { "others", "others2", "others3", "others4" };
if (Part("maps") || shares.Any(Part))
{
    string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "ROM_LF9G002T_2026-11-28_14-29-44.bin");
    string folder = Path.Combine(root, "wrx-2015-2021", "subaru-dit-defs", "definitions", "ecuflash", "Imperial");
    var lib = new DefinitionLibrary();
    if (Directory.Exists(folder)) { lib.Folders.Add(folder); lib.Refresh(); }
    var others = new[] { wrxRoms, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "party pack") }.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.bin", SearchOption.AllDirectories)).Concat(added).ToList();
    if (!File.Exists(file)) Console.WriteLine($"SKIP  {file} not found");
    else if (File.ReadAllBytes(file) is var rom && lib.MatchesFor(rom).FirstOrDefault() is { } match) { if (Part("maps")) { MapSwitchChecks.Run(Check, rom, lib.Resolve(match)); LaunchChecks.Run(Check, rom, lib.Resolve(match)); RollingChecks.Run(Check, rom, lib.Resolve(match)); FlexChecks.Run(Check, rom, lib.Resolve(match)); PhoneRpmChecks.Run(Check, rom, lib.Resolve(match)); GearChecks.Run(Check, rom, lib.Resolve(match)); GearChecks.Others(Check, lib, others); } for (int n = 0; n < shares.Length; n++) if (Part(shares[n])) OtherRomChecks.Run(Check, lib, others.Prepend(file), n, shares.Length); }
    else Console.WriteLine($"SKIP  no LF9G002T definition in {folder}");
}

// ---- the DAM warning light, pops and bangs, and the maps for a CVT, on every WRX ROM here ----
if (Part("light") || Part("pops") || Part("cvt"))
{
    string folder = Path.Combine(root, "wrx-2015-2021", "subaru-dit-defs", "definitions", "ecuflash", "Imperial");
    string mine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "ROM_LF9G002T_2026-11-28_14-29-44.bin");
    var lib = new DefinitionLibrary();
    if (Directory.Exists(folder)) { lib.Folders.Add(folder); lib.Refresh(); }
    var files = new[] { wrxRoms, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "party pack") }.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.bin", SearchOption.AllDirectories)).Concat(added).ToList();
    if (File.Exists(mine)) files.Insert(0, mine);
    if (Part("light")) DamLightChecks.Run(Check, lib, files);
    if (Part("pops")) PopsChecks.Run(Check, lib, files);
    if (Part("cvt")) CvtMapChecks.Run(Check, lib, files);
}

// ---- the features for the US BRZ, FR-S and 86, on every ROM of them here ----
if (Part("na")) BrzFeatureChecks.Run(Check, frsRoms);

// ---- 2.5 MB tune editing (2019–2021 WRX): the owner's real LF9G002T ROM through the full editor ----
if (Part("roms"))
{
    string rom25Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "ROM_LF9G002T_2026-11-28_14-29-44.bin");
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

            // Compare against the factory ROM, then copy the one difference back.
            var factory = new TuneDocument(rom25Path, rom, def);
            var diffs = RomCompare.Differences(doc, factory);
            Check(diffs.Count >= 1 && diffs.Any(d => d.Name == table.Name && d.CellsDifferent == 4 && d.CanCopy), "compare: finds the edited table and counts its cells");
            Check(RomCompare.Differences(factory, new TuneDocument(rom25Path, rom, def)).Count == 0, "compare: identical ROMs have no differences");
            foreach (var d in diffs) RomCompare.CopyInto(doc, factory, d.Name);
            Check(RomCompare.Differences(doc, factory).Count == 0 && doc.Work.SequenceEqual(factory.Work), "compare: copying the other ROM's table makes them match");
            Check(doc.Undo() != null && RomCompare.Differences(doc, factory).Count > 0, "compare: a copy can be undone");

            // Auto-tune recognises this ROM's real tables, and the save check catches a MAF curve that stops rising.
            var kinds = def.Tables.Where(t => !doc.IsSwitch(t)).Select(t => doc.Table(t.Name)).OfType<RomTable>().Where(t => AutoTune.KindOf(t) != AutoTuneKind.None).Select(t => t.Name).ToList();
            Check(kinds.Count(n => n.StartsWith("Primary Ignition")) == 4 && kinds.Count(n => n == "MAF Sensor Scaling") == 1 && kinds.Count == 5, $"auto-tune: exactly the MAF curve and four ignition maps ({kinds.Count})");
            var mafT = factory.Table("MAF Sensor Scaling")!;
            Check(TuneChecks.Run(factory).Count == 0, "save check: the factory MAF curve is fine");
            factory.SetValues(mafT, new[] { (30, factory.Values(mafT)[28]) }, "break it");
            Check(TuneChecks.Run(factory).Count == 1, "save check: warns when the MAF curve stops rising");
            factory.Undo();

            HistoryChecks.Changes(Check, rom, def, def.Tables.First(t => t.Name.StartsWith("Primary Ignition")).Name);

            // A torque table changed without its Monitor copy can cut power; changed in both, it's fine.
            var main = factory.Table("Requested Torque (Drive Mode 1, Default)")!;
            var copy = factory.Table("Requested Torque (Drive Mode 1, Default, Monitor)")!;
            Check(TuneChecks.UnmatchedMonitors(factory).Count == 0, "save check: the factory torque tables match their Monitor copies");
            var less = factory.Values(main)[100] - 10;
            factory.SetValues(main, new[] { (100, less) }, "less torque");
            var warned = TuneChecks.Run(factory);
            Check(warned.Count == 1 && warned[0].StartsWith("Requested Torque (Drive Mode 1, Default): no longer the same as its Monitor copy"), "save check: warns when a torque table no longer matches its Monitor copy");
            factory.SetValues(copy, new[] { (100, less) }, "and the copy");
            Check(TuneChecks.Run(factory).Count == 0, "save check: quiet again once the Monitor copy has the same change");

            // Fuel, timing, rev limit and boost, on the real tables. Small changes, and changes at light load, stay quiet.
            void Try(string name, Func<double, double> change, Func<int, int, RomTable, bool> where, Action<List<string>> look, params (string Name, Func<double, double> Change)[] also)
            {
                var d = new TuneDocument(rom25Path, rom, def);
                foreach (var (n, how) in also.Prepend((name, change)))
                {
                    var t = d.Table(n)!;
                    var v = d.Values(t);
                    d.SetValues(t, Enumerable.Range(0, t.Cells).Where(i => n != name || where(i / t.Cols, i % t.Cols, t)).Select(i => (i, Math.Clamp(how(v[i]), t.Codec.Scaling.Min ?? -1e9, t.Codec.Scaling.Max ?? 1e9))).ToList(), "test");
                }
                look(TuneChecks.Run(d));
            }
            const string olf = "Primary Open Loop Fueling (TGV Open, AVCS Active)", ign = "Primary Ignition (TGV Open, AVCS Active)";
            Try(olf, v => v + 0.8, (_, c, t) => c >= t.Cols - 4, w => Check(w.Count == 1 && w[0].StartsWith(olf) && w[0].Contains("leaner than before under load") && w[0].Contains("RPM") && w[0].Contains("g/rev"), $"save check: lean fuel under load is named: {w.FirstOrDefault()}"));
            Try(olf, v => Math.Min(14.7, v + 0.15), (_, _, _) => true, w => Check(w.Count == 0, "save check: a small fuel change is quiet"));
            Try(olf, v => Math.Min(14.7, v + 0.8), (_, c, _) => c < 3, w => Check(w.Count == 0, "save check: leaner at light load is quiet"));
            Try(ign, v => v + 5, (r, c, t) => c == t.Cols - 1 && r > 5, w => Check(w.Count == 1 && w[0].Contains("5.0° more timing"), $"save check: a lot of added timing is named: {w.FirstOrDefault()}"));
            Try(ign, v => v + 2, (_, _, _) => true, w => Check(w.Count == 0, "save check: two degrees is quiet"));
            Try(ign, v => v - 4, (_, _, _) => true, w => Check(w.Count == 0, "save check: less timing is quiet"));
            Func<double, double> to7100 = v => v + 400;
            Try("Rev Limit RPM", to7100, (_, _, _) => true, w => Check(w.Count == 2 && w[0].Contains("raised from 6,700 to 7,100 rpm") && w[1].Contains("no longer agree"), $"save check: a raised rev limit, and the tables left behind: {string.Join(" / ", w)}"));
            Try("Rev Limit RPM", to7100, (_, _, _) => true, w => Check(w.Count == 1 && w[0].Contains("raised from"), "save check: moved together, only the raise is named"),
                ("Rev Limit Full Cut RPM", to7100), ("Rev Limit Stage 1 RPM", to7100), ("Rev Limit Stage 2 RPM (Stage 1 Hold)", to7100), ("Rev Limit Reset RPM", to7100), ("Rev Limit Full Cut Reset RPM", to7100));
            Try("Rev Limit Reset RPM", v => 6900, (_, _, _) => true, w => Check(w.Count == 1 && w[0].Contains("is above Rev Limit RPM"), "save check: fuel coming back above the limit is named"));
            Try("Target Boost", v => v + 8, (r, c, t) => c > 8 && r > 4, w => Check(w.Count == 1 && w[0].Contains("can't read more than 22.4 psi"), $"save check: boost past what the ECU can read: {w.FirstOrDefault()}"));
            Try("Target Boost", v => v + 5, (r, c, t) => c > 8 && r > 4, w => Check(w.Count == 1 && w[0].Contains("above the overboost cut"), $"save check: boost past the overboost cut: {w.FirstOrDefault()}"));
            Try("Target Boost", v => v + 2, (r, c, t) => c > 8 && r > 4, w => Check(w.Count == 0, "save check: two psi more is quiet"));
            Try("Overboost Limit", v => 21, (_, _, _) => true, w => Check(w.Count == 1 && w[0].Contains("can never act"), "save check: an overboost limit the ECU can't reach is named"));
            // Written over a car whose own ROM already had the change: nothing new to say.
            var same = new TuneDocument(rom25Path, rom, def);
            same.SetValues(same.Table("Rev Limit RPM")!, new[] { (0, 7100.0) }, "raise");
            Check(TuneChecks.Run(same).Count > 0 && TuneChecks.Run(same, same.Work).Count == 0, "save check: can compare with the car's own backup instead of the factory ROM");
        }
    }
}

// ---- Cell tracking (map tracing): axis classification, nearest cell, live-value mapping ----
if (Part("rest"))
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
if (Part("rest"))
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
if (Part("rest"))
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

    // MAF factors: full throttle compares measured with commanded; closed loop reads the trims.
    Check(Math.Abs(MafTuner.FactorFor(0.80, 0.75, null, null, closedLoop: false)!.Value - 0.80 / 0.75) < 1e-9, "MAF: full-throttle factor is measured ÷ commanded");
    Check(Math.Abs(MafTuner.FactorFor(1.0, 1.0, 5, 3, closedLoop: true)!.Value - 1.08) < 1e-9, "MAF: closed-loop factor is 1 + both trims");
    // The dangerous case: a rich full-throttle reading with nothing commanded must never become a MAF correction.
    Check(MafTuner.FactorFor(0.77, null, null, null, closedLoop: false) == null, "MAF: full-throttle fuel with no commanded value says nothing");
    Check(MafTuner.FactorFor(0.77, null, 0, 0, closedLoop: false) == null, "MAF: trims are ignored outside closed loop");

    // Shaping: capped, faded into the untouched part, always rising.
    var curve = Enumerable.Range(0, 20).Select(i => 5.0 * Math.Pow(1.06, i)).ToArray();
    var known = Enumerable.Range(0, 20).Select(i => i is >= 5 and <= 9).ToArray();
    var up = MafTuner.Shape(curve, Enumerable.Repeat(1.30, 20).ToArray(), known, 10);
    var down = MafTuner.Shape(curve, Enumerable.Repeat(0.70, 20).ToArray(), known, 10);
    bool Rising(double[] a) => Enumerable.Range(1, a.Length - 1).All(i => a[i] > a[i - 1]);
    Check(Enumerable.Range(0, 20).All(i => Math.Abs(up[i] / curve[i] - 1) <= 0.1 + 1e-9), "MAF: no breakpoint moves more than 10% per pass");
    Check(up[7] > curve[7] * 1.05 && up[0] == curve[0] && up[19] == curve[19], "MAF: moves the measured part and leaves the far ends alone");
    Check(Rising(up) && Rising(down), "MAF: the curve still rises after raising or lowering part of it");
    Check(up[10] > curve[10] && up[10] / curve[10] < up[9] / curve[9], "MAF: the change fades out instead of leaving a step");
}

// ---- Knock / DAM monitor ----
if (Part("rest"))
{
    var m = new KnockMonitor();
    Check(m.Push(new KnockReading(0, 3000, 1.5, Dam: 1.0, Fbkc: 0, Flkc: 0)) == KnockLevel.Good, "knock: clean reading is Good");
    Check(m.Push(new KnockReading(0.1, 3200, 1.6, Dam: 0.94, Fbkc: 0, Flkc: 0)) == KnockLevel.Caution, "knock: DAM off ceiling is Caution");
    Check(m.Push(new KnockReading(0.2, 3400, 1.7, Dam: 1.0, Fbkc: -1.4, Flkc: 0)) == KnockLevel.Caution, "knock: small correction is Caution");
    Check(m.Push(new KnockReading(0.3, 3600, 1.8, Dam: 1.0, Fbkc: -2.8, Flkc: 0)) == KnockLevel.Knock, "knock: correction past the line is Knock");
    Check(m.EventCount == 1 && m.LastEvent!.Channel == "Feedback Knock Correction" && Math.Abs(m.LastEvent.Degrees + 2.8) < 1e-9, "knock: a knock event is logged with its channel and value");

    // Session worst-case tracking.
    Check(m.MinDam == 0.94 && m.WorstFbkc == -2.8, "knock: tracks lowest DAM and deepest correction");

    // One knock is one event however long it's held, kept at its deepest; a new one starts after it has cleared.
    m.Push(new KnockReading(0.34, 3600, 1.8, 1.0, -2.9, 0));   // within 0.75 s gap
    for (double s = 0.4; s < 1.2; s += 0.04) m.Push(new KnockReading(s, 3700, 1.9, 1.0, -2.6, 0));
    Check(m.EventCount == 1 && m.LastEvent!.Degrees == -2.9, "knock: a knock held for a second is one event, kept at its deepest");
    m.Push(new KnockReading(1.24, 3700, 1.9, 1.0, 0, 0));
    m.Push(new KnockReading(1.4, 3700, 1.9, 1.0, -2.6, 0));
    Check(m.EventCount == 1, "knock: a flicker back above the line is still the same event");

    // Recovery.
    Check(m.Push(new KnockReading(2.0, 3800, 2.0, 1.0, 0, 0)) == KnockLevel.Good, "knock: returns to Good when corrections clear");
    m.Push(new KnockReading(3.0, 3900, 2.0, 1.0, -2.8, 0));
    Check(m.EventCount == 2, "knock: knocking again after it cleared is a second event");

    // Live data cleared: the clock starts again, so the next knock can't be part of the last one.
    m.Push(new KnockReading(0.5, 3000, 1.5, 1.0, -2.8, 0));
    Check(m.EventCount == 3, "knock: a knock after the live data is cleared is its own event");

    // The live buffer sheds its oldest rows when it's full. Whoever reads along must neither miss a row nor see one twice.
    {
        var par = new List<LogParam> { StandardParams.Get("ssmDam")! };
        var buf = new LiveBuffer(par);
        long seen = 0; double next = 0; bool ordered = true;
        void Read() { for (seen = Math.Max(seen, buf.Dropped); seen < buf.Dropped + buf.RowCount; seen++) ordered &= buf.Raw(0, (int)(seen - buf.Dropped)) == next++; }
        for (int i = 0; i < LiveBuffer.MaxRows + 5000; i++) { buf.Add(new LogSample(i * 40L, new Dictionary<string, double> { ["ssmDam"] = i })); if (i % 1000 == 999) Read(); }
        Check(ordered && next == LiveBuffer.MaxRows + 5000 && buf.RowCount < LiveBuffer.MaxRows && buf.Dropped > 0, "live buffer: every row is read once, in order, across a trim");
        long before = buf.Dropped + buf.RowCount;
        buf.Clear();
        Check(buf.Dropped == before && buf.RowCount == 0, "live buffer: clearing counts as dropped rows");
    }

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
if (Part("rest"))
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
if (Part("rest"))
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

    // A fuel or boost target is a choice: auto-tune must not suggest numbers for it. (It used to raise the AFR target
    // where the car ran lean, which made it leaner still.)
    var fLines = new List<string> { "Time (msec),Engine Speed (rpm),Engine Load (g/rev),Air/Fuel Ratio (AFR),Commanded AFR (AFR)" };
    for (int i = 0; i < 30; i++) fLines.Add($"{i * 100},3000,1.0,12.1,11.0");
    var none = AutoTune.Suggest(table, rom, LoggedData.Parse(fLines));
    Check(none.Kind == AutoTuneKind.None && none.Changes.Count == 0 && none.Message.Length > 0, "auto-tune: a fuel target table gets no suggested values, and says why");

    // Timing map on the same axes.
    def.Tables.Add(new TableDef { Name = "Primary Ignition", Type = "3D", Address = 8, Scaling = "data", SizeX = 3, SizeY = 3, Axes = def.Tables[0].Axes });
    var ign = RomTable.Open(def, "Primary Ignition");
    Check(AutoTune.KindOf(ign) == AutoTuneKind.IgnitionTiming, "auto-tune: an rpm × g/rev ignition table is recognised");
    foreach (var (n, yes) in new[] { ("Base Timing", true), ("Base Timing A", true), ("Base Timing (EGR Off, TGV Open)", false), ("Ignition Timing Per-Cylinder Trim (Cylinder 1)", false), ("Base Timing Minimum", false) })
    {
        def.Tables.Add(def.Tables[^1] with { Name = n });
        Check(AutoTune.KindOf(RomTable.Open(def, n)) == AutoTuneKind.IgnitionTiming == yes, $"auto-tune: {n} is {(yes ? "a main timing map" : "left alone")}");
    }
    LoggedData KnockLog(params (double Rpm, double Load, double Fb, double Fl)[] rows)
    {
        var l = new List<string> { "Time (msec),Engine Speed (rpm),Engine Load (g/rev),Feedback Knock Correction (degrees),Fine Learning Knock Correction (degrees)" };
        for (int i = 0; i < rows.Length; i++) l.Add(FormattableString.Invariant($"{i * 100},{rows[i].Rpm},{rows[i].Load},{rows[i].Fb},{rows[i].Fl}"));
        return LoggedData.Parse(l);
    }
    var hit = AutoTune.Suggest(ign, rom, KnockLog((3000, 1, 0, 0), (3000, 1, -2.8, 0), (4000, 1, -2.8, 0), (4000, 1, -1.4, 0))).Changes;
    var kc = hit.First(c => c.Row == 1 && c.Col == 1);
    Check(kc.Changed && kc.Suggested == 97, "knock timing: pulls at least what the ECU pulled, rounded to a step the table can hold");
    Check(!hit.Any(c => c.Col == 2 && c.Changed), "knock timing: correction still held as rpm climbs isn't blamed on the later cells");
    var blend = AutoTune.Suggest(ign, rom, KnockLog((3500, 1.25, 0, 0), (3500, 1.25, -2.1, 0))).Changes;
    Check(blend.Count(c => c.Changed) == 4, "knock timing: all four cells the ECU blends between are lowered");
    Check(!AutoTune.Suggest(ign, rom, KnockLog((3000, 1, 0, 0), (3000, 1, -1.4, 0), (3000, 1, -1.4, 0))).HasChanges, "knock timing: one small correction is noted, not acted on");
    Check(AutoTune.Suggest(ign, rom, KnockLog((3000, 1, 0, 0), (3000, 1, -1.4, 0), (3000, 1, 0, 0), (3000, 1, -1.4, 0))).HasChanges, "knock timing: a repeated small correction is acted on");
    Check(AutoTune.Suggest(ign, rom, KnockLog((3000, 1, 0, -2.1), (3000, 1, 0, -2.1))).HasChanges, "knock timing: learned (fine) knock counts too");
    Check(AutoTune.Suggest(ign, rom, KnockLog((3000, 1, 0, 0), (3000, 1, -9, 0))).Changes.All(c => c.Delta >= -5), "knock timing: never pulls more than 5° in a pass");
    Check(!AutoTune.Suggest(ign, rom, KnockLog((3000, 1, 0, 0), (3000, 1, 0, 0))).HasChanges, "knock timing: nothing to do without knock");

    // Timing on a WRX is one byte, (x - 32) / 2, so -16 is as low as it goes. A suggestion below that made "Apply all" refuse every cell.
    def.Scalings["deg"] = new Scaling { Name = "deg", ToExpr = "(x-32)/2", FromExpr = "x*2+32", StorageType = "uint8", Units = "degrees" };
    def.Scalings["deg-min"] = def.Scalings["deg"] with { Name = "deg-min", Min = -10.2 };
    def.Tables.Add(def.Tables[1] with { Name = "Primary Ignition (A)", Scaling = "deg" });
    def.Tables.Add(def.Tables[1] with { Name = "Primary Ignition (B)", Scaling = "deg-min" });
    def.Scalings["float"] = new Scaling { Name = "float", ToExpr = "x", FromExpr = "x", StorageType = "float" };
    def.Tables.Add(def.Tables[1] with { Name = "Primary Ignition (C)", Scaling = "float" });
    var low = RomTable.Open(def, "Primary Ignition (A)");
    var limit = RomTable.Open(def, "Primary Ignition (B)");
    Check(low.Codec.Lowest == -16 && limit.Codec.Lowest == -10 && ign.Codec.Lowest == 0 && double.IsNegativeInfinity(RomTable.Open(def, "Primary Ignition (C)").Codec.Lowest), "lowest value: from the bytes, or the definition's limit if that's higher");
    byte[] Timing(double nearby, double cell) { var b = (byte[])rom.Clone(); for (int i = 8; i < 17; i++) b[i] = low.Codec.Encode(nearby)[0]; b[low.Codec.CellAddress(low.Index(1, 1))] = low.Codec.Encode(cell)[0]; return b; }
    AutoTuneResult Knocked(byte[] b, double load = 1, RomTable? at = null) => AutoTune.Suggest(at ?? low, b, KnockLog((3000, load, 0, 0), (3000, load, -2.8, 0)));
    bool AllFit(AutoTuneResult r, RomTable t) => r.Changes.Where(c => c.Changed).All(c => { try { return t.Codec.Encode(c.Suggested).Length == 1; } catch (ArgumentException) { return false; } });

    var edge = Knocked(Timing(5, -15), 1.25);   // between the cell at -15 and one at 5
    Check(edge.Changes.Count(c => c.Changed) == 2 && AllFit(edge, low), "knock timing: every suggestion fits in the table, next to its lowest value too");
    Check(edge.Changes.Any(c => c.Current == -15 && c.Suggested == -16) && edge.Changes.Any(c => c.Current == 5 && c.Suggested == 2), "knock timing: one stops at the lowest value, the other is lowered in full");
    Check(edge.Message.Contains("In 1 cell that doesn't cover the knock") && edge.Message.Contains("-16"), "knock timing: says that the table can't go low enough");
    var bottom = Knocked(Timing(5, -16));
    Check(!bottom.HasChanges && bottom.Message.Contains("already at -16"), "knock timing: a cell at the lowest value isn't offered, and it says why");
    Check(Knocked(Timing(5, -13)).Message is var enough && !enough.Contains("lowest") && Knocked(Timing(5, -13)).Changes.Single(c => c.Changed).Suggested == -16, "knock timing: a cell that ends exactly on the lowest value covers the knock");
    var capped = Knocked(Timing(5, -9), at: limit);
    Check(capped.Changes.Single(c => c.Changed).Suggested == -10 && AllFit(capped, limit), "knock timing: a limit in the definition counts too");
    Check(!Knocked(Timing(5, -12), at: limit).HasChanges, "knock timing: a cell already under the definition's limit is never raised");

    // MAF scaling the way the real WRX definition writes it: fixed number labels, unit only in the axis name.
    var labels = Enumerable.Range(0, 21).Select(i => (0.8 + i * 0.1).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).ToList();
    var mafDef = new ResolvedDefinition
    {
        RomId = new RomId { XmlId = "M" },
        Scalings = new() { ["gps"] = new Scaling { Name = "gps", ToExpr = "x*0.01", FromExpr = "x*100", StorageType = "uint16", Units = "g/s" } },
        Tables = new()
        {
            new TableDef
            {
                Name = "MAF Sensor Scaling", Type = "2D", Address = 0, Scaling = "gps", SizeY = 21,
                Axes = new() { new TableDef { Name = "MAF Sensor Voltage (V)", Type = "Static Y Axis", StaticData = labels } },
            },
        },
        MissingIncludes = new(),
    };
    var mrom = new byte[64];
    for (int i = 0; i < 21; i++) { int g = (int)(300 * Math.Pow(1.12, i)); mrom[i * 2] = (byte)(g >> 8); mrom[i * 2 + 1] = (byte)g; }
    var mtable = RomTable.Open(mafDef, "MAF Sensor Scaling");
    Check(mtable.Y!.Values(mrom) is { Length: 21 } mv && Math.Abs(mv[1] - 0.9) < 1e-9, "a fixed-label axis reads as numbers");
    Check(AutoTune.IsMafScaling(mtable) && !AutoTune.IsMafScaling(table), "auto-tune: the real MAF table layout is recognised, a fuel map isn't");

    LoggedData Maf(double trim, double pedal, double ect, double lambda, int n = 40)
    {
        var l = new List<string> { "Time (msec),MAF Sensor Voltage (V),Accelerator Pedal (%),Coolant Temperature (F),A/F Sensor Lambda (lambda),FFF8B2D8 (Fuel Correction) (%),Long-Term Fuel Trim (FFF811D9) (%)" };
        for (int i = 0; i < n; i++) l.Add(FormattableString.Invariant($"{i * 40},1.5,{pedal},{ect},{lambda},{trim},1"));
        return LoggedData.Parse(l);
    }
    var lean = AutoTune.Suggest(mtable, mrom, Maf(5, 15, 190, 1.0));
    Check(lean.HasChanges && lean.Changes.Count == 21 && lean.Changes.First(c => c.Samples > 0).Delta > 0, "MAF: trims adding fuel raise the airflow there");
    Check(AutoTune.Suggest(mtable, mrom, Maf(-7, 15, 190, 1.0)).Changes.First(c => c.Samples > 0).Delta < 0, "MAF: trims removing fuel lower it");
    Check(!AutoTune.Suggest(mtable, mrom, Maf(5, 15, 120, 1.0)).HasChanges, "MAF: cold-engine samples are left out");
    Check(!AutoTune.Suggest(mtable, mrom, Maf(5, 99, 190, 0.77)).HasChanges, "MAF: full-throttle samples without commanded fuel are left out");
    Check(!AutoTune.Suggest(mtable, mrom, Maf(5, 0, 190, 1.4)).HasChanges, "MAF: fuel-cut samples are left out");
}

// ---- Intelligent log analyzer: surface knock, lean, trims, boost; stay quiet on a clean log ----
if (Part("rest"))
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
    var report = LogAnalyzer.Analyze(log);
    var insights = report.Insights;
    Check(insights.Any(i => i.Category == "Knock" && i.Severity == InsightSeverity.Warning), "analyzer: flags −2.8° or worse as a warning");
    Check(insights.Any(i => i.Category == "Fueling" && i.Severity == InsightSeverity.Warning && i.Title.Contains("lean")), "analyzer: 12.8 AFR under boost is dangerously lean");
    Check(insights.Any(i => i.Category == "Boost" && i.Title.Contains("overshoot")), "analyzer: flags boost overshoot");
    Check(!insights.Any(i => i.Category == "Fuel trims"), "analyzer: full-throttle trims aren't judged (the ECU isn't using them)");
    Check(insights[0].Severity == InsightSeverity.Warning, "analyzer: most serious finding is ranked first");
    Check(report.Checks.Any(c => c.Name == "DAM" && c.State == CheckState.Skipped), "analyzer: a check without its channel is reported as skipped");

    // A clean pull: 0.76 lambda in lambda units (which used to be read as AFR), on target, no knock.
    var clean = new List<string> { "Time (msec),Engine Speed (rpm),Throttle Position (%),A/F Sensor Lambda (lambda),Feedback Knock Correction (degrees),Knock Learning (DAM) (DAM),Target Boost (psi),Manifold Relative Pressure (psi)" };
    for (int i = 0; i < 10; i++) clean.Add($"{i * 100},{2500 + i * 100},78.8,0.76,0,1,15.0,15.0");
    var cleanReport = LogAnalyzer.Analyze(LoggedData.Parse(clean));
    Check(cleanReport.Insights.Count == 0 && cleanReport.Checks.Any(c => c.Name == "Full-throttle fuel" && c.State == CheckState.Passed), "analyzer: a clean 78.8%-throttle pull is checked and passes");

    // Too little to judge is never "all clear".
    var bare = LogAnalyzer.Analyze(LoggedData.Parse(new[] { "Time (msec),Engine Speed (rpm),Throttle Position (%)", "0,3000,95", "100,3500,95" }));
    Check(bare.Insights.Count == 0 && bare.Checks.All(c => c.State == CheckState.Skipped) && bare.Summary.StartsWith("None"), "analyzer: missing channels are reported, not passed");
    // Boost takes a moment to come back after a gear change. That isn't a boost leak; still being short a second later is.
    LogReport Shift(double shortFor) => LogAnalyzer.Analyze(LoggedData.Parse(new[] { "Time (msec),Engine Speed (rpm),Accelerator Pedal (%),Throttle Position (%),Boost (psi),Target Boost (psi)" }
        .Concat(Enumerable.Range(0, 120).Select(i => { double t = i * 0.05, on = t < 3 ? 9 : t - 3.3; return FormattableString.Invariant($"{t * 1000:0},{(t < 3 ? 4000 + t * 700 : 4300 + on * 500):0},{(on < 0 ? 0 : 100)},{(on < 0 ? 0 : 95)},{(on < 0 ? -8 : on < shortFor ? 4 : 16)},16"); })).ToArray()));
    Check(Shift(0.6).Insights.All(x => x.Category != "Boost") && Shift(2.5).Insights.Any(x => x.Title == "Boost short of target"), "log checks: boost building again after a gear change isn't called a leak, staying short is");
    var empty = LogAnalyzer.Analyze(LoggedData.Parse(new[] { "Time (msec),Engine Speed (rpm)" }));
    Check(!empty.HasData && empty.Summary.Contains("no samples"), "analyzer: an empty log says so");
}

// ---- Channel matching against the headers a real 2020 WRX log has ----
if (Part("rest"))
{
    var log = LoggedData.Parse(new[]
    {
        "Time (msec),Engine Speed (rpm),Coolant Temperature (F),Intake Air Temperature (F),Ignition Timing (degrees),Mass Airflow (g/s),MAF Sensor Voltage (V),Target Boost (psi),Manifold Relative Pressure (psi),Battery Voltage (V),Knock Learning (DAM) (DAM),Throttle Position (%),FFF8B2D8 (Fuel Correction) (%),Long-Term Fuel Trim (FFF811D9) (%),A/F Sensor Lambda (lambda),Calculated Engine Load (OBD) (%),Target Torque (ft-lb),Feedback Knock Correction (degrees),Fine Learning Knock Correction (degrees),Fuel Rail Pressure (psi),Vehicle Speed (km/h),Closed Loop Lambda (lambda)",
        "0,3000,190,80,20,100,2.5,18,10,14,1,78.8,2,-1,0.78,90,250,-1.4,0,2000,100,0.99",
    });
    double V(string role) => log.Get(role, 0) ?? double.NaN;
    Check(V("boost") == 10 && V("targetBoost") == 18, "channels: boost is the measured value, never the target");
    Check(Math.Abs(V("load") - 2.0) < 1e-9, "channels: g/rev load comes from airflow, never from OBD load %");
    Check(Math.Abs(V("map") - 24.696) < 1e-6, "channels: absolute pressure is worked out from relative + baro");
    Check(V("stft") == 2 && V("ltft") == -1, "channels: both fuel trims found under their SUBUDS names");
    Check(V("fbkc") == -1.4 && V("flkc") == 0 && V("dam") == 1, "channels: feedback knock, fine knock and DAM are told apart");
    Check(V("afr") == 0.78 && !log.Has("cmdAfr"), "channels: lambda stays lambda; closed-loop lambda isn't commanded fuel");
    Check(Math.Abs(V("speed") - 62.1371) < 1e-3, "channels: km/h converted to mph");
    Check(log.IsWideOpen(0), "channels: 78.8% throttle is full throttle on this car");
    var afrLog = LoggedData.Parse(new[] { "Time (sec),Wideband AFR (AFR)", "0,14.7", "1.5,11.76" });
    Check(Math.Abs(afrLog.Get("afr", 1)!.Value - 0.8) < 1e-9 && afrLog.TimeS[1] == 1.5, "channels: AFR reads as lambda, and a log timed in seconds reads right");

    AxisKind K(string n, string u) => CellTracking.Classify(new TableAxis { Name = n, Units = u });
    Check(new[] { ("RPM Change", "RPM"), ("RPM Swing Count", ""), ("Boost Error", "psi"), ("Manifold Vacuum", "psi"), ("Pressure Ratio", ""), ("Vehicle Acceleration", "mph/s"), ("Target Torque", "%"), ("Engine Load", "%") }
        .All(a => K(a.Item1, a.Item2) == AxisKind.Other), "axes: look-alikes aren't traced");
    Check(K("Coolant Temp (F)", "") == AxisKind.Temp && K("Intake Air Temp (F)", "") == AxisKind.IntakeTemp && K("Engine Speed (RPM)", "") == AxisKind.Rpm
        && K("Target Torque", "ft-lb") == AxisKind.TargetTorque && K("Barometric Pressure", "psi") == AxisKind.Baro, "axes: units in the name are understood");
}

// ---- Wideband: ASCII serial decode, reading conversions, controller presets ----
if (Part("rest"))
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
if (Part("rest"))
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
    Check(subuds.Role("cmdAfr") == -1, "log roles: 'Closed Loop Lambda' is not the commanded full-throttle fuel");
    var wb = LoggedData.Parse(new[] { "Time (msec),Engine Speed (rpm),Wideband AFR (AFR)", "0,3000,14.7" });
    Check(wb.Role("afr") == 2, "log roles: a 'Wideband' column resolves as afr");

    // With both an ECU A/F sensor and an external wideband column, afr prefers the wideband wherever it sits.
    var both = LoggedData.Parse(new[] { "Time (msec),Engine Speed (rpm),A/F Sensor Lambda (lambda),Wideband AFR (AFR)", "0,3000,1.0,14.7" });
    Check(both.Role("afr") == 3, "log roles: a wideband column wins over the ECU A/F sensor");
}

// ---- Live-CSV recorder: write a RomRaider-style log with an external Wideband column, read it back ----
if (Part("rest"))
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

        // Two recordings in the same second keep separate files; one with no samples leaves nothing behind.
        var w1 = new DataLogger(dir).Start(new[] { rpm }, info, "t"); var w2 = new DataLogger(dir).Start(new[] { rpm }, info, "t");
        w1.Write(new LogSample(0, new Dictionary<string, double> { ["rpm"] = 1000 }));
        w1.Close(); w2.Close();
        Check(w1.CsvPath != w2.CsvPath && File.Exists(w1.CsvPath), "recorder: recordings in the same second don't share a file");
        Check(w2.Discarded && !File.Exists(w2.CsvPath) && LogMeta.ForCsv(w2.CsvPath) == null, "recorder: a recording with no samples is removed");
    }
    finally { try { Directory.Delete(dir, true); } catch { } }
}

// ---- FR-S / BRZ / 86 Denso SH72531 bootloader cryptography (ported from FastECU) ----
if (Part("rest"))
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
    Check(CalFamily.For("ZA1JD00C")?.Layout == RomLayout.Sh72531 && CalFamily.For("LF9G002T")?.Layout == RomLayout.Wrx2_5Mb && CalFamily.For(null) == null, "a calibration ID decides which kind of ECU it is");
    Check(EngineProfile.ForCalId("ZA1JD00C") == null, "a BRZ cal id has no WRX engine profile, so a backup routes to the OBK read");
}

// ---- FR-S / BRZ / 86: reference values, and what the checksums cover on every factory ROM ----
if (Part("brz"))
{
    // Worked out separately from the tables and steps in FastECU's flash_ecu_subaru_denso_sh72531_can.cpp.
    foreach (var (seed, key) in new[] { ("11223344", "35B683BF"), ("00000001", "EE314EA2"), ("DEADBEEF", "B6F52421"), ("FFFFFFFF", "26E6DB59") })
        Check(Convert.ToHexString(DensoSh72531.SeedKey(Convert.FromHexString(seed))) == key, $"SH72531 key for seed {seed} matches FastECU's");
    Check(Convert.ToHexString(DensoSh72531.EncryptPayload(Convert.FromHexString("000000005A41314A44303043DEADBEEFFFFFFFFF"))) == "E7E21430F2E4D130E4A077C959391D8196554F6E",
        "SH72531 page cipher matches FastECU's");

    Check(VehicleDetector.Detect("JF1ZCAC16G9812345") is { Platform: Platform.BrzGen1, Year: 2016 }, "2016 BRZ -> BrzGen1");
    Check(VehicleDetector.Detect("JF1ZNAA16D9812345").Platform == Platform.BrzGen1, "2013 FR-S -> BrzGen1");
    Check(VehicleDetector.Detect("JF1ZDBB16N9812345") .Platform == Platform.BrzGen2, "2022 BRZ -> BrzGen2");
    Check(VehicleDetector.Detect("JF1ZNBB16P9812345").Platform == Platform.BrzGen2, "2023 GR86 -> BrzGen2");

    // Jengacat's BRZ logger names: the A/F sensor's current isn't a lambda, and knock learning is called IAM.
    var brzChannels = new ChannelMap(new[] { ("Front A/F Sensor Current", "mA"), ("Commanded Lambda", "lambda"), ("Knock Learning (IAM)", "IAM (0-1)"), ("Engine Load (Relative)", "%"), ("Engine Load", "g/rev"), ("Accelerator Pedal Angle", "%") });
    Check(!brzChannels.Has("afr") && brzChannels.Get("afrRatio", _ => -0.1) == null && brzChannels.Col("cmdAfr") == 1, "BRZ: the A/F sensor's milliamps are never taken for lambda");
    Check(brzChannels.Col("dam") == 2 && brzChannels.Col("load") == 4 && brzChannels.Col("pedal") == 5, "BRZ: knock learning (IAM), load and pedal are found");
    var withWideband = new ChannelMap(new[] { ("Front A/F Sensor Current", "mA"), ("Wideband AFR", "AFR") });
    Check(withWideband.Col("afr") == 1, "BRZ: an external wideband is used for lambda");

    // RomRaider's switches, as the BRZ definitions write them: states in the base, the address per calibration.
    var brzXml = Path.Combine(Path.GetTempPath(), $"raytuned-check-{Guid.NewGuid():N}");
    Directory.CreateDirectory(brzXml);
    try
    {
        File.WriteAllText(Path.Combine(brzXml, "brz.xml"), """
            <roms><rom><romid><xmlid>BASE</xmlid></romid>
              <table type="Switch" name="(B1571)" category="Diagnostic Trouble Codes" sizey="1" userlevel="1"><state name="on" data="01" /><state name="off" data="00" /></table></rom>
            <rom base="BASE"><romid><xmlid>ZA1JD00C</xmlid><internalidaddress>8000</internalidaddress><internalidstring>0x5A41314A44303043</internalidstring></romid>
              <table name="(B1571)" storageaddress="0x11C7A4" /></rom></roms>
            """);
        var lib = new DefinitionLibrary(); lib.Folders.Add(brzXml); lib.Refresh();
        var rom = new byte[0x140000];
        "ZA1JD00C"u8.CopyTo(rom.AsSpan(0x8000));
        rom[0x11C7A4] = 1;
        var def = lib.Resolve(lib.MatchesFor(rom).Single());
        var sw = SwitchTable.Open(def, "(B1571)");
        Check(SwitchTable.IsSwitch(def, sw.Def) && sw.Options.Select(o => o.Name).SequenceEqual(new[] { "On", "Off" }) && sw.Current(rom) == 0 && sw.NewBytes(rom, 1).SequenceEqual(new byte[] { 0 }),
            "a RomRaider switch opens with its states and reads the ROM's setting");
        Check(TuningEssentials.Starters(def.Tables).Count == 0, "trouble-code switches never fill up the main tables");
    }
    finally { Directory.Delete(brzXml, true); }

    if (!Directory.Exists(frsRoms)) Console.WriteLine($"SKIP  {frsRoms} not found");
    else
    {
        var dbw = (SubaruDbwChecksum)RomLayout.Sh72531.Checksum;
        int n = 0, inside = 0, asRead = 0, ready = 0, invalid = 0, fixedOk = 0;
        foreach (var f in Directory.GetFiles(frsRoms, "*.bin"))
        {
            var rom = File.ReadAllBytes(f);
            n++;
            if (dbw.Entries(rom).All(e => e.Start >= RomLayout.Sh72531.CodeStart && e.End < RomLayout.Sh72531.CodeStart + RomLayout.Sh72531.CodeLength)) inside++;
            if (!dbw.IsValid(rom)) { invalid++; continue; }
            // As it comes out of the car: nothing in the boot area or the last 256 bytes.
            var read = (byte[])rom.Clone();
            Array.Fill(read, (byte)0xFF, 0, 0x8000); Array.Fill(read, (byte)0xFF, 0x13FF00, 0x100);
            if (dbw.IsValid(read)) asRead++;
            if (WritePreflight.PrepareImage(read) is { Layout.Method: EcuMethod.DensoKernel } img && img.CalId == Path.GetFileNameWithoutExtension(f)[..8]) ready++;
            read[0x20000] ^= 0x55; dbw.Fix(read);
            if (dbw.IsValid(read)) fixedOk++;
        }
        Check(n >= 40 && inside == n, $"every checksum on {n} factory BRZ ROMs covers only what gets written");
        Check(invalid <= 1 && asRead == n - invalid && ready == asRead && fixedOk == asRead, $"{asRead} factory BRZ ROMs are valid and writable as read from the car, and after an edit ({invalid} bad file)");
    }
}

// ---- FR-S / BRZ / 86: read, write and recover against a strict pretend ECU ----
if (Part("brz") || Part("brz2"))
{
    var brzBin = Path.Combine(frsRoms, "ZA1JD00C.bin");
    var brzOther = Path.Combine(frsRoms, "ZA1JB01D.bin");
    if (!File.Exists(brzBin) || !File.Exists(brzOther)) Console.WriteLine("SKIP  FR-S / BRZ / 86 flash tests (ROMs not found)");
    else
    {
        var stock = File.ReadAllBytes(brzBin);
        int lo = RomLayout.Sh72531.CodeStart, len = RomLayout.Sh72531.CodeLength;
        bool SameWindow(byte[] a, byte[] b) => a.AsSpan(lo, len).SequenceEqual(b.AsSpan(lo, len));
        // A tune as EcuFlash leaves it on disk: changed, with its checksums not fixed yet.
        var tune = (byte[])stock.Clone();
        for (int i = 0; i < 400; i++) tune[0x20000 + i * 7] ^= 0x11;
        var tuneFixed = (byte[])tune.Clone();
        RomLayout.Sh72531.Checksum.Fix(tuneFixed);
        string? Reason(Func<Task> act) { try { act().GetAwaiter().GetResult(); return null; } catch (Exception e) when (e is FlashException or RomReadException) { return e.Message; } }
        (SimulatedEcu Ecu, EcuSession Session, List<string> Sent) Car(byte[]? rom = null, bool bench = false, bool connect = true, bool wired = true)
        {
            var ecu = new SimulatedEcu(() => rom ?? stock) { EngineRpm = 0 };
            if (ecu.Denso != null) ecu.Denso.Bench = bench;
            var wire = new SimulatedTransport(ecu);
            var sent = new List<string>();
            wire.TrafficListener = t => { if (t.StartsWith("TX")) sent.Add(t); };
            var s = new EcuSession(new CanLink(wire, wired));
            if (connect) s.ConnectAsync().GetAwaiter().GetResult(); else s.OpenForRecoveryAsync().GetAwaiter().GetResult();
            sent.Clear();
            return (ecu, s, sent);
        }

        // --- in the car: back it up, then write a tune
        if (Part("brz"))
        {
            var (ecu, s, sent) = Car();
            Check(s.Info is { CalId: "ZA1JD00C", CanRead: true, NoWrite: null, IsSubaruEcu: true } && s.Info.Vehicle.Platform == Platform.BrzGen1, "a BRZ connects and is recognised by VIN and calibration");
            var b = s.BackupRomAsync().GetAwaiter().GetResult();
            Check(b.Rom.Length == stock.Length && SameWindow(b.Rom, stock) && b.Rom.AsSpan(0, lo).IndexOfAnyExcept((byte)0xFF) < 0 && b.Rom.AsSpan(lo + len).IndexOfAnyExcept((byte)0xFF) < 0,
                "BRZ backup: the whole window is read and deciphered, with FF where nothing is read");
            Check(RomReader.SelfVerifies(b.Rom) && sent.Count(t => t.Contains(" 05 B7 00")) == len / 0x100, "BRZ backup: one pass, confirmed by the ROM's own checksums");
            Check(!ecu.Denso!.InKernel && WritePreflight.ReadRpmAsync(s.Ecu).GetAwaiter().GetResult() == 0 && ecu.Denso.EraseRequests == 0, "BRZ backup: the ECU is back to normal afterwards and nothing was erased");

            ecu.Broadcasts.Clear(); sent.Clear();
            var notes = new List<string>(); double last = 0;
            int wrote = EcuFlasher.FlashAsync(s, tune, b, 13.0, notes.Add, p => last = p).GetAwaiter().GetResult();
            Check(wrote == len && SameWindow(ecu.Denso.Flash, tuneFixed) && !ecu.Denso.NoProgram && last == 1, "BRZ write: the tune lands byte for byte with its checksums fixed, and the ECU's own check passes");
            Check(ecu.Denso.Flash.AsSpan(0, lo).SequenceEqual(stock.AsSpan(0, lo)) && ecu.Denso.Flash.AsSpan(lo + len).SequenceEqual(stock.AsSpan(lo + len)), "BRZ write: the boot area and the last 256 bytes aren't touched");
            Check(ecu.Denso is { EraseRequests: 1, JumpRequests: 2 } && notes.Contains(SubaruFlasher.ErasingNote), "BRZ write: one kernel start and one erase, and the screen is told the moment it starts");
            var toOthers = DensoFlasher.QuietFrames(RomLayout.Sh72531).Where(q => q.Id != 0x7E0).Select(q => (q.Id, q.Payload)).Concat(SubaruFlasher.AwakeFrames.Select(a => (a.Id, a.Payload)));
            Check(ecu.Broadcasts.Select(x => $"{x.Id:X} {CanBytes.ToHex(x.Payload)}").SequenceEqual(toOthers.Select(x => $"{x.Id:X} {CanBytes.ToHex(x.Payload)}")), "BRZ write: FastECU's quiet frames in order, then the car is woken");
            s.CloseAsync().GetAwaiter().GetResult();
        }

        // --- on a bench: FastECU's order, request by request
        if (Part("brz2"))
        {
            var (ecu, s, sent) = Car(bench: true);
            DensoFlasher.WriteRomAsync(s.Ecu, RomLayout.Sh72531, stock).GetAwaiter().GetResult();
            var steps = sent.Where(t => t.Contains("7E0")).Select(t => string.Join(" ", t.Split(' ', StringSplitOptions.RemoveEmptyEntries).SkipWhile(x => x != "7E0").Skip(1))).ToList();
            var pages = steps.Where(x => x.StartsWith("11 05 B6 00")).ToList();
            var others = steps.Where(x => !x.StartsWith("2") && !x.StartsWith("11 05 B6")).ToList();
            string[] order = { "02 10 5F", "03 22 10 1D", "02 10 43", "02 27 61", "06 27 62", "02 10 42", "10 0B 34 04 44 00 00 80", "10 08 31 01 02 01 FF FF", "01 37", "05 31 01 02 02 01" };
            Check(others.Count == order.Length && others.Zip(order).All(x => x.First.StartsWith(x.Second)), "BRZ write on a bench: exactly FastECU's requests in FastECU's order" + (others.Count == order.Length ? "" : $" ({string.Join(" | ", others)})"));
            Check(pages.Count == len / 0x100 && pages[0] == "11 05 B6 00 00 80 00 " + CanBytes.ToHex(DensoSh72531.EncryptPayload(stock.AsSpan(lo, 4))).Replace("-", " ")[..2] && pages[^1].StartsWith("11 05 B6 00 13 FE 00"),
                "BRZ write: 4,991 pages, from 0x008000 to 0x13FE00");
            s.CloseAsync().GetAwaiter().GetResult();
        }

        // --- lost answers, on the read and the write
        if (Part("brz2"))
        {
            var (ecu, s, _) = Car(bench: true);
            ecu.Denso!.LoseAnswers[0x30000] = 1;
            var read = DensoFlasher.ReadRomAsync(s.Ecu, RomLayout.Sh72531).GetAwaiter().GetResult();
            ecu.Denso.LoseAnswers[0x40000] = 2;
            EcuFlasher.FlashAsync(s, tune, null, 13.0).GetAwaiter().GetResult();
            Check(SameWindow(read, stock) && SameWindow(ecu.Denso.Flash, tuneFixed), "BRZ: lost answers are asked for again, on a read and on a write");
            s.CloseAsync().GetAwaiter().GetResult();
        }

        // --- cancelling: nothing is touched before the erase; after it, a cancel is ignored
        if (Part("brz"))
        {
            var (ecu, s, _) = Car(bench: true);
            using (var early = new CancellationTokenSource())
            {
                bool stopped = false;
                try { EcuFlasher.FlashAsync(s, tune, null, 13.0, x => { if (x.StartsWith("Opening the flash")) early.Cancel(); }, ct: early.Token).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { stopped = true; }
                Check(stopped && ecu.Denso!.EraseRequests == 0 && SameWindow(ecu.Denso.Flash, stock), "BRZ write: cancelled before the erase, nothing is changed");
            }
            using var late = new CancellationTokenSource();
            EcuFlasher.FlashAsync(s, tune, null, 13.0, x => { if (x == SubaruFlasher.ErasingNote) late.Cancel(); }, ct: late.Token).GetAwaiter().GetResult();
            Check(SameWindow(ecu.Denso!.Flash, tuneFixed) && !ecu.Denso.NoProgram, "BRZ write: a cancel after the erase is ignored and the write finishes");
            s.CloseAsync().GetAwaiter().GetResult();
        }
        if (Part("brz"))
        {
            var (ecu, s, _) = Car();
            using var c = new CancellationTokenSource();
            bool stopped = false;
            try { s.BackupRomAsync(null, (_, p) => { if (p > 0.05) c.Cancel(); }, c.Token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { stopped = true; }
            Check(stopped && !ecu.Denso!.InKernel && ecu.Broadcasts.TakeLast(3).Select(x => CanBytes.ToHex(x.Payload)).SequenceEqual(SubaruFlasher.AwakeFrames.Select(x => CanBytes.ToHex(x.Payload))),
                "BRZ backup: stopping it part-way still wakes the car and sends the ECU back to normal");
            s.CloseAsync().GetAwaiter().GetResult();
        }

        // --- a cable that hiccups during the write: each page is tried again
        if (Part("brz2"))
        {
            var ecu = new SimulatedEcu(() => stock) { EngineRpm = 0 };
            var cable = new BadCable(new SimulatedTransport(ecu));
            var s = new EcuSession(cable);
            s.ConnectAsync().GetAwaiter().GetResult();
            var why = Reason(() => EcuFlasher.FlashAsync(s, tune, null, 13.0, null, p => cable.FailEvery = p is > 0 and < 1 ? 20_011 : 0));
            Check(why == null && cable.Faults >= 5 && SameWindow(ecu.Denso!.Flash, tuneFixed) && !ecu.Denso.NoProgram, $"BRZ write carries on after {cable.Faults} cable faults, byte for byte {why}");
        }

        // --- a write that dies half-way, in the car: the ECU stays in its kernel, and writing again works
        if (Part("brz"))
        {
            var (ecu, s, _) = Car();
            ecu.Denso!.RefuseFrom = 0x90000;
            var why = Reason(() => EcuFlasher.FlashAsync(s, tune, null, 13.0));
            Check(why?.Contains("0x090000") == true && why.Contains("Leave the ignition on") && ecu.Denso is { NoProgram: true, InKernel: true, EraseRequests: 1 } && ecu.Broadcasts.All(x => x.Payload[0] != 0x10 || x.Payload[1] != 0x01),
                "BRZ write cut off half-way: it says so, and the car isn't woken, so the ECU stays ready for another try");
            ecu.Denso.RefuseFrom = null;
            EcuFlasher.FlashAsync(s, tune, null, 13.0).GetAwaiter().GetResult();
            Check(SameWindow(ecu.Denso.Flash, tuneFixed) && !ecu.Denso.NoProgram && ecu.Denso.JumpRequests == 1 && ecu.Broadcasts[^1].Payload[1] == 0x01, "BRZ write again right after: goes straight to the kernel, finishes, and wakes the car");
            ecu.Denso.CorruptAt = 0x50000;
            why = Reason(() => EcuFlasher.FlashAsync(s, stock, null, 13.0, allowDifferentCalId: true));
            Check(why?.Contains("doesn't add up") == true && ecu.Denso.NoProgram, "BRZ write that lands wrong: the ECU's own checksum catches it");
            s.CloseAsync().GetAwaiter().GetResult();
        }

        // --- recovery
        if (Part("brz2"))
        {
            var (ecu, s, _) = Car(connect: false);
            ecu.Denso!.CutOff();
            bool silent = false;
            try { s.IdentifyAsync().GetAwaiter().GetResult(); } catch (NoEcuAnswerException) { silent = true; }
            Check(silent, "a BRZ stuck in its kernel doesn't answer a normal connect");
            int back = EcuFlasher.RecoverAsync(s, new RomBackup(stock, null)).GetAwaiter().GetResult();
            Check(back == len && SameWindow(ecu.Denso.Flash, stock) && ecu.Denso is { NoProgram: false, JumpRequests: 0 }, "a stuck BRZ is recovered from the backup");
            s.CloseAsync().GetAwaiter().GetResult();

            var (healthy, hs, _) = Car();
            Check(Reason(() => EcuFlasher.RecoverAsync(hs, new RomBackup(stock, null)))?.Contains("isn't stuck") == true && healthy.Denso!.EraseRequests == 0, "recovery is refused on a BRZ that's running normally");
            Check(Reason(() => EcuFlasher.RecoverAsync(hs, new RomBackup(tune, null)))?.Contains("valid factory checksums") == true, "recovery is refused with a BRZ backup whose checksums are wrong");
            hs.CloseAsync().GetAwaiter().GetResult();
        }

        // --- everything that must be refused before the erase
        if (Part("brz2"))
        {
            var (ecu, s, _) = Car(bench: true);
            string? Try(byte[] rom, double v = 13.0, bool allow = false, RomBackup? b = null) => Reason(() => EcuFlasher.FlashAsync(s, rom, b, v, allowDifferentCalId: allow));
            var other = File.ReadAllBytes(brzOther);
            Check(Try(other)?.Contains("connected ECU is ZA1JD00C") == true, "BRZ: another calibration's file is refused unless it's allowed");
            Check(Try(stock, 11.4)?.Contains("too low") == true, "BRZ: refused on a low battery");
            Check(Try(stock, b: new RomBackup(tune, null))?.Contains("don't add up") == true, "BRZ: refused when the backup is damaged");
            var unknown = (byte[])stock.Clone(); "AB1JD00C"u8.CopyTo(unknown.AsSpan(0x8000));
            Check(Try(unknown)?.Contains("isn't a ROM RayTuned can write") == true, "BRZ: a 1.25 MB file from some other car is refused");
            var noTable = (byte[])stock.Clone(); Array.Fill(noTable, (byte)0xFF, 0x13F500, 0x100);
            Check(Try(noTable) != null, "BRZ: a file without its checksum table is refused");
            ecu.EngineRpm = 850;
            Check(Try(stock)?.Contains("engine is running") == true, "BRZ: refused with the engine running");
            Check(ecu.Denso!.EraseRequests == 0 && ecu.Denso.JumpRequests == 0 && SameWindow(ecu.Denso.Flash, stock), "BRZ: none of those refusals touched the ECU");
            s.CloseAsync().GetAwaiter().GetResult();

            var (bt, bs, _) = Car(wired: false);
            Check(Reason(() => EcuFlasher.FlashAsync(bs, stock, null, 13.0))?.Contains("Bluetooth") == true && bt.Denso!.EraseRequests == 0, "BRZ: refused over Bluetooth");
            bs.CloseAsync().GetAwaiter().GetResult();

            // The two kinds of ECU can never get each other's file, even when "another calibration" was allowed.
            var wrxPath = Directory.Exists(wrxRoms) ? Directory.GetFiles(wrxRoms, "*.bin").FirstOrDefault(f => new FileInfo(f).Length == 0x200000 && RomCheck.Classify(File.ReadAllBytes(f)).Kind == RomKind.Stock) : null;
            if (wrxPath != null)
            {
                var wrx = File.ReadAllBytes(wrxPath);
                var (onBrz, s1, _) = Car();
                Check(Reason(() => EcuFlasher.FlashAsync(s1, wrx, null, 13.0, allowDifferentCalId: true))?.Contains("different kind of ECU") == true && onBrz.Denso!.EraseRequests == 0, "a WRX file is never written to a BRZ");
                s1.CloseAsync().GetAwaiter().GetResult();
                var (onWrx, s2, _) = Car(wrx);
                Check(onWrx.Denso == null && Reason(() => EcuFlasher.FlashAsync(s2, stock, null, 13.0, allowDifferentCalId: true))?.Contains("different kind of ECU") == true && onWrx.WrittenCode().Length == 0, "a BRZ file is never written to a WRX");
                Check(Reason(() => DensoFlasher.WriteRomAsync(s2.Ecu, RomLayout.Sh72531, stock)) is { } r && r.Contains("Nothing was changed") && onWrx.WrittenCode().Length == 0, "and a WRX ECU fails the BRZ handshake by itself");
                s2.CloseAsync().GetAwaiter().GetResult();
            }
        }
    }
}

// ---- The other Subarus: made-up ROMs and strict pretend ECUs (NewCars.cs) ----
if (Part("cars")) { NoVinChecks.Run(Check); WholeFileChecks.Run(Check); NewCars.Families(Check); Parallel.Invoke(() => NewCars.Hitachi(Check), () => NewCars.Sh7058(Check), () => NewCars.Denso(Check, "EA1M210A")); }
if (Part("files")) WholeFileChecks.Real(Check, masterRoms);
if (Part("defs")) NewCars.Definitions(Check);
if (Part("features")) { Features.Alarms(Check); Features.Markers(Check); Features.Import(Check); Features.Math_(Check); Features.Compare(Check); HistoryChecks.Store(Check); HistoryChecks.Newer(Check); BetaChecks.Log(Check); BetaChecks.Report(Check); BetaChecks.Proof(Check); BetaChecks.Updates(Check); BetaChecks.VinInLogs(Check); }
if (Part("ai")) { AiChecks.Verdicts(Check); AiChecks.Limits(Check); AiChecks.Helper(Check); }
if (Part("cars15")) NewCars.Denso(Check, "EH3J280k");
if (Part("cars40")) Parallel.Invoke(() => NewCars.Denso(Check, "XE1L710e"), () => NewCars.Denso(Check, "XF2L710e00G"), () => NewCars.BlankOuter(Check));

// ---- Fast logging: hybrid UDS 0x2A periodic + 0x22 overflow (2015–2021 WRX) ----
if (Part("logging"))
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
    var stream = SubUdsPeriodicStream.StartAsync(simSession.Ecu, simTx, EngineProfile.HitachiTurbo, simPlan).GetAwaiter().GetResult();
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
            eng.RunAsync(s => { lock (rows) rows.Add(s); if (eng.FastActive) { sawFast = true; streamHz = Math.Max(streamHz, eng.MessageHz); } }, ct: runCts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { }
    }
    var rpmParam = simParams.First(p => p.Name.Contains("Engine Speed", StringComparison.OrdinalIgnoreCase));
    Check(sawFast && eng.FastFallbackReason == null, $"fast engine: ran on the 0x2A stream ({eng.FastNote})");
    Check(rows.Any(r => r.Values.TryGetValue(rpmParam.Id, out var v) && Math.Abs(v - 3000) < 1), "fast engine: rows carry RPM 3000 from the stream");
    Check(coolantObd == null || rows.Any(r => r.Values.ContainsKey(coolantObd.Id)), "fast engine: OBD values arrive from the background refresh");
    Check(rows.Count is >= 2 and <= 12, $"fast engine: unchanged sweeps are not written ({rows.Count} rows over 1.3 s, heartbeat only)");
    Check(streamHz > 20, $"fast engine: raw stream well above the row rate ({streamHz:F0} Hz sweeps)");

    // The speed that's shown. The ECU repeats each reading until it has a new one, so the messages can't be counted: a real
    // 2020 WRX sends 100 a second and has 25 new. The simulated one also sends more often than its values change.
    {
        (double? New, double Messages, double Rows, bool Steady) Speed(bool engineOff, int ms)
        {
            var tx = new SimulatedTransport();
            var car = new EcuSession(tx);
            car.ConnectAsync().GetAwaiter().GetResult();
            using var drive = new SimulatedDrive(tx.Ecu) { EngineOff = engineOff };
            var e = new LogEngine(car.Ecu, wrxInfo, simParams);
            (double?, double, double, bool) at = default;
            using var stop = new CancellationTokenSource(ms + 1500);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var run = Task.Run(() => e.RunAsync(_ => { }, ct: stop.Token));
            while (clock.ElapsedMilliseconds < ms) Thread.Sleep(50);
            at = (e.NewHz, e.MessageHz, e.RowHz, e.Steady);
            stop.Cancel();
            try { run.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
            car.CloseAsync().GetAwaiter().GetResult();
            return at;
        }
        var offCar = Task.Run(() => Speed(engineOff: true, 4500));
        var on = Speed(engineOff: false, 4500);
        Check(on.New is >= 10 and <= 27 && on.Messages > on.New * 1.8, $"speed: only new readings are counted ({on.New:F1} new of {on.Messages:F1} messages a second)");
        var off = offCar.GetAwaiter().GetResult();
        Check(off.New == null && off.Steady && off.Messages > 20, $"speed: with the engine off it says so instead of showing the repeats ({off.Messages:F1} messages, {off.Rows:F1} rows a second)");
    }
    {
        // The pattern of a real WRX: 100 messages a second, new values in every fourth. And what's left after it goes quiet.
        var all = new RateMeter(); var fresh = new RateMeter();
        all.Start(0); fresh.Start(0);
        for (int ms = 10; ms <= 10_000; ms += 10) { all.Count(ms); if (ms % 40 == 0) fresh.Count(ms); }
        Check(Math.Abs(all.PerSecond(10_000) - 100) < 1 && Math.Abs(fresh.PerSecond(10_000) - 25) < 0.5, $"speed: 100 messages with 25 new ones reads as {fresh.PerSecond(10_000):F1}");
        Check(fresh.PerSecond(11_500) is > 10 and < 15 && fresh.PerSecond(13_100) == 0, "speed: it falls to nothing when the readings stop");
        var young = new RateMeter(); young.Start(0); young.Count(100);
        Check(young.PerSecond(200) == 0 && !young.Settled(200) && young.Settled(3000), "speed: nothing is shown until there's enough to go on");
    }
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

// A cable that fails: every Nth send or receive, or for good once it's unplugged.
sealed class BadCable : ICanTransport
{
    private readonly ICanTransport _inner;
    private int _calls;
    public BadCable(ICanTransport inner) { _inner = inner; }
    public int FailEvery { get; set; }
    public bool Unplugged { get; set; }
    public int Faults { get; set; }
    public Exception Error { get; init; } = new IOException("The I/O operation has been aborted.");
    private void Maybe() { if (Unplugged || (FailEvery > 0 && ++_calls % FailEvery == 0)) { Faults++; throw Error; } }
    public string DisplayName => _inner.DisplayName;
    public Action<string>? TrafficListener { get => _inner.TrafficListener; set => _inner.TrafficListener = value; }
    public Task OpenAsync(int bitrate = 500_000, CancellationToken ct = default) => _inner.OpenAsync(bitrate, ct);
    public Task CloseAsync() => _inner.CloseAsync();
    public void ClearReceive() => _inner.ClearReceive();
    public Task<CanFrame?> ReceiveAsync(long timeoutMs, CancellationToken ct = default) { Maybe(); return _inner.ReceiveAsync(timeoutMs, ct); }
    public Task SendAsync(CanFrame frame, CancellationToken ct = default) { Maybe(); return _inner.SendAsync(frame, ct); }
}

// An ECU that takes its time over a routine (31 …): it says "busy" a number of times before the real answer, with a quiet gap
// before each message after the first. The gap isn't slept through: a wait that's too short for it simply gets nothing.
sealed class BusyRoutines : ICanTransport
{
    private readonly ICanTransport _inner;
    private readonly int _busy, _gapMs;
    private bool _asked;
    private int _said;
    private CanFrame? _answer;
    public BusyRoutines(ICanTransport inner, int busy, int gapMs) { _inner = inner; _busy = busy; _gapMs = gapMs; }
    public string DisplayName => _inner.DisplayName;
    public Action<string>? TrafficListener { get => _inner.TrafficListener; set => _inner.TrafficListener = value; }
    public Task OpenAsync(int bitrate = 500_000, CancellationToken ct = default) => _inner.OpenAsync(bitrate, ct);
    public Task CloseAsync() => _inner.CloseAsync();
    public void ClearReceive() => _inner.ClearReceive();
    public Task SendAsync(CanFrame frame, CancellationToken ct = default)
    {
        // A routine request, whole (0n 31 …) or the first part of a longer one (10 nn 31 …).
        if (frame.Id == 0x7E0 && (frame.Data[0] < 0x10 && frame.Data[1] == 0x31 || frame.Data[0] == 0x10 && frame.Data[2] == 0x31)) { _asked = true; _answer = null; }
        return _inner.SendAsync(frame, ct);
    }
    public async Task<CanFrame?> ReceiveAsync(long timeoutMs, CancellationToken ct = default)
    {
        if (_answer == null)
        {
            var f = await _inner.ReceiveAsync(timeoutMs, ct);
            if (!_asked || f == null || (f.Data[0] & 0xF0) == 0x30) return f; // not a routine, or the go-ahead for the rest of it
            _asked = false; _said = 0; _answer = f;
        }
        if (_said > 0 && timeoutMs < _gapMs) return null;
        if (_said++ < _busy) return new CanFrame(0x7E8, new byte[] { 3, 0x7F, 0x31, 0x78, 0, 0, 0, 0 });
        var real = _answer; _answer = null;
        return real;
    }
}

// A bus with one frame on it.
sealed class OneFrame : ICanTransport
{
    private CanFrame? _frame;
    public OneFrame(CanFrame frame) { _frame = frame; }
    public string DisplayName => "one frame";
    public Action<string>? TrafficListener { get; set; }
    public Task OpenAsync(int bitrate = 500_000, CancellationToken ct = default) => Task.CompletedTask;
    public Task CloseAsync() => Task.CompletedTask;
    public void ClearReceive() { }
    public Task<CanFrame?> ReceiveAsync(long timeoutMs, CancellationToken ct = default) { var f = _frame; _frame = null; return Task.FromResult(f); }
    public Task SendAsync(CanFrame frame, CancellationToken ct = default) => Task.CompletedTask;
}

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
