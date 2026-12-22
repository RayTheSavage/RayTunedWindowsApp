using System.Net;
using System.Net.Http;
using System.Text;
using RayTuned.Core;

/// <summary>The history kept for each car, and the check for newer definitions.</summary>
static class HistoryChecks
{
    private static string Temp() { var d = Path.Combine(Path.GetTempPath(), "raytuned-history-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

    public static void Store(Action<bool, string> check)
    {
        var dir = Temp();
        try
        {
            var stock = SimulatedRom.Stock(); var id = RomLayout.For(stock)!.CalId(stock);
            byte[] V(byte b) { var r = (byte[])stock.Clone(); r[0x80000] = b; return r; }
            var day = new DateTime(2026, 12, 1, 9, 0, 0);
            var h = new TuneHistory(dir);
            check(h.Cars().Count == 0 && h.Problem == null, "history: starts empty");

            // Saved with no car, then written to one: they belong together.
            var s1 = h.Add(HistoryKind.Saved, V(1), @"C:\t\a.bin", when: day)!;
            check(h.Cars().Single() is { Key: var k } && k == "cal:" + id && s1.CalId == id, "history: a tune with no car goes by its calibration");
            check(h.Add(HistoryKind.Saved, V(1), @"C:\t\a.bin", when: day.AddMinutes(1))!.Id == s1.Id && h.Cars()[0].Entries.Count == 1, "history: saving the same thing twice is one entry");
            h.Add(HistoryKind.Saved, V(1), @"C:\t\a.bin", note: "first try", when: day.AddMinutes(1));
            check(s1.Note == "first try", "history: unless there's a note, which is added to it");
            var r1 = h.Add(HistoryKind.Read, stock, "backup.bin", "2020 Subaru WRX", "JF1VA1C60L9812345", when: day.AddHours(1))!;
            var w1 = h.Add(HistoryKind.Written, V(1), "a.bin", "2020 Subaru WRX", "JF1VA1C60L9812345", when: day.AddHours(2))!;
            var s2 = h.Add(HistoryKind.Saved, V(2), @"C:\t\a.bin", when: day.AddDays(1))!;
            var car = h.Cars().Single();
            check(car.Name == "2020 Subaru WRX, VIN ending 812345" && car.Entries.Select(e => e.Id).SequenceEqual(new[] { s2.Id, w1.Id, r1.Id, s1.Id }), "history: they join the car once there is one, latest first");
            check(!File.ReadAllText(Path.Combine(dir, "history.json")).Contains("JF1VA"), "history: only the end of the VIN is kept");
            check(h.Before(w1)?.Id == r1.Id && h.Before(s2)?.Id == s1.Id && h.Before(r1) == null, "history: a write is compared with what was on the car, a save with the save before");
            var f1 = h.Add(HistoryKind.Failed, V(2), "a.bin", "2020 Subaru WRX", "JF1VA1C60L9812345", note: "the cable came out", when: day.AddDays(2))!;
            var w2 = h.Add(HistoryKind.Written, V(2), "a.bin", "2020 Subaru WRX", "JF1VA1C60L9812345", when: day.AddDays(2).AddHours(1))!;
            check(h.Before(w2)?.Id == w1.Id, "history: a failed write doesn't count as being on the car");

            // A second car of the same calibration: a save with no car can't be put with either.
            h.Add(HistoryKind.Written, V(3), "b.bin", "2020 Subaru WRX", "JF1VA1C60L9899999", when: day.AddDays(3));
            check(h.Cars().Count == 3 && h.Cars().Any(c => c.Key == "cal:" + id && c.Entries.Count == 2), "history: with two such cars, a save with no car stands alone");
            h.Add(HistoryKind.Written, V(4), "sim.bin", "2016 Subaru WRX", "JF1VA1A60G9812345", simulated: true, when: day.AddDays(9));
            check(h.Cars()[^1] is { Key: "sim", Entries.Count: 1 }, "history: the simulator is kept apart, and last");

            // All of it survives a restart, ROMs included.
            h.SetNote(w2, "  runs great \n");
            var again = new TuneHistory(dir);
            var back = again.Cars().SelectMany(c => c.Entries).Single(e => e.Id == w2.Id);
            check(back is { Note: "runs great", Kind: HistoryKind.Written, VinEnd: "812345" } && back.When == w2.When && again.Rom(back)!.SequenceEqual(V(2)), "history: a restart brings it all back, the ROM byte for byte");
            check(again.Cars().SelectMany(c => c.Entries).Single(e => e.Id == f1.Id).Note == "the cable came out", "history: a failed write keeps its reason");

            // Two entries can share a copy, so it goes only with the last of them.
            int copies = Directory.GetFiles(dir, "*.gz").Length;
            again.Remove(again.Cars().SelectMany(c => c.Entries).Single(e => e.Id == w2.Id));
            check(Directory.GetFiles(dir, "*.gz").Length == copies && again.Rom(back) != null, "history: removing one of two entries keeps the copy they share");
            again.Remove(again.Cars().SelectMany(c => c.Entries).Single(e => e.Id == r1.Id));
            check(Directory.GetFiles(dir, "*.gz").Length == copies - 1, "history: removing the only one deletes its copy");

            var bad = Directory.GetFiles(dir, "*.gz")[0];
            var hit = again.Cars().SelectMany(c => c.Entries).First(e => bad.Contains(e.Sha));
            var z = File.ReadAllBytes(bad); z[z.Length / 2] ^= 0x55; File.WriteAllBytes(bad, z);
            check(again.Rom(hit) == null, "history: a damaged copy is refused, not opened");
            File.Delete(bad);
            check(again.Rom(hit) == null, "history: so is a missing one");

            File.WriteAllText(Path.Combine(dir, "history.json"), "{ not json");
            var broken = new TuneHistory(dir);
            check(broken.Problem != null && broken.Cars().Count == 0 && Directory.GetFiles(dir, "history-unreadable-*.json").Length == 1, "history: a broken list is put aside and said so");

            // A folder that can't be written must never stop a save or a write.
            var blocked = Path.Combine(dir, "blocked"); File.WriteAllText(blocked, "");
            var none = new TuneHistory(blocked);
            check(none.Add(HistoryKind.Written, stock, "a.bin") == null && none.Problem != null, "history: a disk that can't be written is reported, not thrown");
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>What changed, from a real ROM and its definition.</summary>
    public static void Changes(Action<bool, string> check, byte[] rom, ResolvedDefinition def, string table)
    {
        var dir = Temp();
        try
        {
            var stock = new StockStore(Path.Combine(dir, "stock"));
            stock.Remember(rom);
            byte[] Tune(int cells) { var d = new TuneDocument("", rom, def, stock); var t = d.Table(table)!; var v = d.Values(t); d.SetValues(t, Enumerable.Range(0, cells).Select(i => (i, v[i] + 2)).ToList(), "x"); return d.BuildTune(); }
            var h = new TuneHistory(Path.Combine(dir, "h"));
            var t0 = new DateTime(2026, 12, 1);
            var a = h.Add(HistoryKind.Saved, Tune(3), "a.bin", when: t0)!;
            var b = h.Add(HistoryKind.Saved, Tune(5), "a.bin", when: t0.AddDays(1))!;
            var s = h.Add(HistoryKind.Written, rom, "stock.bin", when: t0.AddDays(2))!;
            foreach (var e in new[] { a, b, s }) h.WorkOut(e, _ => def, stock);
            check(a.Against == "the factory ROM" && a.Changes is { Count: 1 } x && x[0].Table == table && x[0].Cells == 3 && x[0].Largest > 0, "history: the first tune is compared with the factory ROM");
            check(b.Against!.StartsWith("the save before it, 1 Dec 2026") && b.Changes is { Count: 1 } y && y[0].Cells == 2, "history: the next one shows only what's new in it");
            check(s.Changes is { Count: 0 }, "history: the factory ROM itself has no changes");
            check(new TuneHistory(Path.Combine(dir, "h")).Cars()[0].Entries.Count(e => e.Changes != null) == 3, "history: what changed is worked out once and kept");
            var other = h.Add(HistoryKind.Saved, Tune(6), "c.bin", when: t0.AddDays(3))!;
            h.WorkOut(other, _ => null, stock);
            check(other.Changes == null, "history: no definition, no guess");
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class Fake : HttpMessageHandler
    {
        public Dictionary<string, string> Sha = new() { ["FA20DIT_RomRaider.xml"] = "a1", ["H4NA_RomRaider.xml"] = "b1", ["DIT_Logger_SUBUDS.xml"] = "c1", ["H4NA_Logger_SUBUDS.xml"] = "d1" };
        public List<string> Asked = new();
        public bool Offline;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            if (Offline) throw new HttpRequestException("no network");
            var u = r.RequestUri!.ToString(); Asked.Add(u);
            bool na = u.Contains("h4na"), log = u.EndsWith("/logger");
            var items = Sha.Where(f => f.Key.StartsWith("H4NA") == na && f.Key.Contains("Logger") == log).Select(f => $"{{\"type\":\"file\",\"name\":\"{f.Key}\",\"sha\":\"{f.Value}\",\"download_url\":\"https://example.invalid/{f.Key}\"}}").Append("{\"type\":\"file\",\"name\":\"README.md\",\"sha\":\"zz\",\"download_url\":\"https://example.invalid/r\"}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[" + string.Join(",", items) + "]", Encoding.UTF8, "application/json") });
        }
    }

    public static void Newer(Action<bool, string> check)
    {
        var dir = Temp();
        try
        {
            string defs = Path.Combine(dir, "d"), logs = Path.Combine(dir, "l"); Directory.CreateDirectory(defs); Directory.CreateDirectory(logs);
            var net = new Fake(); using var client = new HttpClient(net);
            IReadOnlyList<string> Ask() => DefinitionsDownloader.NewerAsync(defs, logs, client).GetAwaiter().GetResult();
            check(Ask().Count == 4 && net.Asked.Count == 4 && net.Asked.All(u => u.StartsWith("https://api.github.com/repos/Jengacat/")), "definitions: a set from before versions were kept counts as old, and only the four lists are read");
            File.WriteAllText(Path.Combine(defs, "versions.json"), "{\"FA20DIT_RomRaider.xml\":\"a1\",\"H4NA_RomRaider.xml\":\"b1\"}");
            File.WriteAllText(Path.Combine(logs, "versions.json"), "{\"DIT_Logger_SUBUDS.xml\":\"c1\",\"H4NA_Logger_SUBUDS.xml\":\"d1\"}");
            check(Ask().Count == 0, "definitions: nothing to say when they're the same");
            net.Sha["H4NA_RomRaider.xml"] = "b2"; net.Sha["FB16DIT_RomRaider.xml"] = "e1";
            check(Ask().OrderBy(x => x).SequenceEqual(new[] { "FB16DIT_RomRaider.xml", "H4NA_RomRaider.xml" }), "definitions: a changed file and a new one are found");
            net.Offline = true;
            bool threw = false; try { Ask(); } catch (HttpRequestException) { threw = true; }
            check(threw, "definitions: offline is an error for the caller to ignore, not \"up to date\"");
        }
        finally { Directory.Delete(dir, true); }
    }
}
