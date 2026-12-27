namespace RayTuned.Core;

/// <summary>One channel of two logs side by side on the same x values. NaN where a log has nothing there.</summary>
public sealed record CompareLane(string Role, string Name, string Unit, string Format, double[] X, double[] A, double[] B)
{
    private static double? Best(double[] v, bool max) { var f = v.Where(double.IsFinite).ToList(); return f.Count == 0 ? null : max ? f.Max() : f.Min(); }
    public double? MaxA => Best(A, true);
    public double? MaxB => Best(B, true);
    public double? MinA => Best(A, false);
    public double? MinB => Best(B, false);
    /// <summary>B less A, averaged where both have a value.</summary>
    public double? AverageDifference { get { var d = A.Zip(B, (a, b) => b - a).Where(double.IsFinite).ToList(); return d.Count == 0 ? null : d.Average(); } }
}

/// <summary>A stretch of a log to compare: a pull, or all of it.</summary>
public sealed record LogStretch(LoggedData Log, int StartRow, int EndRow)
{
    public static LogStretch Of(LoggedData log, Pull p) => new(log, p.StartRow, p.EndRow);
    public static LogStretch All(LoggedData log) => new(log, 0, log.RowCount - 1);
}

/// <summary>Puts two pulls (or two whole logs) on one scale, by engine speed or by time.</summary>
public static class LogCompare
{
    /// <summary>What's worth comparing, in this order. The best value is the highest for some and the lowest for others.</summary>
    public static readonly (string Role, string Unit, string Format, bool LowIsWorst)[] Roles =
    {
        ("boost", "psi", "0.0", false), ("targetBoost", "psi", "0.0", false), ("afrRatio", "AFR", "0.0", false), ("timing", "°", "0.0", true), ("fbkc", "°", "0.0", true), ("flkc", "°", "0.0", true), ("dam", "", "0.00", true),
        ("load", "g/rev", "0.00", false), ("maf", "g/s", "0", false), ("wgdc", "%", "0", false), ("throttle", "%", "0", false), ("pedal", "%", "0", false), ("speed", "mph", "0", false), ("rpm", "rpm", "0", false), ("iat", "°F", "0", false), ("coolant", "°F", "0", false), ("rail", "psi", "0", false),
    };

    public static List<CompareLane> Lanes(LogStretch a, LogStretch b, bool byRpm)
    {
        var lanes = new List<CompareLane>();
        var (a0, a1) = Span(a, byRpm);
        var (b0, b1) = Span(b, byRpm);
        double from = Math.Min(a0, b0), to = Math.Max(a1, b1);
        if (!(to > from)) return lanes;
        int n = byRpm ? (int)((to - from) / 50) + 1 : Math.Clamp((int)((to - from) / 0.05) + 1, 2, 4000);
        var x = Enumerable.Range(0, n).Select(i => from + (to - from) * i / (n - 1)).ToArray();
        foreach (var (role, unit, format, _) in Roles)
        {
            if (byRpm && role == "rpm") continue;
            if (!a.Log.Has(role) || !b.Log.Has(role)) continue;
            var lane = new CompareLane(role, role == "dam" ? a.Log.DamWord : Channels.Label(role), unit, format, x, Resample(a, role, x, byRpm), Resample(b, role, x, byRpm));
            if (lane.MaxA != null && lane.MaxB != null) lanes.Add(lane);
        }
        return lanes;
    }

    private static (double, double) Span(LogStretch s, bool byRpm)
    {
        if (!byRpm) return (0, s.Log.TimeS[s.EndRow] - s.Log.TimeS[s.StartRow]);
        var r = Enumerable.Range(s.StartRow, s.EndRow - s.StartRow + 1).Select(i => s.Log.Get("rpm", i)).OfType<double>().ToList();
        return r.Count == 0 ? (double.PositiveInfinity, double.NegativeInfinity) : (r.Min(), r.Max());
    }

    /// <summary>A channel at each x, straight-line between the two readings around it. No reading within reach leaves it blank.</summary>
    private static double[] Resample(LogStretch s, string role, double[] x, bool byRpm)
    {
        var pts = new List<(double X, double V)>();
        double high = double.NegativeInfinity;
        for (int r = s.StartRow; r <= s.EndRow; r++)
        {
            if (s.Log.Get(role, r) is not double v) continue;
            double px;
            if (byRpm)
            {
                // Engine speed wobbles on the way up. Keeping only new highs makes it a proper axis.
                if (s.Log.Get("rpm", r) is not double rpm || rpm <= high) continue;
                px = high = rpm;
            }
            else px = s.Log.TimeS[r] - s.Log.TimeS[s.StartRow];
            pts.Add((px, v));
        }
        double reach = byRpm ? 600 : 1.5;
        var o = new double[x.Length];
        for (int i = 0, k = 0; i < x.Length; i++)
        {
            while (k < pts.Count && pts[k].X < x[i] - 1e-9) k++;
            if (k < pts.Count && Math.Abs(pts[k].X - x[i]) < 1e-6) o[i] = pts[k].V;
            else if (k == 0 || k == pts.Count || pts[k].X - pts[k - 1].X > reach) o[i] = double.NaN;
            else { var (p, q) = (pts[k - 1], pts[k]); o[i] = p.V + (q.V - p.V) * (x[i] - p.X) / (q.X - p.X); }
        }
        return o;
    }

