namespace RayTuned.Core;

/// <summary>A proposed change to one table cell: the current and suggested value, how many log samples backed it, and a
/// detail number (the average fuel correction in %, or the timing the ECU pulled there).</summary>
public sealed record CellChange(int Row, int Col, double Current, double Suggested, int Samples, double Detail)
{
    public double Delta => Suggested - Current;
    public double ChangePct => Current != 0 ? (Suggested / Current - 1) * 100 : 0;
    public bool Changed => Math.Abs(Suggested - Current) > 1e-9;
    /// <summary>Moved only to blend smoothly into its neighbours; no samples of its own.</summary>
    public bool Blended => Changed && Samples == 0;
}

public enum AutoTuneKind { None, MafScaling, IgnitionTiming }

/// <summary>What auto-tune makes of a log for one table: the suggested cells and, always, a plain explanation.</summary>
public sealed record AutoTuneResult(AutoTuneKind Kind, IReadOnlyList<CellChange> Changes, string Message, int UsedSamples)
{
    public bool HasChanges => Changes.Any(c => c.Changed);
}

/// <summary>
/// Turns logged data into per-cell suggestions, only for the two jobs a log can answer directly:
///   • MAF scaling, from closed-loop fuel trims (or measured ÷ commanded fuel when the log has the commanded value);
///   • ignition timing, from where the ECU pulled timing for knock.
/// Every other table (boost and fuel targets, limits, cams…) holds a goal somebody chose, and a log can't say what the
/// goal should be — so those get measured values laid over them, never a suggested number.
/// </summary>
public static class AutoTune
{
    /// <summary>True for a MAF scaling curve: one voltage axis, airflow values.</summary>
    public static bool IsMafScaling(RomTable t)
    {
        if (t.Cells <= 1 || (t.Rows > 1 && t.Cols > 1)) return false;
        if (CellTracking.Classify(Axis(t)) != AxisKind.MafVoltage) return false;
        var units = t.Codec.Units.ToLowerInvariant();
        return units.Contains("g/s") || units.Contains("gram") || t.Name.Contains("scaling", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True for a main ignition timing map: rpm by g/rev, in degrees, and not a knock or compensation table.</summary>
    public static bool IsIgnitionTiming(RomTable t)
    {
        var x = CellTracking.Classify(t.X);
        var y = CellTracking.Classify(t.Y);
        if (!((x == AxisKind.Rpm && y == AxisKind.Load) || (x == AxisKind.Load && y == AxisKind.Rpm))) return false;
        var n = t.Name.ToLowerInvariant();
        if (n is "base timing" or "base timing a" or "base timing b") return true;   // the main maps on an FR-S / BRZ / 86
        // On a WRX only "Primary Ignition …": its many "… Timing …" tables are trims, caps and blends of that one.
        if (!n.Contains("ignition") || n.Contains("timing")) return false;
        return !new[] { "knock", "correction", "compensation", "limit", "max", "min", "cam", "avcs target", "injection", "idle", "adder", "retard", "torque", "threshold" }.Any(n.Contains);
    }

    public static AutoTuneKind KindOf(RomTable t) =>
        IsMafScaling(t) ? AutoTuneKind.MafScaling : IsIgnitionTiming(t) ? AutoTuneKind.IgnitionTiming : AutoTuneKind.None;

    public static AutoTuneResult Suggest(RomTable table, byte[] rom, IChannelRows log)
    {
        var kind = KindOf(table);
        if (kind == AutoTuneKind.None)
            return new(kind, Array.Empty<CellChange>(),
                "This table holds a target or limit you choose, so a log can't say what it should be. The logged values are shown over the cells to help you decide.", 0);
        if (log.RowCount == 0)
            return new(kind, Array.Empty<CellChange>(), "There are no samples yet.", 0);
        var current = table.Codec.Read(rom);
        return kind == AutoTuneKind.MafScaling
            ? MafTuner.Suggest(table, rom, log, current)
            : KnockTimingAdvisor.Suggest(table, rom, log, current);
    }

    internal static TableAxis? Axis(RomTable t) => t.Cols == 1 ? t.Y ?? t.X : t.X ?? t.Y;
}

public sealed record MafTuneOptions
{
    /// <summary>A breakpoint needs at least this many samples before it moves.</summary>
    public int MinSamples { get; init; } = 10;
    /// <summary>Never move a breakpoint more than this percent in one pass: log again and repeat.</summary>
    public double MaxChangePct { get; init; } = 10;
    public double WarmCoolantF { get; init; } = 180;
    public double MaxPedal { get; init; } = 40;
    public double MaxBoostPsi { get; init; } = 2;
    /// <summary>Airflow counts as steady when the sensor moves less than this (V) over about a quarter second.</summary>
    public double SteadyVolts { get; init; } = 0.06;
}

/// <summary>
/// MAF scaling from a log. In closed loop the ECU holds the mixture and its trims say how wrong the airflow number was:
/// trims adding fuel mean the curve reads low, so raise it. At full throttle the trims don't apply, so those samples
/// count only when the log has both a measured and a real commanded mixture.
/// </summary>
public static class MafTuner
{
    /// <summary>The airflow correction for one sample, or null if it says nothing about the MAF. Mixtures in lambda, trims in %.</summary>
    public static double? FactorFor(double? lambda, double? commanded, double? stft, double? ltft, bool closedLoop)
    {
        if (commanded is double cmd && cmd < 0.97)
            return lambda is double m && m > 0 && cmd > 0 ? m / cmd : null;
        if (!closedLoop || (stft == null && ltft == null)) return null;
        return 1 + ((stft ?? 0) + (ltft ?? 0)) / 100;
    }

    /// <summary>New curve values from per-breakpoint factors: capped, blended into the untouched part, and still rising.</summary>
    public static double[] Shape(double[] current, double[] factor, bool[] known, double maxChangePct)
    {
        int n = current.Length;
        double cap = maxChangePct / 100;
        var f = new double[n];
        for (int i = 0; i < n; i++) f[i] = known[i] ? Math.Clamp(factor[i], 1 - cap, 1 + cap) - 1 : 0;

        // Even out sample noise between neighbours that both have data.
        var s = (double[])f.Clone();
        for (int i = 0; i < n; i++)
        {
            if (!known[i]) continue;
            double sum = f[i] * 2, w = 2;
            if (i > 0 && known[i - 1]) { sum += f[i - 1]; w++; }
            if (i < n - 1 && known[i + 1]) { sum += f[i + 1]; w++; }
            s[i] = sum / w;
        }
        // Fade out over the next few breakpoints instead of leaving a step where the data ends; fill gaps in between.
        const int fade = 4;
        var g = (double[])s.Clone();
        for (int i = 0; i < n; i++)
        {
            if (known[i]) continue;
            int lo = i - 1, hi = i + 1;
            while (lo >= 0 && !known[lo]) lo--;
            while (hi < n && !known[hi]) hi++;
            double a = lo >= 0 ? s[lo] * Math.Max(0, 1 - (i - lo) / (double)fade) : 0;
            double b = hi < n ? s[hi] * Math.Max(0, 1 - (hi - i) / (double)fade) : 0;
            g[i] = lo >= 0 && hi < n && hi - lo <= fade ? s[lo] + (s[hi] - s[lo]) * (i - lo) / (hi - lo) : a + b;
            g[i] = Math.Clamp(g[i], -cap, cap);
        }

        // The curve must keep rising with voltage: where a pair would cross, give both the same correction.
        for (int pass = 0; pass < 500; pass++)
        {
            bool ok = true;
            for (int i = 1; i < n; i++)
            {
                if (current[i] <= current[i - 1] || current[i] * (1 + g[i]) > current[i - 1] * (1 + g[i - 1]) + 1e-9) continue;
                g[i] = g[i - 1] = (g[i] + g[i - 1]) / 2;
                ok = false;
            }
            if (ok) return current.Select((c, i) => c * (1 + g[i])).ToArray();
        }
        return (double[])current.Clone();
    }

    public static AutoTuneResult Suggest(RomTable table, byte[] rom, IChannelRows log, double[] current, MafTuneOptions? options = null)
    {
        var opt = options ?? new MafTuneOptions();
        AutoTuneResult Nothing(string why) => new(AutoTuneKind.MafScaling, Array.Empty<CellChange>(), why, 0);

        var volts = AutoTune.Axis(table)?.Values(rom);
        if (volts == null || volts.Length != current.Length) return Nothing("RayTuned couldn't read this table's voltage axis.");
        if (!log.Has("mafv")) return Nothing("Log \"MAF Sensor Voltage\" to use this: it's what this table is looked up by.");
        bool trims = log.Has("stft") || log.Has("ltft");
        bool openLoop = log.Has("afr") && log.Has("cmdAfr");
        if (!trims && !openLoop) return Nothing("Log the short- and long-term fuel trims to use this. They show how far off the airflow numbers are.");
        bool canSeeLoad = log.Has("pedal") || log.Has("throttle") || log.Has("boost") || log.Has("afr");
        if (!canSeeLoad) return Nothing("Log throttle (or pedal) with the fuel trims, so RayTuned can tell cruising from full throttle.");

        int n = volts.Length;
        var sum = new double[n];
        var weight = new double[n];
        var count = new int[n];
        int used = 0, cold = 0, unsteady = 0, heavy = 0;
        for (int r = 0; r < log.RowCount; r++)
        {
            if (log.Get("mafv", r) is not double v || v <= 0) continue;
            if (log.Get("coolant", r) is double ect && ect < opt.WarmCoolantF) { cold++; continue; }

            double? lambda = log.Get("afr", r), cmd = log.Get("cmdAfr", r);
            bool light = (log.Get("pedal", r) ?? log.Get("throttle", r)) is not double p || p < opt.MaxPedal;
            bool lowBoost = log.Get("boost", r) is not double b || b < opt.MaxBoostPsi;
            // A mixture far from stoich means fuel cut (lifting off) or enrichment: the trims aren't in charge there.
            bool nearStoich = lambda is not double l || l is > 0.92 and < 1.08;
            bool closed = light && lowBoost && nearStoich;
            if (FactorFor(lambda, cmd, log.Get("stft", r), log.Get("ltft", r), closed) is not double f) { if (!closed) heavy++; continue; }
            if (f is < 0.6 or > 1.4) continue;
            if (!Steady(log, r, v, opt.SteadyVolts)) { unsteady++; continue; }

            used++;
            foreach (var (i, w) in Split(volts, v)) { sum[i] += f * w; weight[i] += w; if (w >= 0.25) count[i]++; }
        }

        var known = new bool[n];
        var factor = new double[n];
        for (int i = 0; i < n; i++)
        {
            factor[i] = weight[i] > 0 ? sum[i] / weight[i] : 1;
            known[i] = count[i] >= opt.MinSamples;
        }

        var notes = new List<string>();
        if (cold > 0) notes.Add($"{cold:N0} cold-engine");
        if (unsteady > 0) notes.Add($"{unsteady:N0} changing-throttle");
        if (heavy > 0) notes.Add($"{heavy:N0} boost, full-throttle or fuel-cut");
        string left = notes.Count > 0 ? $" Left out: {string.Join(", ", notes)} samples." : "";
        if (!known.Any(k => k))
            return new(AutoTuneKind.MafScaling, Seen(), $"Not enough steady, warm cruising in this log to suggest anything ({used:N0} usable samples).{left}", used);

        // Make sure what's stored still rises after rounding; if it can't, don't suggest a broken curve.
        var next = Shape(current, factor, known, opt.MaxChangePct);
        var stored = next.Select(table.Codec.Quantize).ToArray();
        for (int i = 1; i < n; i++)
            if (current[i] > current[i - 1] && stored[i] <= stored[i - 1])
                return new(AutoTuneKind.MafScaling, Seen(), "The log's corrections would make this curve stop rising, so nothing is suggested. Check for an air leak or a bad log first.", used);

        var changes = Enumerable.Range(0, n).Select(i => Cell(i, next[i])).ToList();
        string open = log.Has("afr") && !log.Has("cmdAfr")
            ? " Full throttle isn't covered: this log has no commanded fuel to compare with." : "";
        return new(AutoTuneKind.MafScaling, changes,
            $"From fuel trims in {used:N0} steady, warm samples. At most {opt.MaxChangePct:0}% per pass: apply, log again, repeat until trims stay within ±3%.{open}{left}", used);

        CellChange Cell(int i, double v) => new(table.Cols == 1 ? i : 0, table.Cols == 1 ? 0 : i, current[i], v, count[i], (factor[i] - 1) * 100);
        List<CellChange> Seen() => Enumerable.Range(0, n).Where(i => count[i] > 0).Select(i => Cell(i, current[i])).ToList();
    }

    /// <summary>Airflow has been steady for about a quarter second either side of the row.</summary>
    private static bool Steady(IChannelRows log, int r, double v, double limit)
    {
        double t = log.TimeOf(r);
        for (int j = r - 1; j >= 0 && t - log.TimeOf(j) <= 0.25; j--) if (log.Get("mafv", j) is double a && Math.Abs(a - v) > limit) return false;
        for (int j = r + 1; j < log.RowCount && log.TimeOf(j) - t <= 0.25; j++) if (log.Get("mafv", j) is double a && Math.Abs(a - v) > limit) return false;
        return true;
    }

    private static IEnumerable<(int, double)> Split(double[] axis, double v)
    {
        for (int i = 0; i < axis.Length - 1; i++)
            if (axis[i + 1] > axis[i] && v >= axis[i] && v <= axis[i + 1])
            {
                double f = (v - axis[i]) / (axis[i + 1] - axis[i]);
                if (f < 1) yield return (i, 1 - f);
                if (f > 0) yield return (i + 1, f);
                yield break;
            }
    }
}

public sealed record KnockTimingOptions
{
    /// <summary>Corrections smaller than this (deg) are treated as noise.</summary>
    public double ReactAt { get; init; } = -1.0;
    /// <summary>One correction this deep is enough to act on; smaller ones must repeat.</summary>
    public double ActAt { get; init; } = -2.1;
    public int MinEvents { get; init; } = 2;
    /// <summary>Never pull more than this (deg) in one pass. Knock deeper than this needs a mechanical or fuel check first.</summary>
    public double MaxPullDeg { get; init; } = 5.0;
}

/// <summary>
/// Suggests pulling ignition timing where a log shows the ECU doing it. Feedback correction counts where it begins,
/// because the ECU holds it for a while as rpm climbs past the knock; learned correction counts wherever it's applied.
/// The ECU blends between cells, so every cell around the point is lowered, by at least what the ECU pulled.
/// </summary>
public static class KnockTimingAdvisor
{
    public static AutoTuneResult Suggest(RomTable table, byte[] rom, IChannelRows log, double[] current, KnockTimingOptions? options = null)
    {
        var opt = options ?? new KnockTimingOptions();
        AutoTuneResult Nothing(string why) => new(AutoTuneKind.IgnitionTiming, Array.Empty<CellChange>(), why, 0);
        if (!log.Has("fbkc") && !log.Has("flkc")) return Nothing("Log \"Feedback Knock Correction\" and \"Fine Learning Knock Correction\" to use this.");
        if (!log.Has("rpm") || !log.Has("load")) return Nothing("Log engine speed and mass airflow, so RayTuned can work out which cell the engine was in.");

        var loc = new CellLocator(table, rom);
        var worst = new double[table.Rows, table.Cols];
        var events = new int[table.Rows, table.Cols];
        var samples = new int[table.Rows, table.Cols];
        double prevFb = 0, prevFl = 0;
        int used = 0;
        for (int r = 0; r < log.RowCount; r++)
        {
            double fb = log.Get("fbkc", r) ?? 0, fl = log.Get("flkc", r) ?? 0;
            bool fbStarts = fb <= opt.ReactAt && fb < prevFb - 0.3;
            bool flStarts = fl <= opt.ReactAt && fl < prevFl - 0.3;
            prevFb = fb; prevFl = fl;
            double pulled = Math.Min(0, (fbStarts ? fb : 0) + (fl <= opt.ReactAt ? fl : 0));
            if (pulled > opt.ReactAt) continue;
            used++;
            int row = r;
            foreach (var (cr, cc, w) in loc.Blend(role => log.Get(role, row)))
            {
                if (w < 0.05) continue;
                worst[cr, cc] = Math.Min(worst[cr, cc], pulled);
                samples[cr, cc]++;
                if (fbStarts || flStarts) events[cr, cc]++;
            }
        }

        var changes = new List<CellChange>();
        bool deep = false;
        double lowest = table.Codec.Lowest;
        int stuck = 0;   // cells where the table can't go low enough to cover the knock
        for (int r = 0; r < table.Rows; r++)
            for (int c = 0; c < table.Cols; c++)
            {
                if (samples[r, c] == 0) continue;
                double cur = current[table.Index(r, c)], next = cur;
                if (worst[r, c] <= opt.ActAt || events[r, c] >= opt.MinEvents)
                {
                    deep |= worst[r, c] < -opt.MaxPullDeg;
                    double step = table.Codec.StepNear(cur);
                    double pull = Math.Ceiling(Math.Min(-worst[r, c], opt.MaxPullDeg) / step - 1e-6) * step;
                    next = Math.Min(cur, Math.Max(cur - pull, lowest));
                    if (cur - next < Math.Min(-worst[r, c], opt.MaxPullDeg) - 1e-6) stuck++;
                }
                changes.Add(new CellChange(r, c, cur, next, samples[r, c], worst[r, c]));
            }

        string floor = $"{table.Codec.Format(lowest)}°";
        string msg = !changes.Any() ? "No knock correction past 1° in this log, so there's nothing to change."
            : !changes.Any(c => c.Changed) && stuck > 0 ? $"The log shows knock where this table is already at {floor}, the lowest it can hold. Less timing can't fix that, so check fuel and boost there."
            : !changes.Any(c => c.Changed) ? "Only a single small correction was logged. That's normal; log another pull before changing timing."
            : (stuck == 0 ? "Lowers timing by at least what the ECU pulled, in every cell it blends there."
                : $"Lowers timing where the ECU pulled it. In {stuck} cell{(stuck == 1 ? "" : "s")} that doesn't cover the knock, because {floor} is the lowest this table can hold. Check fuel and boost there.")
              + " Flash this change on its own and log again."
              + (table.Name.Contains("TGV", StringComparison.OrdinalIgnoreCase) ? " At full throttle the engine uses the \"TGV Open, AVCS Active\" table." : "") + (deep ? " Some knock is deeper than 5°: check fuel, fueling and hardware before driving hard." : "");
        return new(AutoTuneKind.IgnitionTiming, changes, msg, used);
    }
}
