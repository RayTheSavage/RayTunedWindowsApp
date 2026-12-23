using System.Globalization;
using System.IO.Compression;
using System.Text;
using RayTuned.Core;

/// <summary>Alarms, markers, other tools' logs, math channels, comparing pulls, and acceleration times.</summary>
static class Features
{
    private static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static bool Near(double? a, double b, double by) => a is double v && Math.Abs(v - b) <= by;

    // ------------------------------------------------------------ alarms

    private static LoggedData Drive(string header, int rows, Func<double, string> row, int stepMs = 50) =>
        LoggedData.Parse(Enumerable.Range(0, rows).Select(i => $"{i * stepMs},{row(i * stepMs / 1000.0)}").Prepend("Time (msec)," + header).ToList());

    private static List<Alarm> Run(LoggedData d, AlarmSettings? s = null)
    {
        var m = new AlarmMonitor(s ?? new());
        return Enumerable.Range(0, d.RowCount).SelectMany(r => m.Push(d, r)).ToList();
    }

    public static void Alarms(Action<bool, string> check)
    {
        const string h = "Engine Speed (rpm),Accelerator Pedal (%),Boost (psi),A/F Sensor Lambda (lambda),Feedback Knock (degrees),Fine Learning Knock (degrees),Coolant Temp (F),Target Boost (psi),Intake Air Temp (F)";
        string Row(double rpm = 4500, double pedal = 100, double boost = 15, double l = 0.78, double fb = 0, double fl = 0, double c = 195, double tb = 15, double iat = 90) => string.Join(",", new[] { rpm, pedal, boost, l, fb, fl, c, tb, iat }.Select(N));

        check(Run(Drive(h, 400, _ => Row())).Count == 0, "alarms: a healthy pull is quiet");
        var knock = Run(Drive(h, 200, t => Row(fb: t is >= 2 and < 2.3 ? -2.8 : 0)));
        check(knock.Count == 1 && knock[0].Kind == AlarmKind.Knock && Near(knock[0].TimeS, 2, 0.001) && knock[0].Text == "Knock: -2.8° at 4,500 rpm", "alarms: knock goes off on the first sample, once");
        check(Run(Drive(h, 200, t => Row(fb: t is >= 2 and < 3 ? -1.4 : 0))).Count == 0, "alarms: one small step of correction is quiet");
        var held = Run(Drive(h, 200, t => Row(fb: t >= 2 ? -4.2 : 0)));
        check(held.Count == 4 && held.Skip(1).All(a => a.Again), $"alarms: knock that carries on repeats every 2 seconds ({held.Count})");
        var twice = Run(Drive(h, 200, t => Row(fb: t is >= 2 and < 2.2 or >= 5 and < 5.2 ? -2.8 : 0)));
        check(twice.Count == 2 && twice.All(a => !a.Again), "alarms: a second knock later is a new one");
        check(Run(Drive(h, 200, _ => Row(fl: -2.8))).Count == 0, "alarms: a value learned before the drive isn't news");
        check(Run(Drive(h, 200, t => Row(fl: t is >= 2 and < 4 or >= 6 ? -2.8 : 0))).Count == 1, "alarms: a learned value is called out once, not at every visit to its cell");
        check(Run(Drive(h, 200, t => Row(l: t is >= 2 and < 2.15 ? 0.95 : 0.78))).Count == 0, "alarms: a very short lean blip is quiet");
        var lean = Run(Drive(h, 200, t => Row(l: t is >= 2 and < 3 ? 0.88 : 0.78)));
        check(lean.Count == 1 && lean[0].Kind == AlarmKind.Lean && lean[0].Text.StartsWith("Lean: 12.9 AFR") && Near(lean[0].TimeS, 2.25, 0.051), "alarms: lean fuel under boost goes off after a quarter second");
        check(Run(Drive(h, 200, _ => Row(rpm: 2600, pedal: 15, boost: -8, l: 1.0))).Count == 0, "alarms: cruising at 14.7 is quiet");
        check(Run(Drive(h, 200, _ => Row(rpm: 3200, pedal: 45, boost: 7, l: 1.0))).Count == 0, "alarms: 14.7 at part throttle and a little boost is quiet");
        check(Run(Drive(h, 200, t => Row(l: t > 2 ? 2.5 : 0.78))).Count == 0, "alarms: a fuel cut's off-the-scale reading is quiet");
        check(Run(Drive("Engine Speed (rpm),Accelerator Pedal (%),A/F Sensor Lambda (lambda)", 200, _ => "5000,100,0.88")).Count == 0 && Run(Drive("Engine Speed (rpm),Accelerator Pedal (%),A/F Sensor Lambda (lambda)", 60, _ => "5000,100,0.95")).Count == 2, "alarms: a car without a turbo gets 1 AFR more room");
        var boost = Run(Drive(h, 100, t => Row(boost: t >= 2 ? 22.4 : 15, tb: 20)));
        check(boost[0].Kind == AlarmKind.Boost && boost[0].Text == "Boost: 22.4 psi at 4,500 rpm", "alarms: high boost");
        check(Run(Drive(h, 100, t => Row(boost: t >= 2 ? 19.5 : 15)))[0].Text.Contains("4.5 over target"), "alarms: boost well over target");
        var hot = Run(Drive(h, 700, t => Row(rpm: 900, pedal: 0, boost: -10, l: 1, c: t >= 2 ? 228 : 200)));
        check(hot.Count == 2 && hot[0].Text == "Coolant: 228 °F" && Near(hot[1].TimeS - hot[0].TimeS, 30, 0.1), "alarms: heat repeats every 30 seconds");
        check(Run(Drive(h, 200, _ => Row(rpm: 900, pedal: 0, boost: -10, l: 1, iat: 160))).Count == 0 && Run(Drive(h, 200, _ => Row(iat: 160))).Count == 1, "alarms: hot intake air only counts under load");
        check(Run(Drive(h, 200, _ => Row(fb: -5, l: 1, boost: 30, c: 250)), new() { Knock = false, Lean = false, Boost = false, Heat = false }).Count == 0, "alarms: ones turned off stay quiet");
        var all = Run(Drive(h, 60, _ => Row(fb: -5, l: 1, boost: 30, c: 250)));
        check(all[0].Kind == AlarmKind.Knock, "alarms: knock comes first");
        var m = new AlarmMonitor(new());
        var d1 = Drive(h, 40, _ => Row(fb: -4));
        for (int r = 0; r < d1.RowCount; r++) m.Push(d1, r);
        bool on = m.Active?.Kind == AlarmKind.Knock;
        m.Reset();
        check(on && m.Active == null, "alarms: what's wrong now can be asked for, and cleared");
        foreach (AlarmKind k in Enum.GetValues<AlarmKind>())
        {
            var w = AlarmTones.Wav(k);
            int data = BitConverter.ToInt32(w, 40);
            check(Encoding.ASCII.GetString(w, 0, 4) == "RIFF" && Encoding.ASCII.GetString(w, 8, 8) == "WAVEfmt " && BitConverter.ToInt32(w, 4) == w.Length - 8 && data == w.Length - 44 && data > 20000 && BitConverter.ToInt16(w, 44) == 0, $"alarms: the {k} sound is a proper WAV");
        }
    }

