using System.Net;
using System.Net.Http;
using System.Text;
using RayTuned.Core;

/// <summary>What testers rely on: the problem report, the app log, what's been proven on real cars, and the check for a newer RayTuned.</summary>
static class BetaChecks
{
    private const string Vin = "JF1VA1C60L9812345";   // made up
    private static string Temp() { var d = Path.Combine(Path.GetTempPath(), "raytuned-beta-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

    public static void Log(Action<bool, string> check)
    {
        var dir = Temp();
        try
        {
            var f = Path.Combine(dir, "app-log.txt");
            check(Journal.Tail(f, 10).Count == 0, "app log: no file is no lines, not an error");
            var t = new DateTime(2026, 12, 23, 20, 5, 7);
            Journal.Add($"Connected to {Vin} from C:\\Users\\Somebody\\Documents\\x.bin\r\nmail someone@example.com", f, t);
            var line = Journal.Tail(f, 10).Single();
            check(line.StartsWith("2026-12-23 20:05:07  Connected to") && line.Contains(" | mail"), "app log: one line for each thing, with the time");
            check(!line.Contains(Vin) && !line.Contains("Somebody") && !line.Contains("example.com"), "app log: no VIN, folder name or mail address is written down");
            for (int i = 0; i < 50; i++) Journal.Add($"line {i}", f);
            check(Journal.Tail(f, 3).Select(l => l[21..]).SequenceEqual(new[] { "line 47", "line 48", "line 49" }), "app log: the last lines come back in order");
            using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) check(Journal.Tail(f, 2).Count == 2, "app log: it can be read while something else has it open");
            var big = new string('x', 300);
            for (int i = 0; i < 900; i++) Journal.Add($"{i} {big}", f);
            check(new FileInfo(f).Length < Journal.MaxBytes + 1000 && Journal.Tail(f, 1)[0].Contains("  899 x"), "app log: it stays small, and keeps the newest");
            check(Journal.Tail(f, 5).Count == 5 && Journal.Tail(f, 5).All(l => l.StartsWith("20")), "app log: a line cut in half at the start is left out");
            Journal.Add("nowhere", Path.Combine(dir, "missing", "x.txt"));
            check(true, "app log: a folder that isn't there doesn't stop the program");
        }
        finally { Directory.Delete(dir, true); }
    }

    public static void Report(Action<bool, string> check)
    {
        var f = new ReportFacts { Version = "0.1.0", Build = "abc1234", Windows = "10.0.26300, 64-bit", Portable = true, Connection = "Not connected: no answer", Car = "2020 Subaru WRX", CalId = "LF9G002T", RomId = "4B4C9D30", Ecu = "Hitachi SH72544R, 2.5 MB", Cable = "OBDX Pro VX (COM5)", Volts = 12.64 };
        var none = Array.Empty<string>();
        var r = ProblemReport.Build(f, $"My VIN is {Vin}, mail me at a.b@example.com", new[] { "12:00  Couldn't connect" }, new[] { "12:01  Failed: C:\\Users\\Somebody\\tunes\\a.bin" }, none);
        check(r.Contains("RayTuned: 0.1.0 (abc1234), portable") && r.Contains("Calibration: LF9G002T") && r.Contains("Cable: OBDX Pro VX (COM5)") && r.Contains("Battery when it connected: 12.6 V"), "report: the version, car, cable and voltage are in it");
        check(r.Contains("Couldn't connect") && r.Contains("Failed: ~") && !r.Contains("error.txt"), "report: what happened is in it, and a part with nothing in it is left out");
        check(!r.Contains(Vin) && !r.Contains("Somebody") && !r.Contains("example.com"), "report: no VIN, folder name or mail address, not even one typed in");
        check(!r.Contains("Logging:") && !r.Contains("Open ROM:"), "report: what isn't known isn't mentioned");
        check(ProblemReport.Build(f, " ", none, none, none).Contains("(not filled in)"), "report: it says so when nothing was typed");
        check(ProblemReport.Build(f with { Simulated = true }, "", none, none, none).Contains("simulator, not a car"), "report: the simulator is never taken for a car");

        var many = Enumerable.Range(0, 3000).Select(i => $"{i:0000} " + new string('y', 60)).ToList();
        var big = ProblemReport.Build(f, new string('w', 6000), many, many, many);
        check(big.Length <= ProblemReport.MaxLength && big.Contains("2999 y") && !big.Contains("0000 y") && big.Contains("…"), $"report: a long one fits GitHub's box and keeps the newest lines ({big.Length:N0})");
        check(big.Split("==").Count(p => p.Contains("txt)")) == 3, "report: every part still has its share");

        var url = ProblemReport.FormUrl("https://github.com/x/y", f);
        check(url.StartsWith("https://github.com/x/y/issues/new?template=bug_report.yml&version=0.1.0&car=2020%20Subaru%20WRX%2C%20LF9G002T&cable=OBDX%20Pro%20VX%20%28COM5%29"), "report: GitHub's form opens with the version, car and cable filled in");
        check(!ProblemReport.FormUrl("https://github.com/x/y", f with { Simulated = true }).Contains("&car="), "report: the simulator's car isn't filled in as a real one");
        check(!ProblemReport.FormUrl("https://github.com/x/y", f with { Car = Vin }).Contains(Vin), "report: a VIN can't get into the address");
    }

    public static void Proof(Action<bool, string> check)
    {
        var wrx = CalFamily.For("LF9G002T")!;
        check(Proven.ReadNote(wrx) == null && Proven.ReadNote(wrx, wrx.Layout) == null, "proven: a 2019–2021 WRX's ECU has been read in a real car");
        var others = CalFamily.All.Where(f => f.CanRead && f.Layout != RomLayout.Wrx2_5Mb).ToList();
        check(others.Select(f => f.Layout).Distinct().Count() == 6 && others.All(f => Proven.ReadNote(f)!.Contains($"this kind of ECU ({f.Layout.Name}) in a real car yet")), "proven: every other kind says it hasn't been read, by name");
        check(Proven.WriteNote(wrx) == null && others.All(f => Proven.WriteNote(f)!.Contains(f.Layout.Name)), "proven: a 2019–2021 WRX's ECU has been written in a real car, and every other kind says it hasn't");
        var same = CalFamily.All.Where(f => f != wrx && f.Layout == wrx.Layout).ToList();
        check(same.Count == 3 && same.All(f => Proven.ReadNote(f)!.Contains($"hasn't read a real car of this kind yet ({f.Cars})") && Proven.WriteNote(f)!.Contains($"hasn't written to a real car of this kind yet ({f.Cars})")), "proven: an Ascent, Legacy XT or Outback XT isn't taken for proven because a WRX has the same chip");
        check(Proven.ReadNote(null) != null && Proven.WriteNote(null) != null && Proven.WriteNote(null, RomLayout.Sh72531)!.Contains("SH72531"), "proven: an ECU that isn't recognized isn't taken for a proven one");
        check(CalFamily.All.All(f => Proven.WriteNote(f, null, Array.Empty<CalFamily>())!.Contains("a real car yet, on any model")), "proven: with nothing written yet, every kind says so");
        check(CalFamily.All.Where(f => f != wrx).All(f => Proven.WriteNote(f, null, new[] { wrx }) is { } n && !n.Contains("any model")), "proven: once one kind is written, only the others still warn");
        // The page testers read has to say the same as the program.
        var page = Repo() is { } root ? File.ReadAllText(Path.Combine(root, "docs", "supported-cars.md")) : null;
        var writing = page?.Split('\n').FirstOrDefault(l => l.StartsWith("| Writing the ECU |"));
        check(writing != null && writing.Contains("**Worked on a real 2020 WRX.**") == Proven.Written.Contains(wrx) && writing.Contains("on any model") == (Proven.Written.Count == 0), "proven: the documentation agrees about writing");
    }

    private static string? Repo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "docs", "supported-cars.md"))) return d.FullName;
        return null;
    }

    private sealed class Fake : HttpMessageHandler
    {
        public string Json = "[]";
        public HttpStatusCode Code = HttpStatusCode.OK;
        public HttpRequestMessage? Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { Asked = r; return Task.FromResult(new HttpResponseMessage(Code) { Content = new StringContent(Json, Encoding.UTF8, "application/json") }); }
    }

    public static void Updates(Action<bool, string> check)
    {
        static string R(string tag, bool draft = false, bool beta = false, string file = "RayTuned-portable.zip") => $"{{\"tag_name\":\"{tag}\",\"draft\":{(draft ? "true" : "false")},\"prerelease\":{(beta ? "true" : "false")},\"html_url\":\"https://example.invalid/\",\"assets\":[{(file.Length > 0 ? $"{{\"name\":\"{file}\"}}" : "")}]}}";
        string? N(string current, params string[] releases) => AppUpdates.Newest("[" + string.Join(",", releases) + "]", current);
        check(N("0.1.0") == null && N("0.1.0", R("v0.1.0")) == null && N("0.2.0", R("v0.1.9")) == null, "updates: no releases, the same one or an older one is nothing to say");
        check(N("0.1.0", R("v0.1.1", beta: true)) == "0.1.1", "updates: a beta counts");
        check(N("0.1.9", R("v0.1.10"), R("v0.1.2")) == "0.1.10", "updates: 0.1.10 is newer than 0.1.9, whatever the order");
        check(N("0.1.0", R("v0.2.0", draft: true)) == null && N("0.1.0", R("v0.2.0", file: "")) == null && N("0.1.0", R("v0.2.0", file: "notes.txt")) == null, "updates: a draft, or one with nothing to download, doesn't count");
        check(N("0.1.0", R("nightly"), R("v1.2"), R("v0.3.0-<b>"), "5", "{}", "{\"tag_name\":7}") == null && AppUpdates.Newest("{\"message\":\"x\"}", "0.1.0") == null, "updates: anything that isn't a plain version is ignored");
        check(AppUpdates.IsNewer("0.1.1", "0.1.0") && !AppUpdates.IsNewer("0.1.0", "0.1.0") && !AppUpdates.IsNewer(null, "0.1.0") && !AppUpdates.IsNewer("x", "0.1.0"), "updates: a kept notice goes away once that version runs");

        var net = new Fake { Json = "[" + R("v0.1.1") + "]" }; using var client = new HttpClient(net);
        check(AppUpdates.NewerAsync("0.1.0", client).GetAwaiter().GetResult() == "0.1.1", "updates: GitHub's list is read");
        check(net.Asked!.RequestUri!.ToString().StartsWith("https://api.github.com/repos/RayTheSavage/RayTunedWindowsApp/releases") && net.Asked.Headers.UserAgent.ToString() == "RayTuned-desktop" && net.Asked.Content == null, "updates: it asks for the public list and sends nothing about the user");
        net.Code = HttpStatusCode.Forbidden;
        bool threw = false; try { AppUpdates.NewerAsync("0.1.0", client).GetAwaiter().GetResult(); } catch (HttpRequestException) { threw = true; }
        check(threw, "updates: a refusal is an error for the caller, not \"up to date\"");
    }

    public static void VinInLogs(Action<bool, string> check)
    {
        var dir = Temp();
        try
        {
            var rpm = StandardParams.Get("rpm")!;
            var w = new DataLogger(dir).Start(new[] { rpm }, new EcuInfo("Test", Vin, "4B4C9D30", null, new HashSet<int>(), "LF9G002T"), "t");
            w.Write(new LogSample(0, new Dictionary<string, double> { ["rpm"] = 1000 }));
            w.Close();
            var csv = Directory.GetFiles(dir, "*.csv").Single();
            LogMeta.SaveMarkers(csv, new[] { new LogMarker(0, "here", false) });
            var all = string.Join("\n", Directory.GetFiles(dir).Select(File.ReadAllText));
            check(!all.Contains(Vin) && !all.Contains(Vin[..11]) && LogMeta.ForCsv(csv)!.VinEnd == "812345", "logs: only the end of the VIN is saved, with markers too");
            check(LogMeta.Parse($"{{\"vehicle\":{{\"vin\":\"{Vin}\"}}}}")!.VinEnd == "812345", "logs: one from the phone app, with the whole VIN, still opens");
            check(LogMeta.Parse("{\"vehicle\":{\"vin\":null}}")!.VinEnd == null && LogMeta.EndOf("123") == null && LogMeta.EndOf(null) == null, "logs: no VIN is no VIN");
        }
        finally { Directory.Delete(dir, true); }
    }
}
