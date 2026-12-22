namespace RayTuned.Core;

/// <summary>How much a finding wants your attention.</summary>
public enum InsightSeverity { Info, Caution, Warning }

/// <summary>One thing found in a log: how serious, a short title, a plain detail, where it happened and the table to look at.</summary>
public sealed record Insight(
    InsightSeverity Severity, string Category, string Title, string Detail,
    double? TimeS = null, double? Rpm = null, double? Load = null, int Samples = 0, string? Table = null);

/// <summary>Whether a check could run, and what came of it.</summary>
public enum CheckState { Passed, Found, Skipped }

public sealed record LogCheckResult(string Name, CheckState State, string Note);

/// <summary>The result of reading a log: findings, and which checks passed or couldn't run — a missing channel is never a pass.</summary>
public sealed record LogReport(IReadOnlyList<Insight> Insights, IReadOnlyList<LogCheckResult> Checks, bool HasData, string Summary)
{
    public InsightSeverity? Worst => Insights.Count > 0 ? Insights.Max(i => i.Severity) : null;
}

/// <summary>Limits used when reading a log. They're the same as the Android app's log check, so both give one answer.</summary>
public sealed record InsightOptions
{
    /// <summary>One correction step. A single one is normal; repeated ones aren't.</summary>
    public double KnockNote { get; init; } = -1.4;
    public double KnockFix { get; init; } = -2.1;
    public double KnockStop { get; init; } = -2.8;
    public double RichLambda { get; init; } = 0.73;
    public double LeanLambda { get; init; } = 0.80;
    public double DangerLambda { get; init; } = 0.85;
    /// <summary>Leaner than commanded by this much (lambda) at full throttle.</summary>
    public double LeanOfTarget { get; init; } = 0.03;
    public double TrimLimitPct { get; init; } = 10;
    public double BoostOverPsi { get; init; } = 2;
    public double BoostOverDangerPsi { get; init; } = 4;
    public double BoostUnderPsi { get; init; } = 2;
    public double HighBoostPsi { get; init; } = 22;
    public double CoolantF { get; init; } = 225;
    public double IntakeF { get; init; } = 140;
    /// <summary>Samples needed before a check speaks, so one noisy reading doesn't.</summary>
    public int MinSamples { get; init; } = 3;
}

