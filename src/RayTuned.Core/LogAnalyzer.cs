namespace RayTuned.Core;

/// <summary>How much a finding wants your attention.</summary>
public enum InsightSeverity { Info, Caution, Warning }

/// <summary>
/// One thing the analyzer found in a log: how serious it is, which part of tuning it's about, a short title
/// and a plain-language detail, roughly where it happened (time / RPM / load) and how often, and the table
/// to look at to address it. Data only — the view ranks and draws these.
/// </summary>
public sealed record Insight(
    InsightSeverity Severity,
    string Category,      // "Knock", "Fueling", "Boost", "Fuel trims"
    string Title,
    string Detail,
    double? TimeS = null,
    double? Rpm = null,
    double? Load = null,
    int Samples = 0,
    string? Table = null);

/// <summary>Thresholds for the automated log read. Defaults follow common Subaru practice; the UI can expose them.</summary>
public sealed record InsightOptions
{
    /// <summary>Throttle (%) at or above which a sample counts as wide-open (power tuning territory).</summary>
    public double WotThrottle { get; init; } = 80;
    /// <summary>Flag a WOT sample as lean when measured AFR is this much leaner than commanded.</summary>
    public double LeanAfrMargin { get; init; } = 0.5;
    /// <summary>Flag a WOT sample as rich when measured AFR is this much richer than commanded.</summary>
    public double RichAfrMargin { get; init; } = 1.0;
    /// <summary>A knock correction (deg) at or below this is a knock event worth reporting.</summary>
    public double KnockCorrection { get; init; } = -2.5;
    /// <summary>Total closed-loop fuel trim (STFT+LTFT, %) beyond ±this is out of range.</summary>
    public double TrimLimitPct { get; init; } = 10;
    /// <summary>Boost (psi) over target that counts as an overshoot/spike.</summary>
    public double BoostOvershootPsi { get; init; } = 1.5;
    /// <summary>Boost (psi) under target (sustained) that counts as an undershoot.</summary>
    public double BoostUndershootPsi { get; init; } = 2.0;
    /// <summary>A pass needs at least this many offending samples before it says anything (ignore one-off noise).</summary>
    public int MinSamples { get; init; } = 3;
}

/// <summary>
/// Reads a whole log the way a tuner would skim it and surfaces the things that matter: knock events,
/// lean or rich spots at wide-open throttle, closed-loop fuel trims out of range, and boost over/undershoot
/// against target — each tied to the table you'd change. Every check is skipped cleanly when its channels
/// aren't in the log, and each needs a few samples before it speaks, so a single noisy reading won't trip it.
/// Pure analysis; nothing is written to the car.
/// </summary>
public static class LogAnalyzer
{
    public static IReadOnlyList<Insight> Analyze(LoggedData log, InsightOptions? options = null)
    {
        var opt = options ?? new InsightOptions();
        var found = new List<Insight>();
        Knock(log, opt, found);
        Fueling(log, opt, found);
        Trims(log, opt, found);
        Boost(log, opt, found);

        // Most serious first, then by how much data backs it up.
        return found.OrderByDescending(i => (int)i.Severity).ThenByDescending(i => i.Samples).ToList();
    }

    // ---- knock ----

