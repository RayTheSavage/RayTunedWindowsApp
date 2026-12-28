using System.Globalization;

namespace RayTuned.Core;

/// <summary>
/// Things worth a second look before a tune is saved or written. Warnings only: the tuner decides. Each one compares the tune
/// with the factory ROM (or the car's own backup), so a change made on purpose is named once and nothing else is flagged.
/// </summary>
public static class TuneChecks
{
    /// <summary>Leaner than before by more than this, in lambda, is worth a word. 0.02 is about 0.3 AFR.</summary>
    public const double LeanLambda = 0.02;
    /// <summary>More timing than before by more than this many degrees.</summary>
    public const double AddedTiming = 3;
    /// <summary>"Under load": the upper part of a table's load axis.</summary>
    private const double HighLoad = 0.55;
    /// <summary>The highest manifold pressure the turbo ECUs (FA20, FB16 and FA24) can hold, whatever sensor is fitted (from the MAP Sensor Multiplier notes in Jengacat's definitions).</summary>
    public const double TurboMapCeilingKpa = 256;
    /// <summary>Above this an FA20 or FB16 Overboost Limit can never trigger the cut (from the same definitions).</summary>
    private const double OverboostCeilingKpa = 236;

    /// <param name="against">The ROM to compare with; the tune's factory ROM if it isn't given.</param>
    public static List<string> Run(TuneDocument doc, byte[]? against = null)
    {
        var before = doc.Comparable(against != null && against.Length == doc.Work.Length ? against : doc.Stock);
        var warnings = new List<string>();
        if ((doc.Added?.NotProvenIn(doc.Work) ?? doc.Damaged?.NotWhole) is { } added) warnings.Add(added);
        var light = doc.LightState;
        if (light != FeatureState.Off) warnings.Add(light == FeatureState.Damaged ? doc.Light!.Broken : doc.Light!.NotProvenIn(doc.Work));
        if (light == FeatureState.On && DamLight.AboutStart(doc) is { } start) warnings.Add($"{doc.Light!.Name}: {char.ToLowerInvariant(start[0])}{start[1..]}");
        if (doc.PopsOn) warnings.Add(doc.Pops!.About(doc.PopsNow!.Value));
        if (doc.Flex is { Limit: > FlexSettings.FactoryFuelSystem } flex) warnings.Add($"Flex fuel: runs the ethanol map on up to {flex.Limit}% ethanol. {(doc.MapSwitching!.Turbo ? "The factory fuel system can only feed the engine up to about 30%. Above that it needs more pump, and often more injector." : MapSwitching.FuelNotTested)}");
        var changed = new List<RomTable>();
        foreach (var def in doc.Definition.Tables.GroupBy(t => t.Name).Select(g => g.First()))
            if (!doc.IsSwitch(def) && doc.Table(def.Name) is { } t && Differs(t.Codec, doc.Work, before)) changed.Add(t);

        Fuel(doc, before, changed, warnings);
        Timing(doc, before, changed, warnings);
        RevLimit(doc, before, changed, warnings);
        Boost(doc, before, changed, warnings);

        foreach (var t in changed.Where(AutoTune.IsMafScaling))
        {
            double[] v = t.Codec.Read(doc.Work), old = t.Codec.Read(before);
            for (int i = 1; i < v.Length; i++)
                if (v[i] <= v[i - 1] && old[i] > old[i - 1])
                {
                    var axis = AutoTune.Axis(t)?.Labels(doc.Work);
                    warnings.Add($"{t.Name}: airflow stops rising at {(axis != null && i < axis.Length ? axis[i] + " V" : $"row {i + 1}")}. It should always go up with voltage.");
                    break;
                }
        }
        if (UnmatchedMonitors(doc) is { Count: > 0 } off)
            warnings.Add($"{string.Join("; ", off.Take(4))}{(off.Count > 4 ? $"; and {off.Count - 4} more" : "")}: no longer the same as {(off.Count == 1 ? "its" : "their")} Monitor copy. The ECU checks one against the other while the engine runs, and if they differ it can cut power until the next restart. Make the same change in the table with \"Monitor\" in its name.");
        return warnings;
    }

