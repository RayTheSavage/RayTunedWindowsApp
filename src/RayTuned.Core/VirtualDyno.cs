namespace RayTuned.Core;

/// <summary>
/// The car and conditions a virtual dyno needs. A virtual dyno reads power from how hard the car accelerates,
/// not from a torque sensor, so it needs the car's weight and the drag it's pushing through. Defaults are a
/// typical loaded WRX. Drivetrain loss turns wheel power into an estimated crank figure.
/// </summary>
public sealed record DynoParams
{
    /// <summary>Total weight being accelerated — car, driver, fuel — in pounds.</summary>
    public double WeightLb { get; init; } = 3500;
    /// <summary>Drag area Cd×A (m²). ~0.74 for a WRX (Cd ≈ 0.34, frontal area ≈ 2.2 m²).</summary>
    public double DragArea { get; init; } = 0.74;
    /// <summary>Air density (kg/m³). 1.20 at ~20 °C sea level.</summary>
    public double AirDensity { get; init; } = 1.20;
    /// <summary>Rolling-resistance coefficient. ~0.015 on pavement.</summary>
    public double RollingResistance { get; init; } = 0.015;
    /// <summary>Fraction lost through the drivetrain, to estimate crank power from wheel power. ~0.15 for AWD.</summary>
    public double DrivetrainLoss { get; init; } = 0.15;
    /// <summary>RPM bucket width for the output curve.</summary>
    public double RpmStep { get; init; } = 250;
}

/// <summary>One point on a virtual-dyno curve.</summary>
public sealed record DynoPoint(double Rpm, double WheelHp, double CrankHp, double CrankTorqueLbFt);

/// <summary>A finished virtual-dyno run: the curve plus the peak numbers.</summary>
public sealed record DynoResult(IReadOnlyList<DynoPoint> Curve, double PeakWheelHp, double PeakCrankHp, double PeakTorqueLbFt, double PeakHpRpm, double PeakTorqueRpm)
{
    public bool HasData => Curve.Count > 0;
}

/// <summary>
/// Estimates a power and torque curve from a single WOT pull. Physics: acceleration → force (mass × a, plus
/// the aero and rolling drag the car overcomes) → wheel power (force × speed) → crank power (÷ 1 − loss) →
/// torque (hp × 5252 ÷ rpm). It's an estimate, not a chassis dyno: weight and drag are inputs, and a clean
/// single-gear pull on flat ground reads best. COBB dropped their on-device version for accuracy — treat the
/// numbers as a trend between tunes, not gospel.
/// </summary>
public static class VirtualDyno
{
    private const double Hp = 745.6999; // watts per hp
    private const double G = 9.80665;
    private const double LbToKg = 0.45359237;
    private const double MphToMs = 0.44704;

    /// <summary>Speed in m/s from a gear's overall ratio and tyre size, for logs with no vehicle-speed channel.</summary>
    public static double SpeedMsFromRpm(double rpm, double overallRatio, double tyreDiameterInches)
    {
        if (overallRatio <= 0) return double.NaN;
        double wheelRpm = rpm / overallRatio;
        double circMetres = Math.PI * tyreDiameterInches * 0.0254;
        return wheelRpm / 60.0 * circMetres;
    }