    private static void Knock(LoggedData log, InsightOptions opt, List<Insight> found)
    {
        int rpmCol = log.Role("rpm"), loadCol = Load(log);
        int fbkc = log.Role("fbkc"), flkc = log.Role("flkc"), dam = log.Role("dam");
        if (fbkc < 0 && flkc < 0) return;

        var mon = new KnockMonitor(new KnockThresholds { KnockCorrection = opt.KnockCorrection });
        for (int r = 0; r < log.RowCount; r++)
            mon.Push(new KnockReading(log.TimeS[r],
                Num(log, r, rpmCol), Num(log, r, loadCol),
                Num(log, r, dam), Num(log, r, fbkc), Num(log, r, flkc)));

        if (mon.EventCount == 0)
        {
            if (mon.WorstFbkc is double wf && wf < 0 || mon.WorstFlkc is double wl && wl < 0)
                found.Add(new Insight(InsightSeverity.Caution, "Knock",
                    "Minor knock correction seen",
                    $"The ECU pulled a little timing (worst {Worst(mon):0.0}°) but never past {opt.KnockCorrection:0.0}°. Keep an eye on it.",
                    Samples: 1, Table: "Base Timing"));
            return;
        }

        var worst = mon.Events.OrderBy(e => e.Degrees).First();
        found.Add(new Insight(InsightSeverity.Warning, "Knock",
            $"{mon.EventCount} knock event{(mon.EventCount == 1 ? "" : "s")}",
            $"Deepest {worst.Degrees:0.0}° of correction on {worst.Channel} at {worst.Rpm:0} rpm. " +
            "Pull timing where it knocks and check your fuel.",
            TimeS: worst.TimeS, Rpm: worst.Rpm, Load: worst.Load, Samples: mon.EventCount,
            Table: "Base Timing"));
    }

    private static double Worst(KnockMonitor m) => Math.Min(m.WorstFbkc ?? 0, m.WorstFlkc ?? 0);

    // ---- fuelling at WOT (measured vs commanded AFR) ----

    private static void Fueling(LoggedData log, InsightOptions opt, List<Insight> found)
    {
        int afrCol = log.Role("afr"), cmdCol = log.Role("cmdAfr"), thrCol = Throttle(log);
        int rpmCol = log.Role("rpm"), loadCol = Load(log);
        if (afrCol < 0 || cmdCol < 0 || thrCol < 0) return;

        int lean = 0, rich = 0;
        double worstLean = 0, worstRich = 0;
        double leanTime = 0, leanRpm = 0, leanLoad = 0;
        for (int r = 0; r < log.RowCount; r++)
        {
            double thr = log.At(r, thrCol);
            if (!double.IsFinite(thr) || thr < opt.WotThrottle) continue;
            double afr = log.At(r, afrCol), cmd = log.At(r, cmdCol);
            if (!double.IsFinite(afr) || !double.IsFinite(cmd) || afr <= 0 || cmd <= 0) continue;

            double err = afr - cmd; // positive = leaner than commanded
            if (err >= opt.LeanAfrMargin)
            {
                lean++;
                if (err > worstLean) { worstLean = err; leanTime = log.TimeS[r]; leanRpm = At(log, r, rpmCol); leanLoad = At(log, r, loadCol); }
            }
            else if (-err >= opt.RichAfrMargin) { rich++; worstRich = Math.Max(worstRich, -err); }
        }

        if (lean >= opt.MinSamples)
            found.Add(new Insight(InsightSeverity.Warning, "Fueling",
                "Lean at wide-open throttle",
                $"{lean} WOT samples ran lean of target (worst {worstLean:0.0} AFR leaner than commanded). " +
                "Lean at boost risks knock — add fuel (MAF scaling or open-loop fueling).",
                TimeS: leanTime, Rpm: leanRpm, Load: leanLoad, Samples: lean,
                Table: "MAF Sensor Scaling"));
        if (rich >= opt.MinSamples)
            found.Add(new Insight(InsightSeverity.Caution, "Fueling",
                "Rich at wide-open throttle",
                $"{rich} WOT samples ran rich of target (worst {worstRich:0.0} AFR richer). " +
                "Not dangerous, but you're leaving power and economy on the table.",
                Samples: rich, Table: "MAF Sensor Scaling"));
    }

    // ---- closed-loop fuel trims out of range ----