    private static bool Differs(ValueCodec c, byte[] a, byte[] b) =>
        c.Address >= 0 && c.Address + c.Size <= a.Length && !c.Same(a, b);

    // ---- fuel and timing: the cells under load ----

    private static void Fuel(TuneDocument doc, byte[] before, List<RomTable> changed, List<string> warnings)
    {
        var hits = new List<(RomTable T, Worst W)>();
        foreach (var t in changed)
        {
            if (!t.Name.Contains("Open Loop Fueling", StringComparison.OrdinalIgnoreCase) || HasAny(t.Name, "multiplier", "compensation", "threshold", "floor", "monitor")) continue;
            var unit = t.Codec.Units.ToLowerInvariant();
            bool subtract = HasAny(t.Name, "subtractive");
            // Everything as lambda, so one rule covers a target in AFR and one written as added fuel.
            Func<double, double>? lambda =
                unit.Contains("afr") ? v => v / 14.7
                : unit is "lambda" ? v => v
                : unit.Contains("lambda offset") || unit is "fraction" ? v => 1 / (1 + v)
                : unit.Contains("enrichment") ? v => 1 / (1 + (subtract ? -v : v) / 100)
                : null;
            if (lambda == null) continue;
            if (WorstUnderLoad(t, doc.Work, before, (now, old) => lambda(now) - lambda(old)) is { } w && w.Amount > LeanLambda + 1e-9) hits.Add((t, w));
        }
        Say(hits, warnings, "leaner", w => $"{w.Amount * 14.7:0.0} AFR", "Lean fuel under load burns hot and can damage the engine.");
    }

    private static void Timing(TuneDocument doc, byte[] before, List<RomTable> changed, List<string> warnings)
    {
        var hits = new List<(RomTable T, Worst W)>();
        foreach (var t in changed)
        {
            bool base_ = t.Name.StartsWith("Base Timing", StringComparison.OrdinalIgnoreCase) || t.Name.StartsWith("Primary Ignition", StringComparison.OrdinalIgnoreCase) || t.Name.StartsWith("Knock Correction Advance Max", StringComparison.OrdinalIgnoreCase);
            if (!base_ || HasAny(t.Name, "multiplier", "compensation", "reduction", "rate", "weight", "idle", "minimum", "monitor", "pedal released") || !HasAny(t.Codec.Units, "deg")) continue;
            if (WorstUnderLoad(t, doc.Work, before, (now, old) => now - old) is { } w && w.Amount > AddedTiming + 1e-9) hits.Add((t, w));
        }
        Say(hits, warnings, "more timing", w => $"{w.Amount:0.0}°", "Check a log of a full pull for knock before trusting it.");
    }

    private sealed record Worst(double Amount, double Old, double Now, string Where);

    /// <summary>The cell under load where <paramref name="worse"/> is largest, or null if the table has no load axis.</summary>
    private static Worst? WorstUnderLoad(RomTable t, byte[] rom, byte[] before, Func<double, double, double> worse)
    {
        bool xLoad = CellTracking.Classify(t.X) == AxisKind.Load, yLoad = CellTracking.Classify(t.Y) == AxisKind.Load;
        if (!xLoad && !yLoad) return null;
        var load = (xLoad ? t.X : t.Y)!.Values(rom);
        if (load == null || load.Length == 0) return null;
        double from = load.Max() * HighLoad;
        double[] now = t.Codec.Read(rom), old = t.Codec.Read(before);
        Worst? worst = null;
        for (int r = 0; r < t.Rows; r++)
            for (int c = 0; c < t.Cols; c++)
            {
                if (load[xLoad ? c : r] < from) continue;
                int i = t.Index(r, c);
                double d = worse(now[i], old[i]);
                if (!double.IsFinite(d) || (worst != null && d <= worst.Amount)) continue;
                string At(TableAxis? a, int k) => a?.Labels(rom) is { } l && k < l.Length ? $"{l[k]} {a.Units}".Trim() : "";
                worst = new(d, old[i], now[i], string.Join(", ", new[] { At(t.Y, r), At(t.X, c) }.Where(s => s.Length > 0)));
            }
        return worst;
    }

