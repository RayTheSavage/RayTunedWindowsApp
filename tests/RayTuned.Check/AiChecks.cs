using System.Globalization;
using System.Text;
using System.Text.Json;
using RayTuned.Core;

/// <summary>The AI helper: the verdict on a log, the limits on changes, the tools, and the line to an AI app.</summary>
static class AiChecks
{
    private static string N(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
    private static readonly double[] Rpm = { 2000, 2400, 2800, 3200, 3600, 4000, 4400, 4800, 5200, 5600, 6000, 6400 };
    private static readonly double[] Load = { 1.0, 1.5, 2.0, 2.2, 2.4, 2.6, 2.8, 3.0 };
    private static readonly double[] Volts = Enumerable.Range(0, 40).Select(i => Math.Round(1 + i * 0.1, 1)).ToArray();

    // ------------------------------------------------------------ logs

    private const string Head = "Time (msec),Engine Speed (rpm),Accelerator Pedal (%),Boost (psi),Target Boost (psi),A/F Sensor Lambda (lambda),Feedback Knock (degrees),Fine Learning Knock (degrees),Dynamic Advance Multiplier (multiplier),Calculated Load (g/rev),Ignition Timing (degrees),Coolant Temp (F),Intake Air Temp (F),MAF Voltage (V),AF Correction #1 (%),AF Learning #1 (%)";

    private sealed record Drive
    {
        public int Pulls = 3;
        public double FromRpm = 3000, ToRpm = 6400, Coolant = 195, Lambda = 0.76, Under = 0.5, Trim, Dam = 1;
        /// <summary>Feedback and fine learning knock correction for a pull and an engine speed.</summary>
        public Func<int, double, double> Fbkc = (_, _) => 0, Flkc = (_, _) => 0;
        public Func<double, double> Target = _ => 18;
    }

    /// <summary>A drive: steady cruising through the MAF's low voltages, then full-throttle pulls with a rest between them.</summary>
    private static LoggedData Log(Drive d, string dam = "Dynamic Advance Multiplier (multiplier)")
    {
        var l = new List<string> { Head.Replace("Dynamic Advance Multiplier (multiplier)", dam) };
        int t = 0;
        void Row(double rpm, double pedal, double boost, double target, double lambda, double fb, double fl, double load, double volts, double trim) =>
            l.Add($"{t += 50},{string.Join(",", new[] { rpm, pedal, boost, target, lambda, fb, fl, d.Dam, load, pedal > 90 ? 14 : 30, d.Coolant, 80, volts, trim, 0 }.Select(N))}");
        for (int i = 0; i < 1600; i++) Row(2200, 18, -6, 0, 1, 0, 0, 0.6, 1.2 + i / 1600.0 * 1.2, d.Trim);
        for (int p = 0; p < d.Pulls; p++)
        {
            for (int i = 0; i < 40; i++) Row(d.FromRpm, 100, d.Target(d.FromRpm) * i / 40, d.Target(d.FromRpm), Math.Max(0.76, 1 - 0.24 * i / 16), d.Fbkc(p, d.FromRpm), d.Flkc(p, d.FromRpm), 1.6 + 0.9 * i / 40, 3.8, 0);
            for (int i = 0; i < 80; i++)
            {
                double rpm = d.FromRpm + (d.ToRpm - d.FromRpm) * i / 80;
                Row(rpm, 100, d.Target(rpm) - d.Under, d.Target(rpm), d.Lambda, d.Fbkc(p, rpm), d.Flkc(p, rpm), 2.5, 4.2, 0);
            }
            for (int i = 0; i < 80; i++) Row(3000, 5, -8, 0, 1, 0, 0, 0.4, 1.4, d.Trim);
        }
        return LoggedData.Parse(l);
    }

    private static double At(double rpm, double spot, double by, double wide = 60) => Math.Abs(rpm - spot) < wide ? by : 0;

    public static void Verdicts(Action<bool, string> check)
    {
        LogVerdict Of(Drive d) => LogVerdict.Of(Log(d));
        var good = Of(new());
        check(good is { Call: LogCall.Clean, CleanPulls: 3, Bad: false } && good.Reasons.Count == 0, $"verdict: three clean pulls are clean ({good.Title}; {string.Join(" ", good.Reasons)})");
        check(Of(new() { Pulls = 2 }) is { Call: LogCall.NeedMorePulls, CleanPulls: 2 }, "verdict: two aren't enough");
        check(Of(new() { Pulls = 0 }) is { Call: LogCall.CantTell }, "verdict: no full throttle says nothing");
        check(Of(new() { Coolant = 150 }) is { Call: LogCall.NeedMorePulls, CleanPulls: 0 } cold && cold.Pulls[0].Why.Contains("coolant"), "verdict: cold pulls don't count");
        var hard = Of(new() { Fbkc = (p, r) => p == 1 ? At(r, 4400, -2.81) : 0 });
        check(hard.Call == LogCall.Stop && hard.Knock.Count == 1 && hard.CleanPulls == 2 && hard.Reasons[0].Contains("-2.8°"), "verdict: -2.8° means stop, counted once");
        check(Of(new() { Fbkc = (p, r) => p == 1 ? At(r, 4400, -2.11) : 0 }).Call == LogCall.FixFirst, "verdict: one -2.1° has to be fixed");
        check(Of(new() { Fbkc = (p, r) => p == 1 ? At(r, 4400, -1.41) : 0 }) is { Call: LogCall.NeedMorePulls, CleanPulls: 2, Reasons.Count: 1 }, "verdict: one -1.4° only costs its pull");
        check(Of(new() { Fbkc = (p, r) => p < 2 ? At(r, 4400, -1.41) : 0 }).Call == LogCall.FixFirst, "verdict: -1.4° at the same rpm twice is knock");
        check(Of(new() { Fbkc = (p, r) => p == 0 ? At(r, 3600, -1.41) : p == 1 ? At(r, 5400, -1.41) : 0 }).Call == LogCall.NeedMorePulls, "verdict: -1.4° at two far-apart speeds isn't");
        check(Of(new() { Flkc = (_, r) => At(r, 4400, -2.81, 200) }).Call == LogCall.Stop, "verdict: a learned correction counts as well");
        check(Of(new() { Dam = 0.75 }) is { Call: LogCall.Stop } dam && dam.Reasons.Any(r => r.Contains("DAM")), "verdict: DAM below 1 at the end means stop");
        // A BRZ, FR-S or 86 logs it as IAM, with or without a unit behind it, and then that's what everything about the log says.
        foreach (var (name, word) in new[] { ("Knock Learning (IAM) (multiplier)", "IAM"), ("Knock Learning (IAM)", "IAM"), ("IAM (multiplier)", "IAM"), ("Knock Learning (DAM) (multiplier)", "DAM"), ("Knock Learning (DAM)", "DAM"), ("Dynamic Advance Multiplier (multiplier)", "DAM") })
        {
            var log = Log(new() { Dam = 0.75 }, name);
            string other = word == "IAM" ? "DAM" : "IAM";
            var report = LogAnalyzer.Analyze(log);
            string all = string.Join(" ", LogVerdict.Of(log).Reasons.Concat(LogVerdict.Of(log).Pulls.Select(p => p.Why)).Concat(report.Checks.Select(c => c.Name + " " + c.Note)).Concat(report.Insights.Select(i => i.Title + " " + i.Detail)));
            check(log.DamWord == word && all.Contains($"{word} ended the log at 0.75") && all.Contains($"{word} was below 1.00") && all.Contains($"{word} is below 1.00") && !all.Contains(other), $"a log with \"{name}\" is told about {word}");
        }
        check(Of(new() { Lambda = 0.87 }).Call == LogCall.Stop && Of(new() { Lambda = 0.82 }).Call == LogCall.FixFirst, "verdict: lean at full throttle");
        check(Of(new() { Under = -4.5 }).Call == LogCall.Stop && Of(new() { Under = -2.5 }).Call == LogCall.FixFirst && Of(new() { Under = -1 }).Call == LogCall.Clean, "verdict: boost over target");
        // Too low and short to be a pull, and the worst place to knock.
        var low = Of(new() { Pulls = 1, FromRpm = 2300, ToRpm = 2600, Fbkc = (_, r) => At(r, 2400, -2.81) });
        check(low.Call == LogCall.Stop && low.Pulls.Count == 0, "verdict: knock at low rpm counts though it isn't a pull");
        var bare = LoggedData.Parse(Enumerable.Range(0, 200).Select(i => $"{i * 50},{3000 + i * 15},100").Prepend("Time (msec),Engine Speed (rpm),Accelerator Pedal (%)").ToList());
        check(LogVerdict.Of(bare) is { Call: LogCall.CantTell } b && b.Missing.Contains("DAM"), "verdict: without knock channels it can't say");
        check(LogVerdict.TimeOf(@"C:\x\raytuned_2026-12-21_23-19-08.csv") == new DateTime(2026, 12, 21, 23, 19, 8), "verdict: a log's time comes from its name");

        // The log check doesn't take the first moment of a pull, or the end of one, for a fault.
        var calm = LogAnalyzer.Analyze(Log(new()));
        check(!calm.Insights.Any(i => i.Severity is InsightSeverity.Caution or InsightSeverity.Warning), $"log check: flooring it and lifting aren't faults ({string.Join("; ", calm.Insights.Select(i => i.Title))})");
    }

    // ------------------------------------------------------------ a pretend 2020 WRX

    private const string CalId = "LF9J001E";
    private const int CalAt = 0x3B807;

    private static ResolvedDefinition Definition(string model = "WRX", string submodel = "2.0 DIT", int year = 2020)
    {
        const string rpm = """<scaling units="RPM" expression="x*0.1953125" to_byte="x/0.1953125" format="0"/>""", load = """<scaling units="g/rev" expression="x/1000" to_byte="x*1000" format="0.00"/>""";
        const string deg = """<scaling units="degrees" expression="x*0.3515625-20" to_byte="(x+20)/0.3515625" format="0.0"/>""", duty = """<scaling units="WGDC %" expression="x/256" to_byte="x*256" format="0.0"/>""";
        const string psi = """<scaling units="psi (gauge)" expression="((x+3404)/256-101.325)*0.1450377" to_byte="(x/0.1450377+101.325)*256-3404" format="0.00"/>""", afr = """<scaling units="AFR (gasoline)" expression="x/1000" to_byte="x*1000" format="0.00"/>""";
        const string gps = """<scaling units="g/s" expression="x/100" to_byte="x*100" format="0.00"/>""", torque = """<scaling units="ft-lb" expression="x/10" to_byte="x*10" format="0"/>""", none = """<scaling units="gain" expression="x/1000" to_byte="x*1000" format="0.000"/>""";
        string Y(string name, string s, int at) => $"""<table type="Y Axis" name="{name}" storagetype="uint16" endian="big" storageaddress="0x{at:x}">{s}</table>""";
        string X(string name, string s, int at) => $"""<table type="X Axis" name="{name}" storagetype="uint16" endian="big" storageaddress="0x{at:x}">{s}</table>""";
        string Three(string name, string type, string s, int at, string x, int cols) => $"""<table type="3D" name="{name}" category="Tuning" storagetype="{type}" endian="big" sizex="{cols}" sizey="12" storageaddress="0x{at:x}">{s}{x}{Y("Engine Speed", rpm, 0x20000)}<description>About it.</description></table>""";
        string Two(string name, string s, int at, int n, string y) => $"""<table type="2D" name="{name}" category="Tuning" storagetype="uint16" endian="big" sizey="{n}" storageaddress="0x{at:x}">{s}{y}</table>""";
        string byLoad = X("Engine Load", load, 0x20100), byTorque = X("Target Torque", torque, 0x20200), y12 = Y("Engine Speed", rpm, 0x20000);
        var xml = $"""
            <roms><rom><romid><xmlid>{CalId}</xmlid><internalidaddress>0x{CalAt:x}</internalidaddress><internalidstring>{CalId}</internalidstring><year>{year}</year><market>USDM</market><make>Subaru</make><model>{model}</model><submodel>{submodel}</submodel><transmission>MT</transmission></romid>
            {Three("Primary Ignition (TGV Open, AVCS Active)", "uint8", deg, 0x21000, byLoad, 8)}
            {Three("Primary Ignition (TGV Closed, AVCS Active)", "uint8", deg, 0x21100, byLoad, 8)}
            {Three("Knock Correction Advance Max A (TGV Open)", "uint8", deg, 0x21200, byLoad, 8)}
            {Three("Knock Correction Advance Max B (TGV Open)", "uint8", deg, 0x21300, byLoad, 8)}
            {Three("Base Timing (TGV Open, AVCS Active)", "uint8", deg, 0x21400, byLoad, 8)}
            {Three("Primary Open Loop Fueling (TGV Open, AVCS Active)", "uint16", afr, 0x22000, byLoad, 8)}
            {Three("Target Boost", "uint16", psi, 0x22200, byTorque, 2)}
            {Three("Wastegate Duty Initial", "uint16", duty, 0x22300, byTorque, 2)}
            {Three("Wastegate Duty Maximum", "uint16", duty, 0x22400, byTorque, 2)}
            {Two("Boost Limit", psi, 0x22500, 12, y12)}
            {Two("Overboost Limit", psi, 0x22540, 12, y12)}
            {Two("Boost Proportional", none, 0x22600, 4, Y("Boost Error", psi, 0x22680))}
            {Two("Open Loop Delay Load Threshold", load, 0x22700, 12, y12)}
            {Two("MAF Sensor Scaling", gps, 0x23000, 40, Y("MAF Voltage", """<scaling units="V" expression="x/1000" to_byte="x*1000" format="0.0"/>""", 0x23100))}
            </rom></roms>
            """;
        return DefinitionResolver.Resolve(DefinitionReader.Parse(xml).Single(), _ => null);
    }

    private static readonly string P = "Primary Ignition (TGV Open, AVCS Active)", Kca = "Knock Correction Advance Max A (TGV Open)", Fuel = "Primary Open Loop Fueling (TGV Open, AVCS Active)";
    private static double Gps(double v) => 1.2 * Math.Pow(v, 3.4);
    private static double Psi(double rpm) => rpm switch { < 3000 => 14, <= 5000 => 18, _ => 18 - (rpm - 5000) / 400 };

    private static byte[] Rom(ResolvedDefinition def)
    {
        var rom = new byte[0x280000];
        Array.Fill(rom, (byte)0xFF);
        foreach (var (at, word) in new[] { (0x6000, 0x5555), (0x6010, 0xABCD), (0x006C, 0xABCD), (rom.Length - 0x0E, 0xAAAA), (rom.Length - 0x20, 0x5AA5), (rom.Length - 0x1E, 0x5AA5) }) Bytes.Put16(rom, at, word);
        Encoding.ASCII.GetBytes(CalId).CopyTo(rom, CalAt);
        void Axis(int at, IEnumerable<double> raw) { foreach (var v in raw) { int x = (int)Math.Round(v); rom[at++] = (byte)(x >> 8); rom[at++] = (byte)x; } }
        Axis(0x20000, Rpm.Select(r => r / 0.1953125)); Axis(0x20100, Load.Select(l => l * 1000)); Axis(0x20200, new[] { 2000.0, 3000 }); Axis(0x23100, Volts.Select(v => v * 1000));
        Axis(0x22680, new[] { -4.0, -1, 1, 4 }.Select(p => (p / 0.1450377 + 101.325) * 256 - 3404));
        RomLayout.Wrx2_5Mb.Checksum.Fix(rom);
        var d = new TuneDocument("", rom, def);
        void Fill(string name, Func<int, int, double> v) { var t = d.Table(name)!; d.SetValues(t, Enumerable.Range(0, t.Cells).Select(i => (i, v(i / t.Cols, i % t.Cols))).ToList(), "x"); }
        foreach (var n in new[] { P, "Primary Ignition (TGV Closed, AVCS Active)" }) Fill(n, (r, c) => 10 + r * 0.7 - c);
        Fill(Kca, (_, c) => c < 5 ? 5 : 2); Fill("Knock Correction Advance Max B (TGV Open)", (_, _) => 1); Fill("Base Timing (TGV Open, AVCS Active)", (r, c) => 25 + r - c);
        Fill(Fuel, (_, c) => c < 2 ? 14.7 : 11.2);
        Fill("Target Boost", (r, _) => Psi(Rpm[r])); Fill("Boost Limit", (r, _) => Psi(Rpm[r]) + 0.5); Fill("Overboost Limit", (r, _) => Psi(Rpm[r]));
        Fill("Wastegate Duty Initial", (_, _) => 40); Fill("Wastegate Duty Maximum", (_, _) => 46);
        Fill("Boost Proportional", (r, _) => r + 1); Fill("Open Loop Delay Load Threshold", (_, _) => 1.2); Fill("MAF Sensor Scaling", (r, _) => Gps(Volts[r]));
        RomLayout.Wrx2_5Mb.Checksum.Fix(d.Work);
        return d.Work;
    }

    private static readonly DateTime Saved = new(2026, 12, 20, 12, 0, 0);
    private static AiLog Ev(string name, Drive d, DateTime? when = null, string? cal = null) { var l = Log(d); return new(name, when ?? Saved.AddHours(2), cal, l, LogVerdict.Of(l)); }

    public static void Limits(Action<bool, string> check)
    {
        var def = Definition();
        var rom = Rom(def);
        TuneDocument Doc(ResolvedDefinition? d = null) => new("tune.bin", rom, d ?? def);
        var good = Ev("good.csv", new() { Target = Psi, Under = 1 });
        var doc = Doc();
        check(AiLimits.WhyNot(doc) == null, $"limits: a 2020 WRX may be changed ({AiLimits.WhyNot(doc)})");
        foreach (var (m, s, y) in new[] { ("WRX S4", "2.0 DIT", 2018), ("WRX", "2.4 DIT", 2022), ("Forester", "2.0 DIT", 2018), ("WRX STI", "2.5T", 2018), ("BRZ", "2.0", 2015), ("WRX", "2.0 DIT", 2022) })
            check(AiLimits.WhyNot(Doc(Definition(m, s, y))) != null, $"limits: a {y} {m} {s} may not");

        AiTableChange Ch(TuneDocument d, string table, Func<double, double, double, double> v)
        {
            var t = d.Table(table)!;
            var now = d.Values(t);
            double[] ys = t.Y!.Values(d.Work)!, xs = t.X?.Values(d.Work) ?? new double[1];
            return new(table, "because", Enumerable.Range(0, t.Cells).Select(i => new AiCell(i, now[i], t.Codec.Quantize(v(ys[i / t.Cols], xs[i % t.Cols], now[i])))).Where(c => Math.Abs(c.New - c.Old) > 1e-9).ToList());
        }
        AiRuling On(TuneDocument d, AiTableChange[] c, AiLog[]? ev = null, AiLog[]? others = null, bool wideband = false, DateTime? saved = null) => AiLimits.Judge(d, c, new AiCar { Wideband = wideband }, saved ?? Saved, ev ?? new[] { good }, others ?? Array.Empty<AiLog>());
        AiRuling Try(string table, Func<double, double, double, double> v, AiLog[]? ev = null, bool wideband = false) => On(doc, new[] { Ch(doc, table, v) }, ev, null, wideband);
        void Yes(AiRuling r, string what) => check(r.Ok, $"limits: {what}{(r.Ok ? "" : " - " + string.Join(" | ", r.Problems))}");
        void No(AiRuling r, string why, string what) => check(!r.Ok && r.Problems.Any(p => p.Contains(why, StringComparison.OrdinalIgnoreCase)), $"limits: {what}{(r.Ok ? " - it was let through" : r.Problems.Any(p => p.Contains(why, StringComparison.OrdinalIgnoreCase)) ? "" : " - " + string.Join(" | ", r.Problems))}");

        // ---- what may be touched ----
        No(Try("Base Timing (TGV Open, AVCS Active)", (_, _, v) => v - 1), "isn't a table", "base timing is out of bounds, even to lower it");
        No(On(doc, new[] { Ch(doc, P, (_, _, v) => v - 1), Ch(doc, "Target Boost", (_, _, v) => v - 1) }), "one job", "timing and boost in one revision");
        var mixed = Doc(); mixed.SetValues(mixed.Table("Target Boost")!, new[] { (0, 12.0) }, "mine");
        No(On(mixed, new[] { Ch(mixed, P, (_, _, v) => v - 1) }), "already has changes that aren't timing", "timing on top of the user's own unsaved boost change");
        mixed.MarkSaved();
        Yes(On(mixed, new[] { Ch(mixed, P, (_, _, v) => v - 1) }), "once that's saved, it can go on");
        No(Try(P, (_, _, v) => v + 0.05), "wouldn't change anything", "a step too small to store");

        // ---- timing ----
        bool Mid(double r, double l) => r is >= 4000 and <= 4800 && l is >= 2.4 and <= 2.6;
        var add = Try(P, (r, l, v) => Mid(r, l) ? v + 0.7 : v);
        Yes(add, "0.7° where three clean pulls went"); check(add.Adds, "limits: and it's known to add power");
        No(Try(P, (r, l, v) => Mid(r, l) ? v + 1.5 : v), "the most one revision may add is 1.0°", "1.5° at once");
        No(Try(P, (r, l, v) => r is >= 4000 and <= 4800 && l >= 2.4 ? v + 0.7 : v), "no full-throttle readings", "timing at a load the log never reached");
        var flat = Doc(); flat.SetValues(flat.Table(P)!, Enumerable.Range(6 * 8, 8).Select(i => (i, 12.0)).ToList(), "x"); flat.MarkSaved();
        No(On(flat, new[] { Ch(flat, P, (r, l, v) => r == 4400 && l == 2.6 ? v + 0.7 : v) }), "as load goes up", "a hump along a row");
        No(Try(P, (r, l, v) => Mid(r, l) ? v + 0.7 : v, new[] { Ev("two.csv", new() { Pulls = 2, Target = Psi }) }), "takes 3 clean pulls", "timing on two clean pulls");
        Yes(Try(P, (r, l, v) => Mid(r, l) ? v + 0.7 : v, new[] { Ev("two.csv", new() { Pulls = 2, Target = Psi }), Ev("one.csv", new() { Pulls = 1, Target = Psi }) }), "but three over two logs are enough");
        No(Try(P, (r, l, v) => Mid(r, l) ? v + 0.7 : v, Array.Empty<AiLog>()), "evidence_logs", "timing with no log named");
        No(Try(P, (r, l, v) => Mid(r, l) ? v + 0.7 : v, new[] { Ev("old.csv", new() { Target = Psi }, Saved.AddDays(-1)) }), "before this revision was saved", "timing on last revision's log");
        No(Try(P, (r, l, v) => Mid(r, l) ? v + 0.7 : v, new[] { Ev("other.csv", new() { Target = Psi }, cal: "LF9G002T") }), "recorded on calibration", "timing on another calibration's log");
        No(Try(P, (r, l, v) => r == 2400 && l >= 2.4 ? v + 0.7 : v), "no full-throttle readings", "timing where the log never went");
        var knocked = Ev("knock.csv", new() { Target = Psi, Fbkc = (p, r) => p == 1 ? At(r, 4400, -2.11) : 0 });
        No(On(doc, new[] { Ch(doc, P, (r, l, v) => Mid(r, l) ? v + 0.7 : v) }, new[] { good }, new[] { good, knocked }), "knock.csv says", "timing while leaving out a log with knock");
        Yes(Try(P, (r, l, v) => r is >= 4000 and <= 4800 && l >= 2.2 ? v - 2.5 : v, new[] { knocked }), "taking 2.5° out after knock");
        Yes(Try(P, (r, l, v) => r is >= 4000 and <= 4800 && l >= 2.2 ? v - 2.5 : v, Array.Empty<AiLog>()), "taking it out needs no log");
        No(Try(P, (r, l, v) => r is >= 4000 and <= 4800 && l is >= 2.4 and <= 2.6 ? v - 2.5 : v, new[] { knocked }), "as load goes up", "taking it out of the middle of a row only");
        var blip = Ev("blip.csv", new() { Pulls = 4, Target = Psi, Fbkc = (p, r) => p == 1 ? At(r, 4400, -1.41) : 0 });
        No(Try(P, (r, l, v) => Mid(r, l) ? v + 0.7 : v, new[] { blip }), "pulling timing there", "timing beside a cell with a small correction");
        Yes(Try(P, (r, l, v) => r is >= 5600 and <= 6000 && l is >= 2.4 and <= 2.6 ? v + 0.7 : v, new[] { blip }), "but it may go in elsewhere");
        No(Try(Kca, (r, l, v) => Mid(r, l) ? v + 1.5 : v), "the most one revision may add", "the knock advance counts as timing");
        Yes(On(doc, new[] { Ch(doc, Kca, (r, l, v) => v + (l >= 2.6 ? 3 : 0)), Ch(doc, P, (r, l, v) => v - (l >= 2.6 ? 3.2 : 0)) }), "moving timing between the two tables adds none");
        No(On(doc, new[] { Ch(doc, Kca, (r, l, v) => v + (l >= 2.6 ? 3 : 0)) }), "adds 3", "but the first half alone does");
        No(On(doc, new[] { Ch(doc, P, (r, l, v) => v + (Mid(r, l) ? 2 : 0)), Ch(doc, Kca, (r, l, v) => v - (Mid(r, l) ? 2 : 0)) }), "the most one revision may add", "nor may it move the other way: DAM takes the advance back out, not Primary Ignition");
        No(Try(P, (r, l, v) => r is >= 4000 and <= 4800 && l >= 2.2 ? v - 7 : v, new[] { knocked }), "exhaust very hot", "7° out at once");
        No(On(doc, new[] { Ch(doc, P, (r, l, v) => l >= 2.2 ? v - 3 : v), Ch(doc, Kca, (r, l, v) => l >= 2.6 ? v - 3 : v) }), "exhaust very hot", "nor in two halves");
        No(Try("Knock Correction Advance Max B (TGV Open)", (_, _, v) => v + 1), "may only go down", "advance B may not go up");
        var twice = Doc(); twice.SetValues(twice.Table(P)!, Ch(twice, P, (r, l, v) => Mid(r, l) ? v + 0.7 : v).Cells.Select(c => (c.Index, c.New)).ToList(), "AI helper");
        No(On(twice, new[] { Ch(twice, P, (r, l, v) => Mid(r, l) ? v + 0.7 : v) }), "the most one revision may add", "asking twice doesn't give twice as much");

        // ---- boost ----
        Yes(On(doc, new[] { Ch(doc, "Target Boost", (r, _, v) => r is >= 3600 and <= 4800 ? v + 0.9 : v), Ch(doc, "Boost Limit", (r, _, v) => r is >= 3600 and <= 4800 ? v + 0.9 : v), Ch(doc, "Overboost Limit", (r, _, v) => r is >= 3600 and <= 4800 ? v + 0.9 : v) }), "0.9 psi with its limits");
        No(Try("Target Boost", (r, _, v) => r == 4000 ? v + 2 : v), "the most one revision may add is 1.0 psi", "2 psi at once");
        No(Try("Target Boost", (r, _, v) => r == 2800 ? v + 0.5 : v), "below 3000 rpm", "boost at 2,800 rpm");
        No(Try("Boost Limit", (r, _, v) => r == 4000 ? v + 0.9 : v), "at most 0.5 psi over Target Boost", "the limit without the target");
        No(Try("Overboost Limit", (r, _, v) => r == 4000 ? v + 0.9 : v), "no higher than Target Boost", "a later overboost cut");
        var high = Doc(); high.SetValues(high.Table("Target Boost")!, Ch(high, "Target Boost", (r, _, v) => r is >= 3200 and <= 4800 ? 18.8 : v).Cells.Select(c => (c.Index, c.New)).ToList(), "x"); high.MarkSaved();
        No(On(high, new[] { Ch(high, "Target Boost", (r, _, v) => r == 4000 ? v + 0.7 : v) }), "stops at 19.0 psi", "past 19 psi");
        Yes(Try("Target Boost", (_, _, v) => v - 4, new[] { knocked }), "taking 4 psi out after knock");
        Yes(On(doc, new[] { Ch(doc, "Wastegate Duty Initial", (r, _, v) => r is >= 4000 and <= 4800 ? v + 4 : v), Ch(doc, "Wastegate Duty Maximum", (r, _, v) => r is >= 4000 and <= 4800 ? v + 4 : v) }), "4 points of duty where boost is short");
        No(Try("Wastegate Duty Initial", (r, _, v) => r == 4000 ? v + 8 : v), "5 points", "8 points of duty");
        No(Try("Wastegate Duty Initial", (r, _, v) => r == 4000 ? v + 4 : v, new[] { Ev("full.csv", new() { Target = Psi, Under = -0.5 }) }), "already reaches the target", "duty where boost is there already");
        No(Try("Wastegate Duty Maximum", (r, _, v) => r == 4000 ? v + 5 : v), "10 points above", "a ceiling far over the duty");
        Yes(Try("Boost Proportional", (_, _, v) => v * 0.5), "feedback at half of stock");
        No(Try("Boost Proportional", (_, _, v) => v * 1.3), "has to stay", "stronger feedback than stock");

        // ---- fuel ----
        Yes(Try(Fuel, (_, l, v) => l >= 2 ? v - 0.5 : v, new[] { knocked }), "richer, at any time");
        No(Try(Fuel, (_, l, v) => l >= 2 ? v - 1.5 : v), "richen", "1.5 AFR richer at once");
        No(Try(Fuel, (r, l, v) => r == 4400 && l >= 2.4 ? v + 0.2 : v), "separate wideband", "leaner without a wideband");
        Yes(Try(Fuel, (r, l, v) => r == 4400 && l is >= 2.4 and <= 2.6 ? v + 0.2 : v, null, true), "0.2 AFR leaner with one");
        No(Try(Fuel, (r, l, v) => r == 4400 && l >= 2.4 ? v + 0.6 : v, null, true), "lean out", "0.6 AFR leaner");
        Yes(Try("Open Loop Delay Load Threshold", (_, _, v) => v - 0.2), "richer fuel sooner");
        No(Try("Open Loop Delay Load Threshold", (_, _, v) => v + 0.2), "only go down", "richer fuel later");

        // ---- MAF ----
        const string maf = "MAF Sensor Scaling";
        var rich = Ev("trims.csv", new() { Trim = -6, Target = Psi });
        var said = AutoTune.Suggest(doc.Table(maf)!, doc.Saved, rich.Data);
        check(said.HasChanges, $"limits: RayTuned has a MAF suggestion to compare with ({said.Message})");
        var pct = new double[Volts.Length]; foreach (var c in said.Changes) pct[c.Row] = c.ChangePct;
        double Said(double volts) => pct[Array.FindIndex(Volts, x => Math.Abs(x - volts) < 0.01)];
        Yes(Try(maf, (v, _, g) => g * (1 + Said(v) / 100), new[] { rich }), "RayTuned's own MAF suggestion");
        Yes(Try(maf, (v, _, g) => g * (1 + Said(v) / 200), new[] { rich }), "half of it");
        No(Try(maf, (v, _, g) => g * (1 - Said(v) / 100), new[] { rich }), "isn't what the fuel trims", "the other way");
        No(Try(maf, (v, _, g) => v is >= 1.4 and <= 2.0 ? g * 0.94 : g, new[] { rich }), "leaves a step", "a block with hard edges");
        No(Try(maf, (v, _, g) => v >= 3.5 ? g * 1.03 : g, new[] { rich }), "in boost", "the MAF in boost without a wideband");
        No(Try(maf, (v, _, g) => g * (1 + Said(v) / 100), Array.Empty<AiLog>()), "evidence_logs", "the MAF without a log");
        No(Try(maf, (v, _, g) => g * 1.01, new[] { good }), "doesn't call for", "the MAF when the trims are fine");

        // ---- a table reached from two sides, and what's left when one is skipped ----
        var before = doc.Work.ToArray();
        check(before.SequenceEqual(rom), "limits: judging never touches the tune");
    }

    // ------------------------------------------------------------ the tools

    public static void Helper(Action<bool, string> check)
    {
        var dir = Path.Combine(Path.GetTempPath(), "raytuned-ai-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var def = Definition();
            string file = Path.Combine(dir, "Rev 3.bin");
            File.WriteAllBytes(file, Rom(def)); File.SetLastWriteTime(file, Saved);
            var history = new TuneHistory(Path.Combine(dir, "history"));
            var older = new TuneDocument(file, Rom(def), def); older.SetValues(older.Table(P)!, new[] { (50, 3.0) }, "x");
            history.Add(HistoryKind.Written, older.Work, "Rev 2.bin", "2020 Subaru WRX", "JF1VA1C60L9812345", when: Saved.AddDays(-2), note: "first with the solenoid, VIN JF1VA1C60L9812345");
            history.Add(HistoryKind.Written, File.ReadAllBytes(file), file, "2020 Subaru WRX", "JF1VA1C60L9812345", when: Saved.AddHours(1));
            string Csv(string name, Drive d) { var l = Log(d); var p = Path.Combine(dir, name); File.WriteAllLines(p, Lines(d)); return p; }
            string clean = Csv("raytuned_2026-12-20_15-00-00.csv", new() { Target = Psi, Under = 1 }), old = Csv("raytuned_2026-12-19_15-00-00.csv", new() { Target = Psi, Fbkc = (_, r) => At(r, 4400, -2.81) });
            string notes = Path.Combine(dir, "my car.md");
            File.WriteAllText(notes, "AEM intake. VIN JF1VA1C60L9812345, or jf1va1c60l9812345. Files in C:\\Users\\Somebody\\Desktop\\Tunes and C:/Users/Some Body/x. Mail me@example.com. Cal LF9G002T.");
            var doc = new TuneDocument(file, File.ReadAllBytes(file), def);
            var state = new AiState(doc, new[] { clean, old }, clean, new AiCar { Fuel = "93 octane", Solenoid = "3-port" }, notes, history, new StockStore(Path.Combine(dir, "stock")), false);
            var ai = new AiHelper(() => state);
            int changed = 0; ai.Changed += () => changed++;
            string code = "";
            AiReply Call(string tool, object? a = null, string client = "one")
            {
                var n = JsonSerializer.SerializeToNode(a ?? new { })!;
                if (tool == "propose_change" && code.Length > 0) n["guide_code"] ??= code;
                return ai.Call(client, tool, JsonSerializer.SerializeToElement(n));
            }

            foreach (var t in AiHelper.Tools) using (JsonDocument.Parse(t.Schema)) { }
            check(AiHelper.Tools.Count == AiHelper.Tools.Select(t => t.Name).Distinct().Count() && AiHelper.Tools.Single(t => !t.ReadOnly).Name == "propose_change", "AI: only one tool puts anything forward, and every schema is good JSON");
            check(AiHelper.Guide.Contains("Three clean pulls") && !AiHelper.Guide.Contains("LF9G002T"), "AI: the guide is built in and is about no one's car in particular");

            object less = new { summary = "x", changes = new[] { new { table = P, reason = "r", edits = new[] { new { row_from = 4400, col_from = 2.4, add = -1 } } } } };
            var refused = Call("propose_change", new { summary = "x", changes = new[] { new { table = P, reason = "r", edits = new[] { new { row_from = 4400, col_from = 2.4, add = -1 } } } } });
            check(refused.Error && refused.Text.Contains("read_guide"), "AI: no changes before the guide has been read");
            var guide = Call("read_guide");
            check(!guide.Error && guide.Text.StartsWith("Part 1 of 2.") && guide.Text.EndsWith("(Call read_guide again with part 2 for the rest.)") && !ai.SentGuide("one"), "AI: the guide is too long for one answer, and says that there's more");
            var rest = Call("read_guide", new { part = 2 });
            check(rest.Text.StartsWith("Part 2 of 2, the last one.") && rest.Text.Contains("What RayTuned lets you change") && rest.Text.Contains("+1.0°") && ai.SentGuide("one"), "AI: the guide comes with the limits");
            check(AiHelper.Guide.Split('\n').All(l => guide.Text.Contains(l) || rest.Text.Contains(l)), "AI: nothing of the guide is lost between the parts");
            check(Call("read_guide", new { part = 3 }) is { Error: true } none3 && none3.Text.Contains("has 2 parts") && Call("tune_summary", new { part = 2 }).Error && Call("read_guide", new { part = 1.5 }).Error, "AI: a part that isn't there is an error");
            var blind = Call("propose_change", less);
            check(blind.Error && blind.Text.Contains("If the guide doesn't reach you"), "AI: having been sent the guide isn't enough");
            code = System.Text.RegularExpressions.Regex.Match(rest.Text, @"The code of this guide is (\d{4})\.").Groups[1].Value;
            check(code.Length == 4 && !refused.Text.Contains(code) && !blind.Text.Contains(code) && !guide.Text.Contains(code), "AI: the code that shows it arrived is only at its end");
            check(Call("propose_change", less, "two") is { Error: true } two2 && two2.Text.Contains("Read the guide first"), "AI: and another AI can't use it without reading");

            var sum = Call("tune_summary");
            check(!sum.Error && sum.Text.Contains("Rev 3.bin") && !sum.Text.Contains(dir) && sum.Text.Contains("93 octane") && sum.Text.Contains("not filled in, so ask") && sum.Text.Contains("This revision has 3 clean pulls"), "AI: the summary says what's open, on what car, and what may be done");
            check(Call("list_tables").Text is var lt && lt.Contains(P + " +") && !lt.Contains("Base Timing") && Call("list_tables", new { search = "base timing" }).Text.Contains("Base Timing (TGV Open"), "AI: tables by name");
            var read = Call("read_table", new { table = "boost limit" });
            check(!read.Error && read.Text.Contains("4000\t18.50") && read.Text.Contains("psi (gauge)"), "AI: a table with its axis");
            check(Call("read_table", new { table = "Boost Limt" }) is { Error: true } && Call("read_table", new { table = "Primary Ignition Open" }) is { Error: true } near && near.Text.Contains(P), "AI: a wrong name gets the near ones");
            var words = string.Concat(Enumerable.Range(0, 9000).Select(i => $"w{i} "));   // no line ends to cut at
            var longer = Path.Combine(dir, "long.md"); File.WriteAllText(longer, "Über den Motor 🚗\r\n\r\n" + words);
            var was = state; state = state with { NotesFile = longer };
            var pieces = new List<string>();
            for (int n = 1; Call("owner_notes", new { part = n }) is { Error: false } r; n++) pieces.Add(r.Text);
            state = was;
            check(pieces.Count > 5 && pieces.All(x => Encoding.UTF8.GetByteCount(x) <= AiHelper.Room) && pieces[0].Contains("Über den Motor 🚗") && pieces[^1].EndsWith("w8999 "), $"AI: long notes come in {pieces.Count} parts that all fit");
            check(doc.Definition.Tables.Select(t => t.Name).Distinct().All(n => Encoding.UTF8.GetByteCount(Call("read_table", new { table = n, compare_with = "stock" }).Text) <= AiHelper.Room), "AI: so does every table");
            check(Call("read_table") is { Error: true } m && m.Text.Contains("table is missing"), "AI: a missing argument is named");

            var logs = Call("list_logs");
            check(logs.Text.Contains("2 logs") && logs.Text.Contains("Since this revision was saved: Clean") && logs.Text.Contains("Before this revision was saved") && logs.Text.Contains("shown on the tables now"), "AI: which logs are of this revision");
            var rev = Call("review_log", new { log = Path.GetFileName(clean) });
            check(rev.Text.Contains("Verdict: Clean") && rev.Text.Contains("3 of 3 clean") && rev.Text.Contains("recorded after the open tune was saved"), "AI: a log's verdict and its pulls");
            check(Call("review_log", new { log = "raytuned_2026-12-19_15-00-00" }).Text is var bad && bad.Contains("Stop") && bad.Contains("FBKC at") && bad.Contains("earlier revision"), "AI: an older log with knock");
            check(Call("review_log", new { log = @"..\..\secret.csv" }).Error && Call("review_log", new { log = file }).Error, "AI: only the logs it was shown");
            var rows = Call("read_log", new { log = Path.GetFileName(old), full_throttle_only = true, max_rows = 20, channels = new[] { "rpm", "fbkc", "wastegate_duty" } });
            check(rows.Text.Split('\n').Count(l => l.Contains('\t')) is > 10 and <= 21 && rows.Text.Contains("-2.81") && rows.Text.Contains("Not in the log: wastegate_duty"), "AI: a long stretch is thinned out and still shows the knock");
            var on = Call("log_on_table", new { log = Path.GetFileName(old), table = P, channel = "knock" });
            check(on.Text.Contains("-2.81 (") && !on.Text.Contains("\n2000\t"), "AI: a log on a table's cells, empty rows left out");
            check(Call("log_on_table", new { log = Path.GetFileName(old), table = "Boost Proportional", channel = "knock" }).Error, "AI: not on a table a log can't follow");
            check(Call("suggest_from_log", new { log = Path.GetFileName(old), table = P }).Text.Contains("4400 rpm") && Call("suggest_from_log", new { log = Path.GetFileName(old), table = "Target Boost" }).Error, "AI: RayTuned's own suggestion");
            var hist = Call("car_history");
            check(hist.Text.Contains("Rev 2.bin, written to the car") && hist.Text.Contains("This is the open tune") && hist.Text.Contains("first with the solenoid") && hist.Text.Contains("Log raytuned_2026-12-19_15-00-00.csv: Stop") && hist.Text.Contains("Log raytuned_2026-12-20_15-00-00.csv: Clean"), "AI: the history, with how each version logged");
            var id = System.Text.RegularExpressions.Regex.Match(hist.Text, @"Rev 2\.bin.*\(id (\w+)\)").Groups[1].Value;
            check(Call("read_table", new { table = P, compare_with = id }).Text.Contains("in the 1 cell that changed"), "AI: a table against an earlier version");
            var own = Call("owner_notes").Text;
            check(own.Contains("AEM intake") && own.Contains("LF9G002T") && !own.Contains("9812345") && !own.Contains("Somebody") && !own.Contains("Some Body") && !own.Contains("me@example"), "AI: the notes, without the VIN, folder names or addresses");
            check(new[] { sum, hist, guide }.All(r => !r.Text.Contains("812345")), "AI: the VIN's end never goes out either");

            check(AiHelper.Clean("(VIN left out) LF9G002T, VIN ending 812345, vin: 9812345; VIN JF1VA1C60L9812345 LF9G002T; build 1234567") == "(VIN left out) LF9G002T, VIN (left out), VIN (left out); VIN (VIN left out) LF9G002T; build 1234567", "AI: the end of a VIN is taken out, and a calibration ID beside one isn't");
            object Cut(string t, double add, double from = 2.4, double to = 3.0) => new { summary = "Takes timing out around the knock.", changes = new[] { new { table = t, reason = "It knocked at 4,400 rpm.", edits = new[] { new { row_from = 4000, row_to = 4800, col_from = from, col_to = to, add } } } }, evidence_logs = new[] { Path.GetFileName(clean) } };
            check(Call("propose_change", new { summary = "x", changes = new[] { new { table = P, reason = "r", edits = new[] { new { row_from = 4300, col_from = 2.4, add = -1 } } } } }) is { Error: true } off && off.Text.Contains("no row at 4300") && off.Text.Contains("4400"), "AI: a row that isn't there is refused, with the ones that are");
            check(Call("propose_change", new { summary = "x", changes = new[] { new { table = P, reason = "r", edits = new[] { new { row_from = 4400, col_from = 2.4, add = -1, percent = 5 } } } } }) is { Error: true } two && two.Text.Contains("exactly one"), "AI: one way of changing a cell at a time");
            check(Call("propose_change", Cut(P, 3)) is { Error: true } big && big.Text.Contains("the user hasn't seen it") && ai.Waiting == null && changed == 0, "AI: a change past the limits never reaches the user");
            var sent = Call("propose_change", Cut(P, -2));
            check(!sent.Error && ai.Waiting is { Number: 1, Kind: AiKind.Timing, Changes.Count: 1 } && ai.Waiting.Changes[0].Cells.Count == 12 && changed == 1 && sent.Text.Contains("Nothing has changed yet"), "AI: a proposal waits for the user");
            check(!doc.HasDifferences && !doc.HasUnsavedEdits, "AI: and the tune is as it was");
            Call("propose_change", Cut(P, -1));
            var first = ai.Waiting!;
            check(first.Number == 2 && Call("proposal_status").Text.Contains("Proposal 1, timing") && Call("proposal_status").Text.Contains("later one took its place"), "AI: a new proposal takes the old one's place");
            ai.Apply(first, doc, new[] { P });
            check(doc.Table(P) is { } pt && Math.Abs(doc.Values(pt)[6 * 8 + 4] - first.Changes[0].Cells.First(c => c.Index == 6 * 8 + 4).New) < 1e-9 && doc.UndoText == "AI helper: timing, " + P && ai.Waiting == null && Call("proposal_status").Text.Contains("accepted. It's in the open tune"), "AI: accepting it changes the tune");
            doc.Undo();
            check(!doc.HasDifferences, "AI: and one undo takes it back");

            // Skipping half can leave something that isn't allowed by itself.
            object both = new { summary = "Moves timing.", changes = new[] {
                new { table = Kca, reason = "a", edits = new[] { new { row_from = 2000, row_to = 6400, col_from = 2.6, col_to = 3.0, add = 3.0 } } },
                new { table = P, reason = "b", edits = new[] { new { row_from = 2000, row_to = 6400, col_from = 2.6, col_to = 3.0, add = -3.2 } } } } };
            var pair = Call("propose_change", both);
            var p2 = ai.Waiting!;
            check(!pair.Error && ai.Check(p2, doc, new[] { P, Kca }).Ok && !ai.Check(p2, doc, new[] { Kca }).Ok && ai.Check(p2, doc, new[] { P }).Ok, "AI: what's accepted is judged again without what's skipped");
            try { ai.Apply(p2, doc, new[] { Kca }); check(false, "AI: half of it can't go in"); } catch (InvalidOperationException) { check(!doc.HasDifferences, "AI: half of it can't go in"); }
            ai.Apply(p2, doc, new[] { P, Kca });
            doc.Undo();
            check(!doc.HasDifferences, "AI: two tables are one undo");
            Call("propose_change", Cut(P, -2));
            var p3 = ai.Waiting!;
            doc.SetValues(doc.Table(P)!, new[] { (6 * 8 + 4, 1.0) }, "mine");
            check(ai.Check(p3, doc, new[] { P }).Problems[0].Contains("has changed since"), "AI: it can't go in over an edit made since");
            doc.Undo();
            ai.Skip(p3);
            check(Call("proposal_status").Text.Contains("skipped by the user") && ai.Waiting == null, "AI: skipping tells it so");
            var later = history.Add(HistoryKind.Written, older.Work, "Rev 4.bin", "2020 Subaru WRX", "JF1VA1C60L9812345", when: Saved.AddHours(2))!;
            check(Call("list_logs").Text.Contains("Of Rev 4.bin, not the open tune") && Call("tune_summary").Text.Contains("there are 0 so far") && Call("propose_change", Cut(P, 0.7, 2.4, 2.6)) is { Error: true } wrong && wrong.Text.Contains("with Rev 4.bin in the car"), "AI: a log of a tune written later isn't this one's");
            history.Remove(later);
            check(!Call("propose_change", Cut(P, 0.7, 2.4, 2.6)).Error && ai.Waiting is { Adds: true }, "AI: the same change on this one's own log is fine");
            ai.Skip(ai.Waiting!);
            state = state with { Writing = true };
            check(Call("propose_change", Cut(P, -2)) is { Error: true } w && w.Text.Contains("writing to the car"), "AI: nothing during a write");
            state = state with { Writing = false, Doc = null };
            check(Call("read_table", new { table = P }) is { Error: true } none && none.Text.Contains("No tune is open") && !Call("list_logs").Error && !Call("tune_summary").Error, "AI: with no tune open, the logs can still be read");
            state = state with { Doc = new TuneDocument(file, File.ReadAllBytes(file), Definition("Forester")) };
            check(!Call("read_table", new { table = P }).Error && Call("propose_change", Cut(P, -2)) is { Error: true } f && f.Text.Contains("only changes tunes for the 2015–2021 WRX"), "AI: another car can be read, not changed");
            check(Call("fly").Error, "AI: a tool that isn't there");

            state = state with { Doc = doc };
            Line(check, ai);
            ChatChecks.Run(check, state, Cut(P, -2));
            Setup(check, dir);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private static IEnumerable<string> Lines(Drive d)
    {
        var l = Log(d);
        yield return Head;
        string[] roles = { "rpm", "pedal", "boost", "targetBoost", "afr", "fbkc", "flkc", "dam", "load", "timing", "coolant", "iat", "mafv", "stft", "ltft" };
        for (int r = 0; r < l.RowCount; r++) yield return N(l.TimeS[r] * 1000) + "," + string.Join(",", roles.Select(x => N(l.Get(x, r) ?? 0)));
    }

    // ------------------------------------------------------------ the connection

    private static void Line(Action<bool, string> check, AiHelper ai)
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), name = AiPipe.NameFor(root);
        check(name == AiPipe.NameFor(root.ToUpperInvariant() + "\\") && name != AiPipe.NameFor(root + "2"), "AI line: named after the data folder");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        check(AiPipe.Ask(name, "c", "tune_summary", default) is { Error: true, Text: AiPipe.NotOpen } && sw.Elapsed.TotalSeconds < 4, "AI line: says so when RayTuned isn't open");

        string Talk(params string[] say)
        {
            using var i = new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\n", say) + "\n")); using var o = new MemoryStream();
            AiConnector.Run(i, o, root, "0.1.0");
            return Encoding.UTF8.GetString(o.ToArray());
        }
        using (var server = new AiPipe.Server(name, ai.Call))
        {
            try { using var second = new AiPipe.Server(name, ai.Call); check(false, "AI line: only one window answers"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { check(true, "AI line: only one window answers"); }

            // The way today's AI apps talk.
            var o = Talk("""{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""",
                """{"jsonrpc":"2.0","method":"notifications/initialized"}""", """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", """{"jsonrpc":"2.0","id":"a","method":"ping"}""",
                """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"tune_summary","arguments":{}}}""", """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"read_table","arguments":{"table":"nope"}}}""",
                """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"nope"}}""", """{"jsonrpc":"2.0","id":5,"method":"resources/list"}""", "{oops").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var j = o.Select(l => JsonDocument.Parse(l).RootElement).ToList();
            check(o.Length == 8 && !o[0].StartsWith('\uFEFF'), $"AI line: one line back for each question, none for a notice ({o.Length})");
            check(j[0].GetProperty("result") is var hi && hi.GetProperty("protocolVersion").GetString() == "2025-06-18" && hi.GetProperty("serverInfo").GetProperty("name").GetString() == "raytuned" && hi.GetProperty("instructions").GetString()!.Contains("read_guide") && !hi.TryGetProperty("resultType", out _), "AI line: says hello in the version it was asked in");
            check(j[1].GetProperty("result").GetProperty("tools").GetArrayLength() == AiHelper.Tools.Count && j[2].GetProperty("id").GetString() == "a", "AI line: lists the tools");
            check(j[3].GetProperty("result") is var ok && ok.GetProperty("content")[0].GetProperty("text").GetString()!.Contains("Rev 3.bin") && !ok.TryGetProperty("isError", out _), "AI line: a call goes to the window and back");
            check(j[4].GetProperty("result").GetProperty("isError").GetBoolean(), "AI line: a tool's own error is an answer");
            check(j[5].GetProperty("error").GetProperty("code").GetInt32() == -32602 && j[6].GetProperty("error").GetProperty("code").GetInt32() == -32601 && j[7].GetProperty("error").GetProperty("code").GetInt32() == -32700, "AI line: errors by the book");

            // The way the newest version of the protocol talks: no hello, the version on every request.
            const string meta = "\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"2026-07-28\",\"io.modelcontextprotocol/clientCapabilities\":{}}";
            string M(string line) => line.Replace("@", meta);
            var n = Talk(M("""{"jsonrpc":"2.0","id":1,"method":"server/discover","params":{@}}"""), M("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{@}}"""),
                M("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"list_logs","arguments":{},@}}"""), M("""{"jsonrpc":"2.0","id":4,"method":"tools/list","params":{@}}""").Replace("2026-07-28", "2030-01-01"),
                """{"jsonrpc":"2.0","id":5,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}""").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
            check(n[0].GetProperty("result") is var d && d.GetProperty("supportedVersions")[0].GetString() == "2026-07-28" && d.GetProperty("resultType").GetString() == "complete" && d.GetProperty("ttlMs").GetInt32() > 0, "AI line: the newer protocol is spoken too");
            check(n[1].GetProperty("result").GetProperty("cacheScope").GetString() == "private" && n[2].GetProperty("result").GetProperty("resultType").GetString() == "complete", "AI line: with what it asks for on each answer");
            check(n[3].GetProperty("error") is var e2 && e2.GetProperty("code").GetInt32() == -32022 && e2.GetProperty("data").GetProperty("supported")[0].GetString() == "2026-07-28" && n[4].GetProperty("error").GetProperty("code").GetInt32() == -32602, "AI line: a version it doesn't know is refused by the book");

            // Several at once, as when two chats are open.
            var many = Enumerable.Range(0, 8).AsParallel().WithDegreeOfParallelism(8).Select(i => AiPipe.Ask(name, "c" + i, "list_tables", default)).ToList();
            check(many.All(r => !r.Error && r.Text.Contains(P)), "AI line: questions asked at the same time all get answered");
            check(AiPipe.Ask(name, "x", "propose_change", JsonSerializer.SerializeToElement(new { summary = "s" })).Text.Contains("Read the guide first"), "AI line: each AI app has to read the guide itself");
        }
        check(AiPipe.Ask(name, "c", "tune_summary", default).Text == AiPipe.NotOpen, "AI line: turned off means off");
        using (new AiPipe.Server(name, ai.Call)) check(!AiPipe.Ask(name, "c", "tune_summary", default).Error, "AI line: and it can be turned on again");
    }

    private static void Setup(Action<bool, string> check, string dir)
    {
        const string exe = @"C:\Program Files\RayTuned\RayTuned.exe";
        using (var d = JsonDocument.Parse(AiSetup.Snippet(exe)))
            check(d.RootElement.GetProperty("mcpServers").GetProperty("raytuned") is var r && r.GetProperty("command").GetString() == exe && r.GetProperty("args")[0].GetString() == "--ai-connector", "AI setup: the settings to paste");
        check(AiSetup.Merge("", exe) == AiSetup.Snippet(exe) && AiSetup.Merge("  \n", exe) == AiSetup.Snippet(exe), "AI setup: an empty settings file is filled in");
        var kept = AiSetup.Merge("""{"theme":"dark","mcpServers":{"other":{"command":"x","env":{"KEY":"1"}},"raytuned":{"command":"old.exe","disabled":true}}}""", exe);
        using (var d = JsonDocument.Parse(kept))
        {
            var s = d.RootElement.GetProperty("mcpServers");
            check(d.RootElement.GetProperty("theme").GetString() == "dark" && s.GetProperty("other").GetProperty("env").GetProperty("KEY").GetString() == "1" && s.GetProperty("raytuned").GetProperty("command").GetString() == exe && s.GetProperty("raytuned").GetProperty("disabled").GetBoolean(), "AI setup: everything else in it is kept");
        }
        foreach (var bad in new[] { "{ // mine\n}", "[1]", "{\"mcpServers\":[]}", "hello" })
            try { AiSetup.Merge(bad, exe); check(false, "AI setup: a file it can't read is left alone"); } catch (InvalidDataException) { check(true, "AI setup: a file it can't read is left alone"); }
        var file = AiSetup.AntigravityFile(dir);
        check(!AiSetup.Has(file, exe), "AI setup: not there yet");
        AiSetup.AddTo(file, exe);
        check(AiSetup.Has(file, exe) && !AiSetup.Has(file, @"D:\RayTuned.exe") && Directory.GetFiles(Path.GetDirectoryName(file)!).Length == 1, "AI setup: added, and known to be");
    }
}