    /// <summary>
    /// Build the curve from aligned time (s), speed (m/s) and rpm arrays over one pull. Speed is smoothed and
    /// differentiated over a short window; each sample's power is binned by RPM and the bin average is kept.
    /// </summary>
    public static DynoResult Compute(double[] timeS, double[] speedMs, double[] rpm, DynoParams p)
    {
        int n = timeS.Length;
        if (n < 5 || speedMs.Length != n || rpm.Length != n)
            return new DynoResult(Array.Empty<DynoPoint>(), 0, 0, 0, 0, 0);

        double mass = p.WeightLb * LbToKg;
        var speed = MovingAverage(speedMs, 5);

        // Accumulate wheel power per RPM bucket.
        var sum = new Dictionary<int, (double hp, int count)>();
        for (int i = 0; i < n; i++)
        {
            double v = speed[i], r = rpm[i];
            if (double.IsNaN(v) || double.IsNaN(r) || v <= 1) continue;
            double a = Slope(timeS, speed, i, 3);
            if (double.IsNaN(a) || a <= 0) continue; // only count accelerating samples

            double fInertia = mass * a;
            double fAero = 0.5 * p.AirDensity * p.DragArea * v * v;
            double fRoll = p.RollingResistance * mass * G;
            double watts = (fInertia + fAero + fRoll) * v;
            double wheelHp = watts / Hp;
            if (wheelHp <= 0 || wheelHp > 2000) continue; // reject noise spikes

            int bucket = (int)Math.Round(r / p.RpmStep) * (int)p.RpmStep;
            var cur = sum.TryGetValue(bucket, out var e) ? e : (0.0, 0);
            sum[bucket] = (cur.Item1 + wheelHp, cur.Item2 + 1);
        }

        var curve = new List<DynoPoint>();
        foreach (var kv in sum.OrderBy(k => k.Key))
        {
            double wheelHp = kv.Value.hp / kv.Value.count;
            double crankHp = wheelHp / (1 - p.DrivetrainLoss);
            double torque = kv.Key > 0 ? crankHp * 5252.0 / kv.Key : 0;
            curve.Add(new DynoPoint(kv.Key, wheelHp, crankHp, torque));
        }

        if (curve.Count == 0) return new DynoResult(curve, 0, 0, 0, 0, 0);
        var peakHp = curve.MaxBy(c => c.CrankHp)!;
        var peakTq = curve.MaxBy(c => c.CrankTorqueLbFt)!;
        return new DynoResult(curve, curve.Max(c => c.WheelHp), peakHp.CrankHp, peakTq.CrankTorqueLbFt, peakHp.Rpm, peakTq.Rpm);
    }

    /// <summary>Convenience: run the dyno on a detected pull, pulling speed from the log or deriving it from RPM.</summary>
    public static DynoResult ForPull(LoggedData log, Pull pull, DynoParams p, double? overallRatio = null, double tyreDiameterInches = 26)
    {
        int rpmCol = log.Role("rpm");
        int speedCol = log.Role("speed");
        int n = pull.Rows;
        var t = new double[n];
        var rpm = new double[n];
        var spd = new double[n];
        for (int i = 0; i < n; i++)
        {
            int row = pull.StartRow + i;
            t[i] = log.TimeS[row];
            rpm[i] = log.At(row, rpmCol);
            if (speedCol >= 0 && !double.IsNaN(log.At(row, speedCol)))
                spd[i] = log.At(row, speedCol) * MphToMs;
            else if (overallRatio is double gr)
                spd[i] = SpeedMsFromRpm(rpm[i], gr, tyreDiameterInches);
            else
                spd[i] = double.NaN;
        }
        return Compute(t, spd, rpm, p);
    }

    private static double[] MovingAverage(double[] x, int window)
    {
        int half = window / 2;
        var outp = new double[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            double s = 0; int c = 0;
            for (int j = Math.Max(0, i - half); j <= Math.Min(x.Length - 1, i + half); j++)
                if (!double.IsNaN(x[j])) { s += x[j]; c++; }
            outp[i] = c > 0 ? s / c : double.NaN;
        }
        return outp;
    }

    /// <summary>Least-squares slope dy/dx over ±<paramref name="half"/> samples around i (handles uneven time steps).</summary>
    private static double Slope(double[] x, double[] y, int i, int half)
    {
        int lo = Math.Max(0, i - half), hi = Math.Min(x.Length - 1, i + half);
        double sx = 0, sy = 0, sxx = 0, sxy = 0; int c = 0;
        for (int j = lo; j <= hi; j++)
        {
            if (double.IsNaN(x[j]) || double.IsNaN(y[j])) continue;
            sx += x[j]; sy += y[j]; sxx += x[j] * x[j]; sxy += x[j] * y[j]; c++;
        }
        if (c < 2) return double.NaN;
        double denom = c * sxx - sx * sx;
        if (Math.Abs(denom) < 1e-12) return double.NaN;
        return (c * sxy - sx * sy) / denom;
    }
}
