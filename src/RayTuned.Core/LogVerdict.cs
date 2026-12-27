using System.Globalization;
using System.Text.RegularExpressions;

namespace RayTuned.Core;

/// <summary>What a log allows next.</summary>
public enum LogCall
{
    /// <summary>Knock control isn't in the log, or there was no full throttle in it, so it says nothing about adding power.</summary>
    CantTell,
    /// <summary>Nothing wrong, but fewer than three clean pulls.</summary>
    NeedMorePulls,
    Clean,
    /// <summary>Something to put right before anything is added.</summary>
    FixFirst,
    /// <summary>No more full throttle until this has been found.</summary>
    Stop,
}

/// <summary>A knock correction at full throttle: how deep it went and where it happened.</summary>
public sealed record FullThrottleKnock(double TimeS, double Deg, bool Learned, double? Rpm, double? Load, double? Boost, double? Timing);

/// <summary>One full-throttle pull and whether it counts as clean. <see cref="Why"/> says what kept it from counting.</summary>
public sealed record JudgedPull(Pull Pull, bool Clean, string Why, double WorstKnock, double? PeakBoost, double? LeanestLambda, double? RichestLambda, double? CoolantF, double? IntakeF);

/// <summary>
/// Decides whether a log is clean enough to build on, for a 2.0 L FA20DIT on pump gas. <see cref="LogAnalyzer"/> points things out;
/// this gives one answer, and the AI helper's limits are held to it.
///
/// Knock is judged on every full-throttle row, not only inside the pulls that were found: flooring it at low rpm in a tall gear is
/// the worst case there is, and too short to count as a pull.
/// </summary>
public sealed record LogVerdict(LogCall Call, IReadOnlyList<string> Reasons, IReadOnlyList<JudgedPull> Pulls, IReadOnlyList<FullThrottleKnock> Knock, IReadOnlyList<string> Missing)
{
    /// <summary>Clean pulls needed before boost, timing or a leaner mixture may go up.</summary>
    public const int PullsNeeded = 3;
    /// <summary>The coolant temperature a pull has to have to count.</summary>
    public const double WarmF = 185;
    /// <summary>Two corrections this close together in rpm are the same spot.</summary>
    private const double SameRpm = 300;
    /// <summary>A lone correction step: normal once, a problem when it comes back.</summary>
    private const double Step = -1.35;
    private const double Fix = -2.05, StopAt = -2.75;

    public int CleanPulls => Pulls.Count(p => p.Clean);
    /// <summary>True if this log shows something that has to be put right before anything is added.</summary>
    public bool Bad => Call is LogCall.FixFirst or LogCall.Stop;

    public string Title => Call switch
    {
        LogCall.Stop => "Stop: no more pulls until this is found",
        LogCall.FixFirst => "Fix this before adding anything",
        LogCall.Clean => $"Clean: {CleanPulls} clean pulls",
        LogCall.NeedMorePulls => $"Nothing wrong, but only {CleanPulls} clean pull{(CleanPulls == 1 ? "" : "s")} of the {PullsNeeded} needed",
        _ => "This log can't say",
    };