/// <summary>Reads a log the way a tuner would skim it: knock, full-throttle fuel, trims, boost and temperatures.</summary>
public static class LogAnalyzer
{
    public static LogReport Analyze(IChannelRows log, InsightOptions? options = null)
    {
        var o = options ?? new InsightOptions();
        if (log.RowCount == 0)
            return new(Array.Empty<Insight>(), Array.Empty<LogCheckResult>(), false, "This log has no samples, so there is nothing to check.");

        var found = new List<Insight>();
        var checks = new List<LogCheckResult>();
        void Run(string name, Func<string?> skipReason, Action check, string passed)
        {
            if (skipReason() is string why) { checks.Add(new(name, CheckState.Skipped, why)); return; }
            int before = found.Count;
            check();
            var worst = found.Skip(before).Where(f => f.Severity != InsightSeverity.Info).ToList();
            checks.Add(worst.Count > 0 ? new(name, CheckState.Found, worst[0].Title) : new(name, CheckState.Passed, passed));
        }

        bool throttle = log.Has("pedal") || log.Has("throttle");
        var hard = Enumerable.Range(0, log.RowCount).Where(r => UnderLoad(log, r)).ToList();
        bool boosted = log.Has("boost") && Enumerable.Range(0, log.RowCount).Any(r => log.Get("boost", r) >= 5);
        string? NeedsPull() => !throttle && !log.Has("boost") ? "Needs throttle, pedal or boost"
            : hard.Count < o.MinSamples ? "no full-throttle running in this log" : null;

        Run("Knock", () => log.Has("fbkc") || log.Has("flkc") ? null : "Needs Feedback or Fine Learning Knock Correction", () => Knock(log, o, found), "Nothing past one small step");
        Run("DAM", () => log.Has("dam") ? null : "Needs Knock Learning (DAM)", () => Dam(log, found), "Stayed at 1.00");
        Run("Full-throttle fuel", () => !log.Has("afr") ? "Needs a measured lambda or AFR" : NeedsPull() ?? (boosted ? null : "No boost over 5 psi in this log"),
            () => Fuel(log, hard, o, found), $"lambda {o.RichLambda:0.00}–{o.LeanLambda:0.00}");
        Run("Fuel vs. commanded", () => !log.Has("afr") || !log.Has("cmdAfr") ? "Needs measured and commanded fuel" : NeedsPull(), () => FuelVsTarget(log, hard, o, found), "Matched the commanded fuel");
        Run("Fuel trims", () => log.Has("stft") || log.Has("ltft") ? null : "Needs short- or long-term fuel trim", () => Trims(log, o, found), $"Within ±{o.TrimLimitPct:0}%");
        Run("Boost vs. target", () => !log.Has("boost") || !log.Has("targetBoost") ? "Needs boost and target boost" : NeedsPull(), () => BoostTarget(log, hard, o, found), "Followed the target");
        Run("Peak boost", () => log.Has("boost") ? null : "Needs boost", () => PeakBoost(log, o, found), $"Under {o.HighBoostPsi:0} psi");
        Run("Coolant", () => log.Has("coolant") ? null : "Needs coolant temperature", () => Hot(log, "coolant", o.CoolantF, "Coolant got hot", found), $"Under {o.CoolantF:0} °F");
        Run("Intake air", () => log.Has("iat") ? null : "Needs intake air temperature", () => Hot(log, "iat", o.IntakeF, "Intake air got hot", found), $"Under {o.IntakeF:0} °F");
        if (log.Has("coolant") && Enumerable.Range(0, log.RowCount).Max(r => log.Get("coolant", r)) is double max && max < 185)
            found.Add(new(InsightSeverity.Info, "Conditions", "The engine never fully warmed up",
                $"Coolant reached {max:0} °F. Judge a tune from logs taken at 185 °F or more."));

        found = found.OrderByDescending(i => (int)i.Severity).ThenByDescending(i => i.Samples).ToList();
        int ran = checks.Count(c => c.State != CheckState.Skipped), skipped = checks.Count - ran;
        int issues = found.Count(f => f.Severity != InsightSeverity.Info);
        string tail = skipped > 0 ? $" {skipped} couldn't run." : "";
        string summary = ran == 0 ? "None of the checks could run: this log doesn't have the channels they need."
            : issues == 0 ? $"No problems in the {ran} check{(ran == 1 ? "" : "s")} that ran.{tail}"
            : $"{issues} thing{(issues == 1 ? "" : "s")} to look at, from {ran} check{(ran == 1 ? "" : "s")}.{tail}";
        return new(found, checks, true, summary);
    }

    /// <summary>Full throttle, or real boost, with the engine pulling. Pedal alone at low rpm says nothing yet.</summary>
    private static bool UnderLoad(IChannelRows log, int r) =>
        (log.Get("rpm", r) is not double rpm || rpm >= 2500) && (log.IsWideOpen(r) || log.Get("boost", r) >= 5);

    private static Insight At(IChannelRows log, int r, InsightSeverity s, string cat, string title, string detail, int samples, string? table = null) =>
        new(s, cat, title, detail, log.TimeOf(r), log.Get("rpm", r), log.Get("load", r), samples, table);

    private static string Where(IChannelRows log, int r) => log.Get("rpm", r) is double rpm ? $" at {rpm:0} rpm" : "";