    private static void Say(List<(RomTable T, Worst W)> hits, List<string> warnings, string what, Func<Worst, string> amount, string why)
    {
        if (hits.Count == 0) return;
        var (t, w) = hits.OrderByDescending(h => h.W.Amount).First();
        string more = hits.Count == 1 ? "" : hits.Count == 2 ? " One other table is too." : $" {hits.Count - 1} other tables are too.";
        if (what == "more timing" && more.Length > 0) more = hits.Count == 2 ? " One other table has it too." : $" {hits.Count - 1} other tables have it too.";
        warnings.Add($"{t.Name}: up to {amount(w)} {what} than before under load ({t.Codec.Format(w.Old)} to {t.Codec.Format(w.Now)} at {w.Where}).{more} {why}");
    }

    // ---- rev limit ----

    private static void RevLimit(TuneDocument doc, byte[] before, List<RomTable> changed, List<string> warnings)
    {
        static bool Limit(RomTable t) => t.Cells == 1 && t.Name.StartsWith("Rev Limit", StringComparison.OrdinalIgnoreCase) && t.Codec.Units.Equals("rpm", StringComparison.OrdinalIgnoreCase);
        double Now(RomTable t) => t.Codec.Read(doc.Work)[0];
        double Old(RomTable t) => t.Codec.Read(before)[0];
        var limits = changed.Where(Limit).ToList();
        if (limits.Count == 0) return;
        var up = limits.Where(t => !HasAny(t.Name, "reset", "resume") && Now(t) > Old(t) + 0.5).OrderByDescending(Now).FirstOrDefault();
        if (up != null) warnings.Add($"{up.Name}: raised from {Old(up):N0} to {Now(up):N0} rpm. Make sure the valvetrain and the rest of the engine are built for it.");

        // The definitions say to move these together: one left behind makes the limiter cut early, or not fully.
        var together = new[] { "Rev Limit RPM", "Rev Limit Full Cut RPM", "Rev Limit Stage 1 RPM", "Rev Limit Stage 2 RPM (Stage 1 Hold)" }.Select(doc.Table).OfType<RomTable>().ToList();
        if (together.Count > 1 && together.Select(Old).Distinct().Count() == 1 && together.Select(Now).Distinct().Count() > 1)
            warnings.Add($"The rev limit tables no longer agree: {string.Join(", ", together.Select(t => $"{t.Name} {Now(t):N0}"))}. They were all {Old(together[0]):N0} rpm, and they work as a set.");

        foreach (var (limit, back) in new[] { ("Rev Limit RPM", "Rev Limit Reset RPM"), ("Rev Limit Full Cut RPM", "Rev Limit Full Cut Reset RPM"), ("Rev Limit (Fuel Cut)", "Rev Limit Resume") })
            if (doc.Table(limit) is { } a && doc.Table(back) is { } b && a.Cells == 1 && b.Cells == 1 && Now(b) > Now(a) && Old(b) <= Old(a))
                warnings.Add($"{back} ({Now(b):N0} rpm) is above {limit} ({Now(a):N0} rpm). Fuel has to come back below the limit, not above it.");
    }

    // ---- boost ----

    /// <summary>A pressure in kPa absolute, whichever way the table writes it. Null for a unit that doesn't say.</summary>
    internal static double? KpaAbs(double v, string units)
    {
        var u = units.ToLowerInvariant();
        return u.Contains("gauge") ? v / 0.1450377 + 101.325 : u.StartsWith("kpa abs") ? v : u.StartsWith("psia") ? v / 0.1450377 : null;
    }