    // ------------------------------------------------------------ markers

    public static void Markers(Action<bool, string> check)
    {
        var dir = Path.Combine(Path.GetTempPath(), "raytuned-marks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var p = new LogParam("rpm", "Engine Speed", "rpm", new ParamSource.External("test"), 0, "Engine", true);
            var w = new DataLogger(dir).Start(new[] { p }, null, "test");
            check(!w.Mark("too soon"), "markers: none before the first sample");
            void S(double ms) => w.Write(new LogSample(ms, new Dictionary<string, double> { ["rpm"] = 3000 }));
            S(5000); S(6500); w.Mark("Marker 1"); S(8000); w.Mark("Knock: -2.8° at 4,500 rpm \"x\"", alarm: true); S(9000);
            w.Close();
            var meta = LogMeta.ForCsv(w.CsvPath)!;
            check(meta.Markers.Count == 2 && meta.Markers[0] == new LogMarker(1.5, "Marker 1") && meta.Markers[1] == new LogMarker(3, "Knock: -2.8° at 4,500 rpm \"x\"", true) && meta.Samples == 4, "markers: kept beside the log with the time from its first sample");
            check(File.ReadAllLines(w.CsvPath).Length == 5, "markers: the CSV itself is as before");
            LogMeta.SaveMarkers(w.CsvPath, meta.Markers.Skip(1).Append(new(0.25, "By hand, 3rd gear")));
            var again = LogMeta.ForCsv(w.CsvPath)!;
            check(again.Markers.Count == 2 && again.Markers[0].Text == "By hand, 3rd gear" && again.Samples == 4 && again.Columns.Count == 1, "markers: changed later without losing the rest of the file");
            var other = Path.Combine(dir, "datalog1.csv");
            File.WriteAllText(other, "Time (sec),RPM (RPM)\n0,1000\n1,2000\n");
            LogMeta.SaveMarkers(other, new[] { new LogMarker(0.5, "here") });
            check(LogMeta.ForCsv(other)!.Markers.Single().Text == "here" && LogMeta.ForCsv(other)!.CalId == null, "markers: a log from another tool can have them too");
        }
        finally { Directory.Delete(dir, true); }
    }