    public static LogVerdict Of(LoggedData log, InsightOptions? options = null)
    {
        var o = options ?? new();
        static string N(double? v, string f) => v is double x ? x.ToString(f, CultureInfo.InvariantCulture) : "?";
        var missing = new[] { ("rpm", "engine speed"), ("pedal", "accelerator pedal"), ("fbkc", "feedback knock correction"), ("flkc", "fine learning knock correction"), ("dam", log.DamWord), ("boost", "boost"), ("targetBoost", "target boost"), ("afr", "lambda"), ("coolant", "coolant temperature") }
            .Where(c => !log.Has(c.Item1) && !(c.Item1 == "pedal" && log.Has("throttle"))).Select(c => c.Item2).ToList();

        var open = LogAnalyzer.Held(log, r => log.IsWideOpen(r) && !(log.Get("rpm", r) < 1000));   // flooring it with the engine off says nothing
        var wide = Enumerable.Range(0, log.RowCount).Where(r => open[r] >= 0).ToList();
        var stop = new List<string>();
        var fix = new List<string>();

        // ---- knock ----
        var knock = new List<FullThrottleKnock>();
        foreach (var (role, learned) in new[] { ("fbkc", false), ("flkc", true) })
        {
            double before = 0;
            int at = -1;
            // One event runs from a correction going deeper until it starts to recover, so each is counted once at its deepest.
            void Close() { if (at >= 0) knock.Add(new(log.TimeS[at], log.Get(role, at)!.Value, learned, log.Get("rpm", at), log.Get("load", at), log.Get("boost", at), log.Get("timing", at))); at = -1; }
            for (int r = 0; r < log.RowCount; r++)
            {
                if (open[r] < 0) { Close(); before = 0; continue; }
                if (log.Get(role, r) is not double k) continue;
                if (k <= Step && k < before - 0.3) at = r;
                else if (k > before + 0.05) Close();
                before = k;
            }
            Close();
        }
        knock = knock.OrderBy(k => k.TimeS).ToList();
        string Where(FullThrottleKnock k) => $"{N(k.Deg, "0.0")}° {(k.Learned ? "learned " : "")}at {N(k.Rpm, "0")} rpm{(k.Load is double l ? $", {N(l, "0.00")} g/rev" : "")} ({N(k.TimeS, "0.0")} s)";
        var pulls = PullDetector.Find(log);
        // Outside a pull a correction is still at full throttle, so it counts; what it can't be is part of a clean pull.
        int Spell(FullThrottleKnock k) { int n = 0; for (int i = 1; i < wide.Count && log.TimeS[wide[i]] <= k.TimeS; i++) if (wide[i] != wide[i - 1] + 1) n++; return n; }
        if (knock.Where(k => k.Deg <= StopAt).ToList() is { Count: > 0 } hard) stop.Add($"Knock at full throttle: {string.Join("; ", hard.Take(4).Select(Where))}{(hard.Count > 4 ? $"; and {hard.Count - 4} more" : "")}. -2.8° or worse means stop.");
        if (knock.Where(k => k.Deg is > StopAt and <= Fix).ToList() is { Count: > 0 } mid) fix.Add($"Knock at full throttle: {string.Join("; ", mid.Take(4).Select(Where))}. Any -2.1° has to be put right first.");
        var small = knock.Where(k => k.Deg > Fix && k.Rpm != null).ToList();
        var twice = small.FirstOrDefault(a => small.Any(b => b != a && Math.Abs(b.Rpm!.Value - a.Rpm!.Value) <= SameRpm && Spell(a) != Spell(b)));
        if (twice != null) fix.Add($"The same small correction came back at about {N(twice.Rpm, "0")} rpm on more than one run: {string.Join("; ", small.Where(b => Math.Abs(b.Rpm!.Value - twice.Rpm!.Value) <= SameRpm).Take(4).Select(Where))}. Once is normal, twice in the same place is knock.");

        // ---- DAM ----
        var dam = Enumerable.Range(0, log.RowCount).Select(r => log.Get("dam", r)).Where(v => v != null).Select(v => v!.Value).ToList();
        if (dam.Count > 0 && dam[^1] < 0.995) stop.Add($"{log.DamWord} ended the log at {N(dam[^1], "0.00")}. Below 1.00 the ECU doesn't trust the fuel or the tune.");
        else if (dam.Count > 0 && dam.Min() < 0.995) fix.Add($"{log.DamWord} dropped to {N(dam.Min(), "0.00")} before it recovered.");

        // ---- fuel and boost, once the throttle has been open long enough for them to settle ----
        var lambda = wide.Where(r => open[r] >= o.SettleS && log.Get("boost", r) >= 5 && log.Get("afr", r) is > 0.5 and < 1.6).ToList();
        var settled = lambda.ToHashSet();
        int leanest = lambda.Count > 0 ? lambda.MaxBy(r => log.Get("afr", r)) : -1;
        string Lean() => $"lambda {N(log.Get("afr", leanest), "0.00")} ({N(log.Get("afr", leanest) * Channels.GasolineStoich, "0.0")} AFR) at {N(log.Get("rpm", leanest), "0")} rpm and {N(log.Get("boost", leanest), "0.0")} psi ({N(log.TimeS[Math.Max(leanest, 0)], "0.0")} s)";
        if (lambda.Count(r => log.Get("afr", r) >= o.DangerLambda) >= o.MinSamples) stop.Add($"Lean at full throttle: {Lean()}. {N(o.DangerLambda, "0.00")} or leaner under boost means stop.");
        else if (lambda.Count(r => log.Get("afr", r) > o.LeanLambda + 0.005) >= o.MinSamples) fix.Add($"Leaner than {N(o.LeanLambda, "0.00")} at full throttle: {Lean()}.");
        var above = LogAnalyzer.OverTarget(log, o.SettleS);
        var over = wide.Where(r => above[r] >= o.BoostOverPsi).ToList();
        if (over.Count >= o.MinSamples)
        {
            int w = over.MaxBy(r => above[r]);
            string how = $"Boost went {N(above[w], "0.0")} psi over target at {N(log.Get("rpm", w), "0")} rpm ({N(log.TimeS[w], "0.0")} s)";
            (over.Count(r => above[r] >= o.BoostOverDangerPsi) >= o.MinSamples ? stop : fix).Add(how + ".");
        }

        // ---- the pulls ----
        var judged = pulls.Select(p =>
        {
            var rows = Enumerable.Range(p.StartRow, p.Rows).ToList();
            double? Min(string role) => rows.Select(r => log.Get(role, r)).Min();
            double? Max(string role) => rows.Select(r => log.Get(role, r)).Max();
            double worst = Math.Min(Min("fbkc") ?? 0, Min("flkc") ?? 0);
            var lam = rows.Where(settled.Contains).Select(r => log.Get("afr", r)).ToList();
            string why = !log.Has("fbkc") || !log.Has("flkc") || !log.Has("dam") ? "knock wasn't logged"
                : worst <= Step ? $"knock correction of {N(worst, "0.0")}°"
                : Min("dam") < 0.995 ? $"{log.DamWord} was below 1.00"
                : Min("coolant") is double c && c < WarmF - 0.5 ? $"coolant was only {N(c, "0")} °F"
                : lam.Count(v => v > o.LeanLambda + 0.005) >= o.MinSamples ? "too lean"
                : "";
            return new JudgedPull(p, why.Length == 0, why, worst, Max("boost"), lam.Max(), lam.Min(), Min("coolant"), Max("iat"));
        }).ToList();

        var reasons = stop.Concat(fix).ToList();
        LogCall call;
        if (stop.Count > 0) call = LogCall.Stop;
        else if (fix.Count > 0) call = LogCall.FixFirst;
        else if (wide.Count < o.MinSamples || !log.Has("fbkc") || !log.Has("flkc") || !log.Has("dam"))
        {
            call = LogCall.CantTell;
            reasons.Add(wide.Count < o.MinSamples ? "There's no full throttle in this log." : $"Feedback knock, fine learning knock and {log.DamWord} all have to be logged to call a pull clean.");
        }
        else call = judged.Count(p => p.Clean) >= PullsNeeded ? LogCall.Clean : LogCall.NeedMorePulls;
        if (small.Count == 1 && twice == null) reasons.Add($"One small correction, {Where(small[0])}. Normal if it doesn't come back.");
        return new(call, reasons, judged, knock, missing);
    }

    /// <summary>
    /// When a log was recorded: from its name, as RayTuned names them on the phone and the PC, or else from the file's date.
    /// </summary>
    public static DateTime TimeOf(string path)
    {
        var m = Regex.Match(Path.GetFileName(path), @"(\d{4}-\d\d-\d\d)_(\d\d-\d\d-\d\d)");
        return m.Success && DateTime.TryParseExact(m.Groups[1].Value + " " + m.Groups[2].Value, "yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : File.GetLastWriteTime(path);
    }
}