    private static string Psi(double kpa) => $"{(kpa - 101.325) * 0.1450377:0.0} psi";

    private static void Boost(TuneDocument doc, byte[] before, List<RomTable> changed, List<string> warnings)
    {
        bool moved(string name) => changed.Any(t => t.Name == name);
        double? Max(string name, byte[] rom) => doc.Table(name) is { } t ? t.Codec.Read(rom).Select(v => KpaAbs(v, t.Codec.Units)).Max() : null;

        // What can be read: the sensor's own range, and on the older ECUs the highest number the ECU can hold.
        double? sensor = null;
        if (doc.Table("MAP Sensor Multiplier") is { } mul && doc.Table("MAP Sensor Offset") is { } off && mul.Codec.Units.StartsWith("kPa") && off.Codec.Units.StartsWith("kPa"))
        {
            double volts = doc.Table("MAP Sensor Voltage High Limit (P0108)") is { } hi && hi.Codec.Read(doc.Work)[0] is > 1 and < 5 and var h ? h : 5;
            sensor = mul.Codec.Read(doc.Work)[0] * volts + off.Codec.Read(doc.Work)[0];
        }
        // The definitions for the earliest FA20 (the SH7059) don't say, so it goes by its sensor alone.
        bool turbo = doc.Status.Layout is { Method: EcuMethod.Hitachi } l && l != RomLayout.Sh7059;
        double? ceiling = turbo ? Math.Min(sensor ?? TurboMapCeilingKpa, TurboMapCeilingKpa) : sensor;

        // Each map has its own target and its own cut.
        int maps = doc.MapsOn ? doc.MapSwitching!.Maps : 1;
        foreach (var (name, cut) in Enumerable.Range(1, maps).SelectMany(m => new[] { "Target Boost", "Target Boost (Electronic Wastegate)" }.Select(n => (doc.NameIn(n, m), doc.NameIn("Overboost Limit", m)))))
        {
            if (Max(name, doc.Work) is not { } top) continue;
            if (ceiling is { } c && top > c + 0.5 && !(Max(name, before) > c + 0.5) && (moved(name) || moved("MAP Sensor Multiplier") || moved("MAP Sensor Offset")))
                warnings.Add($"{name}: goes up to {Psi(top)}, but the ECU can't read more than {Psi(c)} {(turbo && c >= TurboMapCeilingKpa - 0.5 ? "whatever sensor is fitted" : "with this MAP sensor and its scaling")}. Above that it can't see or control boost.");
            else if (moved(name) && AboveOverboost(doc, doc.Work, name, cut) is { } at && !(AboveOverboost(doc, before, name, cut) is { } was && was.Target - was.Limit > at.Target - at.Limit - 1))
                warnings.Add($"{name}: is above the overboost cut at {at.Rpm:N0} rpm ({Psi(at.Target)}, and the cut starts at about {Psi(at.Limit)}). Raise {cut} to match, or the ECU will cut power.");
        }
        foreach (var cut in Enumerable.Range(1, maps).Select(m => doc.NameIn("Overboost Limit", m)))
            if (turbo && moved(cut) && Max(cut, doc.Work) > OverboostCeilingKpa + 0.5 && !(Max(cut, before) > OverboostCeilingKpa + 0.5))
                warnings.Add($"{cut}: above {Psi(OverboostCeilingKpa)} the ECU's overboost cut can never act, because its pressure reading stops first. There'd be nothing to protect the engine from too much boost.");
        if (doc.MapsOn || doc.RollingOn) { LaunchBoost(doc, warnings); LaunchInGear(doc, warnings); }
    }