    // ------------------------------------------------------------ other tools' logs

    /// <summary>Newer Accessports keep their logs as .csv.gz.</summary>
    private static void Compressed(Action<bool, string> check, byte[] csv)
    {
        static byte[] Gz(byte[] b) { var m = new MemoryStream(); using (var z = new GZipStream(m, CompressionLevel.Optimal, true)) z.Write(b); return m.ToArray(); }
        string? Why(Action a) { try { a(); return null; } catch (InvalidDataException e) { return e.Message; } }
        var dir = Path.Combine(Path.GetTempPath(), "raytuned-gz-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string Put(string name, byte[] b) { var p = Path.Combine(dir, name); File.WriteAllBytes(p, b); return p; }
            var gz = Gz(csv);
            LoggedData plain = LoggedData.Load(Put("a.csv", csv)), packed = LoggedData.Load(Put("datalog1.csv.gz", gz));
            check(packed.RowCount == 20 && !packed.CutShort && packed.Headers.SequenceEqual(plain.Headers) && packed.Source == plain.Source
                && Enumerable.Range(0, plain.ColCount).All(c => packed.Column(c).SequenceEqual(plain.Column(c))), "compressed log: reads exactly like the plain one");
            check(LoggedData.Load(Put("saved.csv", gz)).RowCount == 20, "compressed log: opens when it was saved as plain .csv");
            check(LogReader.Unpack(csv, out bool cut) == csv && !cut, "compressed log: a plain one is left alone");
            check(LogReader.Unpack(Gz(csv[..500]).Concat(Gz(csv[500..])).ToArray(), out cut).SequenceEqual(csv) && !cut, "compressed log: one written in several parts comes out whole");

            // Enough rows that a cut lands in the middle of the numbers.
            var rnd = new Random(7);
            var rows = new StringBuilder("Time (sec),RPM (rpm)\n");
            for (int i = 0; i < 4000; i++) rows.Append(FormattableString.Invariant($"{i * 0.05:0.00},{rnd.Next(1000, 7000)}\n"));
            var big = Gz(Encoding.ASCII.GetBytes(rows.ToString()));
            var all = LoggedData.Load(Put("b.csv.gz", big));
            bool right = true; var kept = new List<int>();
            foreach (int keep in new[] { big.Length - 1, big.Length - 9, big.Length - 100, big.Length / 2, big.Length / 2 + 1, big.Length / 2 + 2 })
            {
                var part = LoggedData.Load(Put("c.csv.gz", big[..keep]));
                right &= part.CutShort && part.With(Array.Empty<MathChannel>()).CutShort && part.Column(1).SequenceEqual(all.Column(1).Take(part.RowCount)); kept.Add(part.RowCount);
            }
            // Losing only the ending leaves every row.
            check(all.RowCount == 4000 && right && kept[0] == 4000 && kept.Skip(2).All(n => n is > 1000 and < 4000), $"compressed log: one that was cut short says so, and has no half-read numbers in it ({string.Join(", ", kept)} rows)");
            var bad = (byte[])big.Clone(); bad[bad.Length / 2] ^= 0x55;
            check(Why(() => LogReader.Unpack(bad, out _))?.Contains("damaged") == true && Why(() => LogReader.Unpack(gz[..12], out _))?.Contains("damaged") == true, "compressed log: a damaged one is refused");
            check(Why(() => LogReader.Unpack(Gz(new byte[LogReader.MaxUnpacked + 1]), out _))?.Contains("too big") == true && Why(() => LogReader.Unpack(gz, out _, csv.Length)) == null
                && Why(() => LogReader.Unpack(gz, out _, csv.Length - 1))?.Contains("too big") == true, "compressed log: a small file that unpacks to something huge is refused");

            check(DataLogger.NameOf(@"C:\x\datalog1.csv.gz") == "datalog1" && DataLogger.NameOf(@"C:\x\datalog1.csv") == "datalog1" && DataLogger.MetaFor(@"C:\x\datalog1.csv.gz") == @"C:\x\datalog1.meta.json", "compressed log: its name and its markers file");
            check(new[] { "a.csv.gz", "A.CSV.GZ", "a.csv", "a.txt", "a.log" }.All(DataLogger.LooksLikeLog) && !new[] { "a.bin", "a.hex", "a.rom", "gz" }.Any(DataLogger.LooksLikeLog), "compressed log: dropped on the window, it opens as a log and a ROM as a ROM");
            var list = new DataLogger(dir).List().Select(Path.GetFileName).ToList();
            check(list.Count == 5 && list.Contains("datalog1.csv.gz") && list.Contains("a.csv"), $"compressed log: listed with the others, once each ({string.Join(", ", list)})");
        }
        finally { Directory.Delete(dir, true); }
    }

