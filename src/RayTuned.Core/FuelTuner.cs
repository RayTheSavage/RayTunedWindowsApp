namespace RayTuned.Core;

/// <summary>A correction the log asks for at one MAF-sensor voltage: multiply the current airflow reading by <see cref="Factor"/>.</summary>
public sealed record MafObservation(double Voltage, double Factor);

/// <summary>What the tuner suggests for one voltage breakpoint of the MAF scaling table.</summary>
public sealed record MafSuggestion(double Voltage, double Current, double Suggested, int Samples)
{
    public double ChangePct => Current != 0 ? (Suggested / Current - 1) * 100 : 0;
    public bool Changed => Samples > 0 && Math.Abs(Suggested - Current) > 1e-9;
}

public sealed record MafTuneOptions
{
    /// <summary>A breakpoint needs at least this many log samples before the tuner will move it.</summary>
    public int MinSamples { get; init; } = 6;
    /// <summary>Never move a breakpoint more than this percent in one pass — stay conservative, re-log, repeat.</summary>
    public double MaxChangePct { get; init; } = 25;
    /// <summary>Below this commanded AFR the ECU is in open loop (enrichment); above it, closed loop on the trims.</summary>
    public double OpenLoopAfr { get; init; } = 14.3;
    /// <summary>Stoichiometric AFR used when a log has no commanded-AFR channel.</summary>
    public double StoichAfr { get; init; } = 14.7;
}

/// <summary>
/// Turns a log into MAF-scaling suggestions — the classic Subaru "fix the airflow table from your fuel data"
/// workflow. In closed loop the fuel trims (STFT+LTFT) say how far the MAF table is off; in open loop the
/// measured-vs-commanded AFR does. Each sample becomes a correction factor at its MAF voltage, factors are
/// pooled onto the table's voltage breakpoints, and a breakpoint moves only when it has enough data — never
/// more than a set step, so you re-log and converge instead of chasing one bad sample.
/// </summary>
public static class MafTuner
{
    /// <summary>Pull correction factors out of a log. Empty if it has no MAF-voltage channel to tie them to.</summary>
    public static IReadOnlyList<MafObservation> Observe(LoggedData log, MafTuneOptions? options = null)
    {
        var opt = options ?? new MafTuneOptions();
        int vCol = log.Role("mafv");
        if (vCol < 0) return Array.Empty<MafObservation>();
        int afrCol = log.Role("afr"), cmdCol = log.Role("cmdAfr"), stftCol = log.Role("stft"), ltftCol = log.Role("ltft");

        var obs = new List<MafObservation>();
        for (int r = 0; r < log.RowCount; r++)
        {
            double v = log.At(r, vCol);
            if (double.IsNaN(v) || v <= 0) continue;

            double afr = afrCol >= 0 ? log.At(r, afrCol) : double.NaN;
            double cmd = cmdCol >= 0 ? log.At(r, cmdCol) : double.NaN;
            double stft = stftCol >= 0 ? log.At(r, stftCol) : double.NaN;
            double ltft = ltftCol >= 0 ? log.At(r, ltftCol) : double.NaN;

            double? factor = FactorFor(afr, cmd, stft, ltft, opt);
            if (factor is double f && f > 0.5 && f < 1.5) obs.Add(new MafObservation(v, f));
        }
        return obs;
    }

    /// <summary>
    /// The correction factor for one sample. Open loop (commanded richer than stoich): measured ÷ commanded,
    /// so a lean reading asks for more airflow. Closed loop: 1 + total fuel trim, since the trims already hold
    /// AFR at target and encode the MAF error directly.
    /// </summary>
    public static double? FactorFor(double afr, double cmd, double stft, double ltft, MafTuneOptions opt)
    {
        bool openLoop = !double.IsNaN(cmd) && cmd < opt.OpenLoopAfr;
        if (openLoop)
            return !double.IsNaN(afr) && afr > 0 ? afr / cmd : (double?)null;

        if (!double.IsNaN(stft) || !double.IsNaN(ltft))
        {
            double trim = (double.IsNaN(stft) ? 0 : stft) + (double.IsNaN(ltft) ? 0 : ltft);
            return 1 + trim / 100.0;
        }
        // No trims and we're at/near stoich: fall back to measured vs stoich.
        return !double.IsNaN(afr) && afr > 0 ? afr / opt.StoichAfr : (double?)null;
    }

    /// <summary>
    /// Suggest new MAF-scaling values. <paramref name="voltages"/> and <paramref name="current"/> are the
    /// table's X axis and its values; each observation is pooled onto its nearest voltage breakpoint.
    /// </summary>
    public static IReadOnlyList<MafSuggestion> Suggest(double[] voltages, double[] current,
        IEnumerable<MafObservation> observations, MafTuneOptions? options = null)
    {
        var opt = options ?? new MafTuneOptions();
        int n = voltages.Length;
        var factorSum = new double[n];
        var counts = new int[n];
        foreach (var o in observations)
        {
            int idx = CellTracking.Nearest(voltages, o.Voltage);
            if (idx < 0) continue;
            factorSum[idx] += o.Factor;
            counts[idx]++;
        }

        var result = new List<MafSuggestion>(n);
        double maxUp = 1 + opt.MaxChangePct / 100.0, maxDn = 1 - opt.MaxChangePct / 100.0;
        for (int i = 0; i < n; i++)
        {
            double cur = i < current.Length ? current[i] : 0;
            if (counts[i] < opt.MinSamples)
            {
                result.Add(new MafSuggestion(voltages[i], cur, cur, counts[i]));
                continue;
            }
            double factor = Math.Clamp(factorSum[i] / counts[i], maxDn, maxUp);
            result.Add(new MafSuggestion(voltages[i], cur, cur * factor, counts[i]));
        }
        return result;
    }
}