    /// <summary>
    /// How long each took between the same two engine speeds: the plainest answer to "which was quicker". The range is the widest
    /// both cover, in whole 250s. Null if they don't share at least 1,000 rpm.
    /// </summary>
    public static (double FromRpm, double ToRpm, double SecondsA, double SecondsB)? TimeBetween(LogStretch a, LogStretch b)
    {
        var (a0, a1) = Span(a, true);
        var (b0, b1) = Span(b, true);
        double from = Math.Ceiling(Math.Max(a0, b0) / 250) * 250, to = Math.Floor(Math.Min(a1, b1) / 250) * 250;
        if (!(to - from >= 1000)) return null;
        return Cross(a, to) - Cross(a, from) is double ta && Cross(b, to) - Cross(b, from) is double tb && ta > 0 && tb > 0 ? (from, to, ta, tb) : null;
    }

    private static double? Cross(LogStretch s, double rpm)
    {
        double pt = double.NaN, pr = double.NaN;
        for (int r = s.StartRow; r <= s.EndRow; r++)
        {
            if (s.Log.Get("rpm", r) is not double v) continue;
            double t = s.Log.TimeS[r];
            if (v >= rpm) return double.IsNaN(pr) || v <= pr ? t : pt + (t - pt) * (rpm - pr) / (v - pr);
            (pt, pr) = (t, v);
        }
        return null;
    }
}

/// <summary>One timed run in a log.</summary>
/// <param name="TrapMph">Speed at the end, for the distances.</param>
public sealed record SpeedRun(string Name, double StartS, double Seconds, double? TrapMph = null);

/// <summary>
/// Acceleration times from the car's own speed reading. From a stop, the clock starts at the last standstill sample. The reading comes
/// in steps and a few times a second, so expect it to be off by a tenth or two against a timing slip.
/// </summary>
public static class SpeedRuns
{
    private const double FeetPerSecond = 1.4666667;   // per mph

    public static List<SpeedRun> Find(LoggedData log)
    {
        var runs = new List<SpeedRun>();
        if (!log.Has("speed")) return runs;
        var p = Enumerable.Range(0, log.RowCount).Select(r => (T: log.TimeS[r], V: log.Get("speed", r))).Where(x => x.V is >= 0 and < 250).Select(x => (x.T, V: x.V!.Value)).ToList();

        // From a stop: the last still sample before the car moves off, then up to where it slows down again.
        for (int i = 0; i + 1 < p.Count; i++)
        {
            if (p[i].V > 1 || p[i + 1].V <= 1) continue;
            int end = End(p, i + 1), go = i;
            while (go > 0 && p[go].V > p[go - 1].V) go--;   // back to where it first moved
            foreach (var to in new[] { 30, 60, 100 })
                if (Reach(p, go, end, to) is double t) runs.Add(new($"0 to {to} mph", p[go].T, t - p[go].T));
            foreach (var (name, want) in new[] { ("60 feet", 60.0), ("Eighth mile", 660.0), ("Quarter mile", 1320.0) })
                if (Distance(p, go, end, want) is { } d) runs.Add(new(name, p[go].T, d.T - p[go].T, want > 60 ? d.V : null));
            i = Math.Max(i, end - 1);
        }
        // On the move: only when the car went through both speeds without backing off.
        for (int i = 0; i + 1 < p.Count; i++)
        {
            if (p[i].V >= 60 || p[i + 1].V < 60) continue;
            int end = End(p, i + 1);
            if (Reach(p, i, end, 60) is double a && Reach(p, i, end, 130) is double b) runs.Add(new("60 to 130 mph", a, b - a));
            i = Math.Max(i, end - 1);
        }
        return runs;
    }

    /// <summary>The last sample before speed falls 3 mph under its high (a shift dips less than that), or before a gap in the log.</summary>
    private static int End(List<(double T, double V)> p, int from)
    {
        double high = p[from].V;
        int i = from;
        for (; i + 1 < p.Count; i++)
        {
            high = Math.Max(high, p[i + 1].V);
            if (p[i + 1].V < high - 3 || p[i + 1].T - p[i].T > 2) break;
        }
        return i;
    }

    private static double? Reach(List<(double T, double V)> p, int from, int end, double mph)
    {
        for (int i = from + 1; i <= end; i++)
            if (p[i].V >= mph) return p[i].V > p[i - 1].V && p[i - 1].V < mph ? p[i - 1].T + (p[i].T - p[i - 1].T) * (mph - p[i - 1].V) / (p[i].V - p[i - 1].V) : p[i].T;
        return null;
    }

    private static (double T, double V)? Distance(List<(double T, double V)> p, int from, int end, double feet)
    {
        double done = 0;
        for (int i = from + 1; i <= end; i++)
        {
            double dt = p[i].T - p[i - 1].T, step = (p[i].V + p[i - 1].V) / 2 * FeetPerSecond * dt;
            if (done + step >= feet && step > 0) { double f = (feet - done) / step; return (p[i - 1].T + dt * f, p[i - 1].V + (p[i].V - p[i - 1].V) * f); }
            done += step;
        }
        return null;
    }
}