    public static void Import(Action<bool, string> check)
    {
        // The header row of a real Accessport file, as published in github.com/brarm/log-dive, with values made up here.
        const string cobb = "Time (sec),AF Correction 1 (%),AF Correction 3 (%),AF Learning 1 (%),AF Sens 1 Ratio (AFR),AF Sens 3 Volts (V),Accel Position (%),Baro Pressure (psi),Boost (psi),Calculated Load (g/rev),Clutch Sw (on/off),Comm Fuel Final (AFR),Coolant Temp (F),Dyn Adv Mult (DAM),Dynamic Adv Lrn (°),Feedback Knock (°),Fine Knock Learn (°),Fuel Economy (mpg),Fuel Pump Duty (%),Gear Position (Gear),Idle Airflow (g/s),Idle Spd Target (RPM),Idle Speed Error (RPM),Ignition Timing (°),Inj Duty Cycle (%),Intake Temp (F),MAF (g/s),MAF Volts (V),Man Abs Press (psi),RPM (RPM),RPM Delta (RPM),Req Torque (Nm),SI Drive Mode (raw),TD Boost Error (psi),Target Boost Final Rel SL (psi),Throttle Pos (%),Vehicle Speed (mph),Wastegate Duty (%),AP Info:[AP3-SUB-003 v1.7.4.1-17436][2014 USDM Impreza WRX STI COBB Custom Features][Reflash: Stage 2 v300]";
        string Row(double t) => string.Join(",", new[] { N(t), "3.1", "0", "-1.6", "11.2", "0.7", "100", "14.3", "15.5", "2.4", "on", "11.1", "194", "1", "3", "-1.4", "-0.7", "9", "100", "3", "0", "700", "0", "18.5", "80", "77", "210", "3.9", "29.8", N(3000 + 1000 * t), "0", "350", "2", "0.4", "16.1", "99", "61", "44", "0" });
        var text = string.Join("\r\n", new[] { cobb }.Concat(Enumerable.Range(0, 20).Select(i => Row(i * 0.17)))) + "\r\n";
        var d = LoggedData.Parse(LogReader.Lines(Encoding.Latin1.GetBytes(text)));
        check(d.RowCount == 20 && d.ColCount == 38 && Near(d.TimeS[19], 3.23, 1e-9), "COBB: time in seconds, and the label column is left out");
        check(d.Source is { Tool: "COBB Accessport", Car: "2014 USDM Impreza WRX STI", Map: "Stage 2 v300" }, $"COBB: names the car and the map ({d.Source})");
        check(d.Headers.Contains("Feedback Knock (°)"), "COBB: degree signs in Latin-1 come through");
        var want = new (string Role, double Value)[] { ("rpm", 3000), ("throttle", 99), ("pedal", 100), ("maf", 210), ("mafv", 3.9), ("boost", 15.5), ("map", 29.8), ("baro", 14.3), ("targetBoost", 16.1), ("afr", 11.2 / 14.7), ("cmdAfr", 11.1 / 14.7), ("stft", 3.1), ("ltft", -1.6), ("dam", 1), ("fbkc", -1.4), ("flkc", -0.7), ("timing", 18.5), ("coolant", 194), ("iat", 77), ("load", 2.4), ("wgdc", 44), ("speed", 61) };
        var wrong = want.Where(w => !Near(d.Get(w.Role, 0), w.Value, 1e-6)).Select(w => $"{w.Role}={d.Get(w.Role, 0)}").ToList();
        check(wrong.Count == 0, $"COBB: all {want.Length} channels RayTuned uses are recognised {string.Join(", ", wrong)}");
        check(d.At(0, d.Headers.ToList().IndexOf("Clutch Sw (on/off)")) == 1, "COBB: on and off read as 1 and 0");
        check(LogAnalyzer.Analyze(d).Checks.Count(c => c.State == CheckState.Skipped) == 0 && PullDetector.Find(Cobb(3)).Count == 1, "COBB: every log check runs, and the pull is found");

        LoggedData Cobb(double seconds) => LoggedData.Parse(new[] { cobb }.Concat(Enumerable.Range(0, (int)(seconds / 0.1) + 1).Select(i => Row(i * 0.1))).ToList());

        Compressed(check, Encoding.Latin1.GetBytes(text));

        // EcuTek doesn't publish its layout. An owner says newer files have lines above the header, so these cover the ways that can go.
        var et = LoggedData.Parse(new[] { "EcuTek ProECU data log", "Vehicle: Subaru BRZ", "", "Time (s),Engine Speed (rpm),Accelerator Pedal Position (%),AFR,STFT (%),LTFT (%),MAF Volt (V),Engine Load (g/rev),Knock Correction (deg)", "0.00,3000,100,12.4,1.1,2.2,2.9,1.05,0", "0.05,3040,100,12.5,1.0,2.2,2.95,1.06,-0.7" });
        check(et.RowCount == 2 && Near(et.TimeS[1], 0.05, 1e-9) && Near(et.Get("rpm", 1), 3040, 0) && Near(et.Get("afr", 0), 12.4 / 14.7, 1e-9) && Near(et.Get("mafv", 0), 2.9, 0) && Near(et.Get("load", 1), 1.06, 0) && Near(et.Get("fbkc", 1), -0.7, 0), "other tools: notes above the header are skipped");
        var units = LoggedData.Parse(new[] { "Time,Engine Speed,Manifold Pressure,Coolant Temperature", "s,rpm,kPa,°C", "0.0,900,40,90", "0.1,910,41,90" });
        check(units.Headers[2] == "Manifold Pressure (kPa)" && Near(units.Get("map", 0), 40 * 0.1450377, 1e-6) && Near(units.Get("coolant", 0), 194, 1e-9), "other tools: units on their own line are used");
        var semi = LoggedData.Parse(new[] { "Time [s];Engine Speed [rpm];AFR", "0,00;3000;12,5", "0,10;3100;12,6" });
        check(semi.Headers[1] == "Engine Speed (rpm)" && Near(semi.TimeS[1], 0.1, 1e-9) && Near(semi.Get("afr", 1), 12.6 / 14.7, 1e-9), "other tools: semicolons, decimal commas and square brackets");
        var clock = LoggedData.Parse(new[] { "Log Time,Engine Speed (rpm)", "23:59:59.500,3000", "00:00:00.250,3100", "00:00:01.000,3200" });
        check(Near(clock.TimeS[1], 0.75, 1e-9) && Near(clock.TimeS[2], 1.5, 1e-9), "other tools: time as a clock, past midnight");
        var date = LoggedData.Parse(new[] { "Timestamp\tRPM\tBoost (bar)", "2026-10-01 14:02:03.1\t3000\t1.0", "2026-10-01 14:02:03.4\t3100\t1.1" });
        check(Near(date.TimeS[1], 0.3, 1e-6) && Near(date.Get("boost", 0), 14.50377, 1e-6), "other tools: date and time, tabs between columns");
        var moved = LoggedData.Parse(new[] { "RPM (RPM),Boost (psi),Time (sec)", "3000,10,0", "3100,11,0.2" });
        check(moved.Headers[0] == "Time (sec)" && Near(moved.TimeS[1], 0.2, 1e-9) && Near(moved.Get("rpm", 0), 3000, 0), "other tools: time doesn't have to come first");
        var ms = LoggedData.Parse(new[] { "Time,RPM", "0,3000", "40,3010", "80,3020" });
        var sec = LoggedData.Parse(new[] { "Time,RPM", "0,3000", "1,3010", "2,3020" });
        check(Near(ms.TimeS[2], 0.08, 1e-9) && Near(sec.TimeS[2], 2, 1e-9), "other tools: time without a unit is worked out from its steps");
        check(LoggedData.Parse(new[] { "Time (msec),Engine Speed (rpm)", "0,3000", "40,", "80,30" }).Get("rpm", 1) == null, "RayTuned: an empty cell stays empty");
        string? Why(params string[] l) { try { LoggedData.Parse(l); return null; } catch (InvalidDataException e) { return e.Message; } }
        check(Why("", " ") == "The log is empty." && Why("Dear Ray,", "this is not a log.")!.StartsWith("RayTuned couldn't find") && Why("Name,Color", "a,b", "c,d") != null, "other tools: a file that isn't a log is refused with a reason");
        check(LoggedData.Parse(LogReader.Lines(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Time (sec),RPM\n0,3000\n1,3100")).ToArray())).RowCount == 2, "other tools: UTF-16 text");
    }

    // ------------------------------------------------------------ math channels

    public static void Math_(Action<bool, string> check)
    {
        var d = Drive("Engine Speed (rpm),Boost (psi),Target Boost (psi),A/F Sensor Lambda (lambda),Late (x)", 41, t => $"{N(2000 + 100 * t)},{N(10 + t)},15,0.8,{(t < 1 ? "" : "7")}");
        double At(string f, int row = 40) => MathFormula.Parse(f).Evaluate(d)![row];
        foreach (var (f, v) in new (string, double)[] { ("1 + 2 * 3", 7), ("(1 + 2) * 3", 9), ("2 ^ 3 ^ 2", 512), ("-2 ^ 2", -4), ("10 / 4 - 1", 1.5), ("boost - targetboost", -3), ("[Engine Speed] / 1000", 2.2), ("[boost (psi)] * 2", 24), ("AFR", 11.76), ("max(boost, 11.5) + min(1, 2)", 13), ("abs(boost - targetBoost)", 3), ("if(rpm > 2100, 1, 0)", 1), ("if(rpm <= 2100, 1, 0)", 0), ("rate(rpm)", 100), ("avg(boost, 1)", 11.75), ("sqrt(16) + round(2.6)", 7), ("−3 × 2", -6) })
            check(Near(At(f), v, 1e-6), $"math: {f} = {N(At(f))}");
        check(double.IsNaN(At("1 / (boost - boost)")), "math: dividing by nothing leaves a blank, not a number");
        check(MathFormula.Parse("wgdc * 2").Evaluate(d) == null, "math: a log without the channel says so");
        foreach (var (f, part) in new[] { ("", "missing"), ("1 +", "missing"), ("(1 + 2", "\")\""), ("bost * 2", "no channel called \"bost\""), ("[rpm", "never closed"), ("foo(1)", "no function"), ("min(1)", "takes 2 values"), ("1 2", "can't read"), ("avg(boost, rpm)", "number of seconds"), (new string('(', 500), "too many"), (new string('-', 500), "too many") })
        {
            string? why = null;
            try { MathFormula.Parse(f); } catch (FormatException e) { why = e.Message; }
            check(why?.Contains(part) == true, $"math: \"{(f.Length > 20 ? f[..8] + "…" : f)}\" is refused: {why}");
        }
        var with = d.With(new[] { new MathChannel("Boost", "psi", "boost * 100"), new("Boost error", "psi", "boost - targetboost"), new("Nope", "", "wgdc"), new("Bad", "", "1 +"), new("Twice the error", "psi", "[Boost error] * 2") });
        check(with.ColCount == d.ColCount + 3 && with.Headers[^2] == "Boost error (psi)" && Near(with.At(40, with.ColCount - 1), -6, 1e-9), "math: added after the log's own channels, and one can use another");
        check(Near(with.Get("boost", 40), 12, 1e-9) && with.With(Array.Empty<MathChannel>()).ColCount == d.ColCount, "math: never stands in for a real reading, and comes off again");
        var slow = Drive("Engine Speed (rpm),Boost (psi)", 40, t => ((int)Math.Round(t / 0.05) % 2 == 0) ? $"3000," : ",10");
        check(MathFormula.Parse("rpm * boost").Evaluate(slow)!.Skip(1).All(v => Near(v, 30000, 1e-6)), "math: channels read in turns still combine");
    }

    // ------------------------------------------------------------ comparing and timing

    public static void Compare(Action<bool, string> check)
    {
        LoggedData P(double rate, double boost) => Drive("Engine Speed (rpm),Accelerator Pedal (%),Boost (psi),A/F Sensor Lambda (lambda)", 200, t => $"{N(Math.Min(7000, 2500 + rate * t))},{(2500 + rate * t <= 7050 ? 100 : 0)},{N(boost + (t % 1) * 0.01)},0.78");
        var a = P(800, 14); var b = P(1000, 16);
        var sa = LogStretch.Of(a, PullDetector.Find(a).Single()); var sb = LogStretch.Of(b, PullDetector.Find(b).Single());
        var t = LogCompare.TimeBetween(sa, sb);
        check(t is { FromRpm: 2500, ToRpm: 7000 } && Near(t.Value.SecondsA, 4500 / 800.0, 0.03) && Near(t.Value.SecondsB, 4.5, 0.01), $"compare: time between the same engine speeds ({t})");
        var lanes = LogCompare.Lanes(sa, sb, true);
        var bo = lanes.Single(l => l.Role == "boost");
        check(lanes.Select(l => l.Role).SequenceEqual(new[] { "boost", "afrRatio", "pedal" }) && bo.X[0] == 2500 && bo.X[^1] == 7000 && Near(bo.AverageDifference, 2, 0.02) && Near(bo.MaxB, 16, 0.02) && bo.A.All(double.IsFinite), "compare: both pulls on one engine-speed scale");
        var time = LogCompare.Lanes(sa, sb, false);
        var r = time.Single(l => l.Role == "rpm");
        check(r.X[0] == 0 && Near(r.A[20] - 2500, 800 * r.X[20], 1) && Near(r.B[20] - 2500, 1000 * r.X[20], 1), "compare: by time from the start of each");
        check(double.IsNaN(r.B[^1]) && double.IsFinite(r.A[^1]), "compare: the shorter one stops where it ends");
        var gap = LoggedData.Parse(new[] { "Time (msec),Engine Speed (rpm),Boost (psi)", "0,2000,1", "500,2500,2", "1000,4000,5", "1500,4100,6" });
        var g = LogCompare.Lanes(LogStretch.All(gap), LogStretch.All(gap), true).Single();
        check(double.IsNaN(g.A[g.X.ToList().FindIndex(x => x >= 3000)]), "compare: a long gap is left open, not drawn across");
        check(LogCompare.Lanes(LogStretch.All(gap), LogStretch.All(LoggedData.Parse(new[] { "Time (sec),Coolant (F)", "0,180", "1,181" })), true).Count == 0, "compare: nothing in common gives nothing");

        // 0 to 60 in exactly 6 s: 10 mph a second from a stop that lasts 2 s.
        var run = Drive("Vehicle Speed (mph)", 500, s => N(s < 2 ? 0 : Math.Min(140, (s - 2) * 10)));
        var runs = SpeedRuns.Find(run);
        SpeedRun? R(string n) => runs.SingleOrDefault(x => x.Name == n);
        check(Near(R("0 to 60 mph")?.Seconds, 6, 0.01) && Near(R("0 to 60 mph")?.StartS, 2, 0.051) && Near(R("0 to 100 mph")?.Seconds, 10, 0.01) && Near(R("60 to 130 mph")?.Seconds, 7, 0.01), "times: 0 to 60, 0 to 100, 60 to 130");
        // d = ½·a·t², a = 14.667 ft/s²: 1,320 ft takes 13.416 s, at 134.2 mph.
        check(Near(R("Quarter mile")?.Seconds, 13.416, 0.02) && Near(R("Quarter mile")?.TrapMph, 134.2, 0.3) && Near(R("60 feet")?.Seconds, 2.86, 0.02), "times: the quarter mile and its trap speed");
        var kmh = Drive("Vehicle Speed (km/h)", 300, s => N(s < 2 ? 0 : (s - 2) * 16.09344));
        check(Near(SpeedRuns.Find(kmh).Single(x => x.Name == "0 to 60 mph").Seconds, 6, 0.01), "times: a log in km/h gives the same answer");
        check(SpeedRuns.Find(Drive("Vehicle Speed (mph)", 400, s => N(30 + 20 * Math.Sin(s)))).Count == 0, "times: driving around gives none");
        var lift = SpeedRuns.Find(Drive("Vehicle Speed (mph)", 400, s => N(s < 1 ? 0 : s < 5 ? (s - 1) * 10 : s < 7 ? 40 - (s - 5) * 10 : 20 + (s - 7) * 10)));
        check(lift.Count(x => x.Name == "0 to 30 mph") == 1 && lift.All(x => x.Name != "0 to 60 mph"), "times: backing off partway doesn't count");
        check(SpeedRuns.Find(Drive("Engine Speed (rpm)", 50, _ => "3000")).Count == 0, "times: no speed channel, no times");
    }
}
