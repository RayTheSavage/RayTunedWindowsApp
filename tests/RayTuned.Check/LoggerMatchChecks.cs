using System.Text.RegularExpressions;
using RayTuned.Core;

/// <summary>Which car's addresses get logged. A wrong one shows wrong knock and timing, and nothing on screen would give it away.</summary>
static class LoggerMatchChecks
{
    private static long At(LogParam p) => ((ParamSource.SubUds)p.Source).Address;
    private static string Low(string id, int take) => id[..6] + ((Convert.ToInt32(id[6..], 16) - take) & 0xFFFF).ToString("X4");

    /// <summary>The ways a tune can change an ID: the one seen on a car (80 less), the last byte only, and that with the digit before it cleared.</summary>
    private static readonly (string Name, Func<string, string> Make)[] Tunes =
        { ("80 less", i => Low(i, 0x80)), ("last byte", i => i[..8] + "87"), ("two bytes", i => i[..7] + "087") };

    public static void Run(Action<bool, string> check, IEnumerable<string> roms)
    {
        var defs = SubUdsDef.LoadEmbedded();
        var ids = defs.SelectMany(d => d.Addresses.Keys).Distinct().ToList();
        var stock = ids.ToDictionary(i => i, i => defs.Where(d => d.Addresses.ContainsKey(i)).GroupBy(d => d.Id).ToDictionary(g => "subuds_" + g.Key, g => g.First().Addresses[i].Address));
        // Everything the car would log is that car's own, and nothing is left out.
        bool Right(string id, List<LogParam> got) => got.Count == stock[id].Count && got.All(p => stock[id].TryGetValue(p.Id, out var a) && a == At(p));

        check(ids.Count > 700 && ids.All(i => i.EndsWith("07")), $"logger match: {ids.Count} stock ECU IDs, all ending in 07");
        check(ids.All(i => EcuMatch.Find(defs, i, null).Kind == EcuMatchKind.Exact && Right(i, SubUdsDef.ForEcu(defs, i))), "logger match: every listed ECU ID gets exactly its own addresses");

        var known = EcuIds.Calibrations.Where(c => c.Value.Length > 0 && stock.ContainsKey(c.Value)).ToList();
        check(known.Count > 400 && known.Select(c => c.Value).Distinct().Count() == known.Count, $"logger match: {known.Count} calibrations have a listed ECU ID, each its own");
        check(EcuIds.Calibrations.ContainsKey("LF9C000A") && EcuIds.Calibrations.ContainsKey("LF9C000a"), "logger match: calibrations that differ only in capitals stay apart");
        foreach (var (name, make) in Tunes)
        {
            var bad = known.Where(c => EcuMatch.Find(defs, make(c.Value), c.Key).Kind != EcuMatchKind.Calibration || !Right(c.Value, SubUdsDef.ForEcu(defs, make(c.Value), c.Key))).Select(c => c.Key).ToList();
            check(bad.Count == 0, $"logger match: tuned ({name}), all {known.Count} known calibrations keep their own addresses{(bad.Count > 0 ? ", but not " + string.Join(", ", bad.Take(5)) : "")}");
        }

        // Turbo calibrations whose own ID isn't known. Any of the unclaimed IDs can be theirs, so try them all: right, or nothing.
        var claimed = known.Select(c => c.Value).ToHashSet();
        var open = ids.Where(i => !claimed.Contains(i) && EcuIds.All.Contains(i)).ToList();
        var cal = EcuIds.Calibrations.First(c => c.Value == "").Key;
        foreach (var (name, make) in Tunes)
        {
            int same = 0, unsure = 0, wrong = 0;
            foreach (var i in open)
            {
                var got = SubUdsDef.ForEcu(defs, make(i), cal);
                if (got.Count == 0) unsure++; else if (Right(i, got)) same++; else wrong++;
            }
            check(wrong == 0 && same > open.Count / 3, $"logger match: tuned ({name}), ID not known: {same} of {open.Count} matched, {unsure} left on standard OBD-II, {wrong} wrong");
        }

        // The ID isn't in the file: an ECU newer than the definitions, or an old file. This is what used to log another car's knock.
        int leaks = 0, tried = 0;
        var owner = known.ToDictionary(c => c.Value, c => c.Key);
        foreach (var i in ids)
        {
            var without = defs.Select(d => !d.Addresses.ContainsKey(i) ? d : new SubUdsParamDef
            {
                Id = d.Id, Name = d.Name, Units = d.Units, Expr = d.Expr, StorageType = d.StorageType, Format = d.Format, LittleEndian = d.LittleEndian,
                Addresses = d.Addresses.Where(a => a.Key != i).ToDictionary(a => a.Key, a => a.Value),
            }).ToList();
            var c = owner.GetValueOrDefault(i, cal);
            tried++;
            if (EcuMatch.Find(without, i, c).Kind != EcuMatchKind.None) leaks++;
            else if (EcuIds.All.Contains(i) && EcuMatch.Find(without, Tunes[0].Make(i), c).Found) leaks++;
        }
        check(tried == ids.Count && leaks == 0, $"logger match: an ID missing from the file is never matched to a similar one ({tried} tried, {leaks} matched)");

        check(ids.All(i => !EcuMatch.Find(defs, Tunes[0].Make(i), null).Found && EcuMatch.Find(defs, Tunes[0].Make(i), "ZZ9Z999Z").Kind == EcuMatchKind.Unsure), "logger match: a tuned ID with no calibration, or one nobody knows, isn't guessed");
        check(EcuMatch.Find(defs, "CD29B07087", "LF75300H").Kind == EcuMatchKind.Unsure, "logger match: an ID and a calibration from different ROMs match nothing");
        check(EcuMatch.Find(defs, null, "LF9G002T") is { Kind: EcuMatchKind.Calibration, EcuId: "CD29B07107" } && !EcuMatch.Find(defs, null, null).Found, "logger match: an ECU that gives no ID is matched by its calibration");
        check(EcuMatch.Find(defs, "A929703007", "ZA1JF00C").Kind == EcuMatchKind.None && EcuMatch.Find(defs, "BD29605007", "ZA1JN10D").Kind == EcuMatchKind.None, "logger match: two US BRZ calibrations that aren't listed get standard OBD-II, not a neighbour's addresses");
        var mine = SubUdsDef.ForEcu(defs, "CD29B07087", "LF9G002T");
        check(mine.Count >= 70 && Right("CD29B07107", mine) && Right("CD29B07207", mine), $"logger match: the tuned 2020 WRX logs its own {mine.Count} values, as before");
        check(EcuMatch.Find(defs, "CD29B07087", "LF9G002T") is { Note.Length: > 0 } m && m.Explain.Contains("CD29B07107") && EcuMatch.Find(defs, "CD29B07107", "LF9G002T").Note == ""
              && EcuMatch.Find(defs, "A929703087", "ZA1JF00C").WhyStandard.Contains("tune changed"), "logger match: the screen says when a car was matched another way, and why it wasn't");

        check(EcuMatch.Find(defs, "A669B07007", "LF75301K").Kind == EcuMatchKind.Exact && EcuMatch.Find(defs, "A669B06F87", "LF75301K") is { Kind: EcuMatchKind.Calibration, EcuId: "A669B07007" }, "logger match: a 2016 WRX from Singapore, stock and tuned");

        // Without a match in the logger file, target boost and wastegate duty come from our own table. The two have to agree.
        long? Listed(string cal, string id) => defs.Where(d => d.Id == id && d.Addresses.ContainsKey(EcuIds.ForCalibration(cal)!)).Select(d => (long?)d.Addresses[EcuIds.ForCalibration(cal)!].Address).FirstOrDefault();
        var apart = SsmAddressBook.BoostCalibrations.Where(c => (0xFF000000L | SsmAddressBook.Address(null, "targetBoost", c)!.Value) != Listed(c, "E6")
            || (0xFF000000L | SsmAddressBook.Address(null, "wgdc", c)!.Value) != Listed(c, "L13")).ToList();
        check(SsmAddressBook.BoostCalibrations.Count >= 13 && apart.Count == 0, $"logger match: our own boost addresses are the logger file's, on {SsmAddressBook.BoostCalibrations.Count} calibrations{(apart.Count > 0 ? ", but not " + string.Join(", ", apart) : "")}");

        // Each stock ROM holds its own ID after the same few bytes. It has to be the table's.
        int read = 0; var off = new List<string>();
        foreach (var f in roms)
        {
            if (new FileInfo(f).Length is not (0x140000 or 0x200000 or 0x280000)) continue;
            var b = File.ReadAllBytes(f);
            var called = Path.GetFileName(f) is { Length: > 8 } n && EcuIds.Calibrations.ContainsKey(n[..8]) && b.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(n[..8])) >= 0 ? n[..8] : null;
            var name = called ?? Regex.Match(System.Text.Encoding.Latin1.GetString(b), @"ZA1J[A-Z0-9]{4}|(?<![A-Z0-9])L[FVTG][0-9A-Z]{2}[0-9A-F][0-9]{2}[A-Za-z](?![A-Za-z0-9])").Value;
            if (EcuIds.ForCalibration(name) is not { Length: > 0 } id) continue;
            read++;
            if (b.AsSpan().IndexOf(Convert.FromHexString(id)) < 0) off.Add(name);
        }
        if (read == 0) Console.WriteLine("SKIP  no stock ROMs to check the ECU IDs against");
        else check(off.Count == 0, $"logger match: {read} stock ROMs hold the ECU ID the table gives them{(off.Count > 0 ? ", but not " + string.Join(", ", off) : "")}");
    }
}