    private static void Trims(LoggedData log, InsightOptions opt, List<Insight> found)
    {
        int stft = log.Role("stft"), ltft = log.Role("ltft");
        if (stft < 0 && ltft < 0) return;

        int high = 0, low = 0;
        double worst = 0, sum = 0; int n = 0;
        for (int r = 0; r < log.RowCount; r++)
        {
            double s = stft >= 0 ? log.At(r, stft) : 0, l = ltft >= 0 ? log.At(r, ltft) : 0;
            if (stft >= 0 && !double.IsFinite(s)) s = 0;
            if (ltft >= 0 && !double.IsFinite(l)) l = 0;
            double total = s + l;
            sum += total; n++;
            if (total >= opt.TrimLimitPct) { high++; worst = Math.Max(worst, total); }
            else if (total <= -opt.TrimLimitPct) { low++; worst = Math.Max(worst, -total); }
        }
        if (n == 0) return;

        if (high >= opt.MinSamples)
            found.Add(new Insight(InsightSeverity.Caution, "Fuel trims",
                "Fuel trims adding fuel",
                $"Closed-loop trims reached +{worst:0}% ({high} samples). The ECU is adding fuel to hit stoich — " +
                "the MAF is reading low there. Raise MAF scaling so the trims settle near zero.",
                Samples: high, Table: "MAF Sensor Scaling"));
        if (low >= opt.MinSamples)
            found.Add(new Insight(InsightSeverity.Caution, "Fuel trims",
                "Fuel trims pulling fuel",
                $"Closed-loop trims reached −{worst:0}% ({low} samples). The ECU is pulling fuel — " +
                "the MAF is reading high there. Lower MAF scaling so the trims settle near zero.",
                Samples: low, Table: "MAF Sensor Scaling"));
    }

    // ---- boost over/undershoot vs target ----

    private static void Boost(LoggedData log, InsightOptions opt, List<Insight> found)
    {
        int tgtCol = log.Find("target boost");
        // The actual-boost column, but not the "Target Boost" one (both headers contain "boost (").
        int actCol = -1;
        for (int c = 0; c < log.ColCount; c++)
        {
            var hdr = log.Headers[c].ToLowerInvariant();
            if (c != tgtCol && hdr.Contains("boost") && !hdr.Contains("target")) { actCol = c; break; }
        }
        if (actCol < 0) actCol = log.Find("manifold rel");
        int thrCol = Throttle(log), rpmCol = log.Role("rpm");
        if (tgtCol < 0 || actCol < 0) return;

        int over = 0, under = 0;
        double worstOver = 0, worstUnder = 0, overTime = 0, overRpm = 0;
        for (int r = 0; r < log.RowCount; r++)
        {
            if (thrCol >= 0 && log.At(r, thrCol) is double t && double.IsFinite(t) && t < opt.WotThrottle) continue;
            double tgt = log.At(r, tgtCol), act = log.At(r, actCol);
            if (!double.IsFinite(tgt) || !double.IsFinite(act)) continue;
            double err = act - tgt;
            if (err >= opt.BoostOvershootPsi) { over++; if (err > worstOver) { worstOver = err; overTime = log.TimeS[r]; overRpm = At(log, r, rpmCol); } }
            else if (-err >= opt.BoostUndershootPsi) { under++; worstUnder = Math.Max(worstUnder, -err); }
        }

        if (over >= opt.MinSamples)
            found.Add(new Insight(InsightSeverity.Warning, "Boost",
                "Boost overshoot",
                $"Boost ran {worstOver:0.0} psi over target ({over} samples). A spike can hit the boost limit or knock — " +
                "soften wastegate duty or the boost target's approach.",
                TimeS: overTime, Rpm: overRpm, Samples: over, Table: "Wastegate Duty"));
        if (under >= opt.MinSamples)
            found.Add(new Insight(InsightSeverity.Caution, "Boost",
                "Boost undershoot",
                $"Boost fell {worstUnder:0.0} psi short of target ({under} samples). If it's not a mechanical limit, " +
                "raise wastegate duty to reach target.",
                Samples: under, Table: "Wastegate Duty"));
    }

    // ---- helpers ----

    private static int Throttle(LoggedData log) { int c = log.Role("throttle"); return c >= 0 ? c : log.Role("pedal"); }
    private static int Load(LoggedData log) => log.Role("load");
    private static double? Num(LoggedData log, int r, int col) => col >= 0 && double.IsFinite(log.At(r, col)) ? log.At(r, col) : null;
    private static double At(LoggedData log, int r, int col) => col >= 0 ? log.At(r, col) : double.NaN;
}