    /// <summary>A launch boost target that the torque limit of a gear doesn't let the ECU aim for. Timing would stay pulled until the time limit.</summary>
    private static void LaunchInGear(TuneDocument doc, List<string> warnings)
    {
        if (doc.GearLimits is not { } limits || !doc.IsChanged(limits) || doc.Table("Launch Boost Target") is not { } target || doc.Table(MapSwitching.FirstTable) is not { } speed || doc.Table("Launch Timing Pull Limit") is not { } pull) return;
        double[] torque = doc.Values(limits), stock = doc.StockValues(limits), rpm = doc.Values(speed), most = doc.Values(pull);
        double From(string table) => doc.Table(table) is { } t ? doc.Values(t)[0] : 0;
        void Look(RomTable t, int map, IEnumerable<int> gears, double low, double high)
        {
            double want = doc.Values(t)[map];
            var under = new List<(string Gear, double Boost)>();
            foreach (int g in gears.Where(g => torque[g] < stock[g]))
            {
                if (GearTorque.BoostWith(doc, torque[g], map + 1) is not { } boost) return;
                double[] at = boost.Select(b => b.Rpm).ToArray(), psi = boost.Select(b => b.Boost).ToArray();
                double best = at.Where(a => a > low && a < high).Append(low).Append(high).Max(a => At(at, psi, a));
                if (best < want - 0.05) under.Add((GearTorque.Rows[g], best));
            }
            if (under.Count > 0 && KpaAbs(want, t.Codec.Units) is { } w && KpaAbs(under.Min(u => u.Boost), doc.Table("Target Boost")!.Codec.Units) is { } l)
                warnings.Add($"{t.Name}: {(doc.MapsOn ? $"map {map + 1} asks for" : "is")} {Psi(w)}, but with {limits.Codec.Name} at {string.Join(", ", under.Select(u => u.Gear))} the ECU aims for about {Psi(l)} at most. Boost may never get there, and then timing stays pulled until the time limit.");
        }
        for (int i = 0; i < rpm.Length; i++)
        {
            if (most[i] <= 0) continue;
            Look(target, i, new[] { 0 }, rpm[i], rpm[i]);   // standing still
            if (doc.RollingWorks && doc.Table(RollingLaunch.BoostTable) is { } rolling) Look(rolling, i, Enumerable.Range(1, limits.Rows - 1), From("Rolling Launch Lowest RPM"), From("Rolling Launch Highest RPM"));
        }
    }

    /// <summary>A launch boost target the overboost cut would stop first.</summary>
    private static void LaunchBoost(TuneDocument doc, List<string> warnings)
    {
        if (doc.Table("Launch Boost Target") is not { } target || doc.Table(MapSwitching.FirstTable) is not { } speed || doc.Table("Launch Timing Pull Limit") is not { } pull) return;
        double[] want = doc.Values(target), rpm = doc.Values(speed), most = doc.Values(pull);
        // A rolling launch holds whatever speed the engine is at, so the lowest limit in its range counts.
        var rolling = doc.RollingWorks ? doc.Table(RollingLaunch.BoostTable) : null;
        double From(string table) => doc.Table(table) is { } t ? doc.Values(t)[0] : 0;
        double low = From("Rolling Launch Lowest RPM"), high = From("Rolling Launch Highest RPM");
        for (int i = 0; i < want.Length; i++)
        {
            if (most[i] <= 0 || doc.Table(doc.NameIn("Overboost Limit", i + 1)) is not { } o || CellTracking.Classify(o.Y) != AxisKind.Rpm) continue;
            double[] axis = o.Y!.Values(doc.Work)!, limits = doc.Values(o);
            void Look(RomTable t, double asked, IEnumerable<double> speeds)
            {
                var (at, limit) = speeds.Select(s => (Rpm: s, Limit: At(axis, limits, s))).MinBy(x => x.Limit);
                if (KpaAbs(asked, t.Codec.Units) is { } w && KpaAbs(limit, o.Codec.Units) is { } l && w > l)
                    warnings.Add($"{t.Name}: {(want.Length > 1 ? $"map {i + 1} asks for" : "is")} {Psi(w)}, but {(want.Length > 1 ? "its" : "the")} overboost limit at {at:N0} rpm is {Psi(l)}. The ECU will cut power before it gets there.");
            }
            // A phone can pick any of its speeds on a map whose launch control is on, so the lowest limit among them counts too.
            const double from = AddedCode.LowestPhoneRpm, to = AddedCode.HighestPhoneRpm;
            Look(target, want[i], doc.PhoneRpm && rpm[i] < doc.Launch?.RevLimit(doc.Work) ? axis.Where(a => a > from && a < to).Append(from).Append(to).Append(rpm[i]) : new[] { rpm[i] });
            if (rolling != null && high >= low) Look(rolling, doc.Values(rolling)[i], axis.Where(a => a > low && a < high).Append(low).Append(high));
        }
    }