    private static void Knock(IChannelRows log, InsightOptions o, List<Insight> found)
    {
        int worstRow = -1, events = 0;
        double worst = 0;
        string channel = "";
        foreach (var (role, name) in new[] { ("fbkc", "feedback"), ("flkc", "learned") })
        {
            double prev = 0;
            for (int r = 0; r < log.RowCount; r++)
            {
                if (log.Get(role, r) is not double k) continue;
                if (k <= o.KnockNote + 0.05 && k < prev - 0.3) events++;
                if (k < worst) { worst = k; worstRow = r; channel = name; }
                prev = k;
            }
        }
        if (worstRow < 0 || worst > o.KnockNote + 0.05) return;
        string deepest = $"Deepest {worst:0.0}° ({channel}){Where(log, worstRow)}.";
        if (worst <= o.KnockStop + 0.05)
            found.Add(At(log, worstRow, InsightSeverity.Warning, "Knock", "Knock: stop and fix this first",
                $"{deepest} Don't do more pulls until the fuel and timing there are sorted out.", events, "Primary Ignition"));
        else if (worst <= o.KnockFix + 0.05 || events >= 2)
            found.Add(At(log, worstRow, InsightSeverity.Caution, "Knock", "Knock to fix before adding power",
                $"{deepest} {events} correction{(events == 1 ? "" : "s")} logged. Lower timing where it happens and check fuel.", events, "Primary Ignition"));
        else
            found.Add(At(log, worstRow, InsightSeverity.Info, "Knock", "One small knock correction", $"{deepest} A single step like this is normal. Watch whether it repeats.", events));
    }

    private static void Dam(IChannelRows log, List<Insight> found)
    {
        int row = -1, n = 0;
        double min = 1;
        for (int r = 0; r < log.RowCount; r++)
            if (log.Get("dam", r) is double d && d < 0.995) { n++; if (d < min) { min = d; row = r; } }
        if (row >= 0)
            found.Add(At(log, row, InsightSeverity.Warning, "Knock", "DAM is below 1.00",
                $"It dropped to {min:0.00}. The ECU doesn't trust the fuel or tune and is holding timing back everywhere.", n, "Primary Ignition"));
    }

    private static void Fuel(IChannelRows log, List<int> hard, InsightOptions o, List<Insight> found)
    {
        var rows = hard.Where(r => log.Get("boost", r) >= 5 && log.Get("afr", r) is > 0.5 and < 1.6).ToList();
        void Report(Func<double, bool> bad, bool leanest, InsightSeverity s, string title, Func<double, string> detail)
        {
            var hits = rows.Where(r => bad(log.Get("afr", r)!.Value)).ToList();
            if (hits.Count < o.MinSamples) return;
            int w = leanest ? hits.MaxBy(r => log.Get("afr", r)) : hits.MinBy(r => log.Get("afr", r));
            found.Add(At(log, w, s, "Fueling", title, detail(log.Get("afr", w)!.Value), hits.Count, "Primary Open Loop Fueling"));
        }
        int danger = rows.Count(r => log.Get("afr", r) >= o.DangerLambda);
        if (danger >= o.MinSamples)
            Report(l => l >= o.DangerLambda, true, InsightSeverity.Warning, "Dangerously lean under boost",
                l => $"Lambda reached {l:0.00} ({l * Channels.GasolineStoich:0.0} AFR). Stop doing pulls until this is fixed.");
        else
            Report(l => l > o.LeanLambda, true, InsightSeverity.Caution, "Lean under boost",
                l => $"Lambda reached {l:0.00} ({l * Channels.GasolineStoich:0.0} AFR). {o.RichLambda:0.00}–{0.78:0.00} is the usual range on pump gas.");
        Report(l => l < o.RichLambda, false, InsightSeverity.Caution, "Rich under boost",
            l => $"Lambda went down to {l:0.00} ({l * Channels.GasolineStoich:0.0} AFR). That costs power and can foul plugs.");
    }

    private static void FuelVsTarget(IChannelRows log, List<int> hard, InsightOptions o, List<Insight> found)
    {
        var hits = hard.Where(r => log.Get("afr", r) - log.Get("cmdAfr", r) >= o.LeanOfTarget).ToList();
        if (hits.Count < o.MinSamples) return;
        int w = hits.MaxBy(r => log.Get("afr", r) - log.Get("cmdAfr", r));
        found.Add(At(log, w, InsightSeverity.Warning, "Fueling", "Lean of the commanded fuel",
            $"Measured {log.Get("afr", w):0.00} against {log.Get("cmdAfr", w):0.00} commanded (lambda){Where(log, w)}. The airflow number is low there.",
            hits.Count, "MAF Sensor Scaling"));
    }

    private static void Trims(IChannelRows log, InsightOptions o, List<Insight> found)
    {
        var totals = Enumerable.Range(0, log.RowCount)
            .Where(r => !log.IsWideOpen(r) && (log.Get("stft", r) != null || log.Get("ltft", r) != null))
            .Select(r => (Row: r, T: (log.Get("stft", r) ?? 0) + (log.Get("ltft", r) ?? 0))).ToList();
        var high = totals.Where(t => t.T >= o.TrimLimitPct).ToList();
        var low = totals.Where(t => t.T <= -o.TrimLimitPct).ToList();
        if (high.Count >= o.MinSamples)
        {
            var w = high.MaxBy(t => t.T);
            found.Add(At(log, w.Row, InsightSeverity.Caution, "Fuel trims", "The ECU is adding a lot of fuel",
                $"Trims reached +{w.T:0}%. The airflow number is low there, or there's an air leak.", high.Count, "MAF Sensor Scaling"));
        }
        if (low.Count >= o.MinSamples)
        {
            var w = low.MinBy(t => t.T);
            found.Add(At(log, w.Row, InsightSeverity.Caution, "Fuel trims", "The ECU is taking out a lot of fuel",
                $"Trims reached −{-w.T:0}%. The airflow number is high there.", low.Count, "MAF Sensor Scaling"));
        }
    }

    private static void BoostTarget(IChannelRows log, List<int> hard, InsightOptions o, List<Insight> found)
    {
        var err = hard.Where(r => log.Get("boost", r) != null && log.Get("targetBoost", r) != null)
            .Select(r => (Row: r, E: log.Get("boost", r)!.Value - log.Get("targetBoost", r)!.Value)).ToList();
        var over = err.Where(e => e.E >= o.BoostOverPsi).ToList();
        // Short of target is expected while the turbo spools: below about 3,500 rpm, and in the first second after the
        // throttle opens, which also covers every gear change.
        var opened = new Dictionary<int, double>();
        for (int i = 0; i < hard.Count; i++) opened[hard[i]] = i > 0 && hard[i] == hard[i - 1] + 1 ? opened[hard[i - 1]] : log.TimeOf(hard[i]);
        var under = err.Where(e => -e.E >= o.BoostUnderPsi && (log.Get("rpm", e.Row) ?? 0) >= 3500 && log.TimeOf(e.Row) - opened[e.Row] >= 1).ToList();
        if (over.Count >= o.MinSamples)
        {
            var w = over.MaxBy(e => e.E);
            found.Add(At(log, w.Row, w.E >= o.BoostOverDangerPsi ? InsightSeverity.Warning : InsightSeverity.Caution, "Boost", "Boost overshoot",
                $"{w.E:0.0} psi over target{Where(log, w.Row)}. Lower wastegate duty there.", over.Count, "Wastegate Duty"));
        }
        if (under.Count >= o.MinSamples)
        {
            var w = under.MinBy(e => e.E);
            found.Add(At(log, w.Row, InsightSeverity.Caution, "Boost", "Boost short of target",
                $"{-w.E:0.0} psi under target{Where(log, w.Row)}. Check for a boost leak before adding wastegate duty.", under.Count, "Wastegate Duty"));
        }
    }

    private static void PeakBoost(IChannelRows log, InsightOptions o, List<Insight> found)
    {
        var hits = Enumerable.Range(0, log.RowCount).Where(r => log.Get("boost", r) > o.HighBoostPsi).ToList();
        if (hits.Count < o.MinSamples) return;
        int w = hits.MaxBy(r => log.Get("boost", r));
        found.Add(At(log, w, InsightSeverity.Warning, "Boost", "Very high boost", $"Peaked at {log.Get("boost", w):0.0} psi{Where(log, w)}. That's past what the stock turbo and engine are happy with.", hits.Count, "Target Boost"));
    }

    private static void Hot(IChannelRows log, string role, double limit, string title, List<Insight> found)
    {
        var hits = Enumerable.Range(0, log.RowCount).Where(r => log.Get(role, r) >= limit).ToList();
        if (hits.Count < 1) return;
        int w = hits.MaxBy(r => log.Get(role, r));
        found.Add(At(log, w, InsightSeverity.Warning, "Temperatures", title, $"Reached {log.Get(role, w):0} °F. Let it cool before another pull.", hits.Count));
    }
}