    /// <summary>The engine speed where a boost target is furthest over the overboost cut (the limit plus 26.7 kPa), or null if it never is.</summary>
    private static (double Rpm, double Target, double Limit)? AboveOverboost(TuneDocument doc, byte[] rom, string target, string limit)
    {
        if (doc.Table(target) is not { } t || doc.Table(limit) is not { } o || CellTracking.Classify(t.Y) != AxisKind.Rpm || CellTracking.Classify(o.Y) != AxisKind.Rpm) return null;
        double[] rpm = t.Y!.Values(rom)!, limitRpm = o.Y!.Values(rom)!, v = t.Codec.Read(rom), lim = o.Codec.Read(rom);
        (double Rpm, double Target, double Limit)? worst = null;
        for (int r = 0; r < t.Rows; r++)
        {
            if (KpaAbs(Enumerable.Range(0, t.Cols).Max(c => v[t.Index(r, c)]), t.Codec.Units) is not { } want || KpaAbs(At(limitRpm, lim, rpm[r]), o.Codec.Units) is not { } l) return null;
            l += 26.7;
            if (want > l && (worst == null || want - l > worst.Value.Target - worst.Value.Limit)) worst = (rpm[r], want, l);
        }
        return worst;
    }

    internal static double At(double[] x, double[] y, double at)
    {
        if (at <= x[0]) return y[0];
        for (int i = 1; i < x.Length; i++)
            if (at <= x[i]) return y[i - 1] + (y[i] - y[i - 1]) * (at - x[i - 1]) / (x[i] - x[i - 1]);
        return y[^1];
    }

    private static bool HasAny(string s, params string[] words) => words.Any(w => s.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Torque tables that matched their Monitor copy in the factory ROM and don't any more. The ECU keeps a second copy of these
    /// for its torque check, and a definition names it after the main table: "X" and "X (Monitor)", or "X (Y)" and "X (Y, Monitor)".
    /// </summary>
    public static List<string> UnmatchedMonitors(TuneDocument doc)
    {
        // Newer definitions have a switch that turns the check off. A tune that uses it doesn't need the copies to match.
        if (doc.IsChanged("Torque Monitor Cross-Check Disable")) return new();
        var names = doc.Definition.Tables.Select(t => t.Name).ToHashSet();
        var off = new List<string>();
        foreach (var copy in names.Where(n => n.EndsWith("Monitor)", StringComparison.Ordinal)))
        {
            var main = copy.Replace(", Monitor)", ")").Replace(" (Monitor)", "");
            if (main == copy || !names.Contains(main) || (!doc.IsChanged(main) && !doc.IsChanged(copy))) continue;
            if (doc.Table(main)?.Codec is not { } a || doc.Table(copy)?.Codec is not { } b || a.Size != b.Size) continue;
            bool Same(byte[] rom) => rom.AsSpan(a.Address, a.Size).SequenceEqual(rom.AsSpan(b.Address, b.Size));
            if (Same(doc.Stock) && !Same(doc.Work)) off.Add(main);
        }
        return off;
    }
}
