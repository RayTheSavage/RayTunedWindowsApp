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

/// <summary>A proposed change to one table cell: where it is, the current and suggested value, how many log
/// samples backed it and a per-tuner detail number (the average fuel factor, or the worst knock pulled).</summary>
public sealed record CellChange(int Row, int Col, double Current, double Suggested, int Samples, double Detail)
{
    public double Delta => Suggested - Current;
    public double ChangePct => Current != 0 ? (Suggested / Current - 1) * 100 : 0;
    public bool Changed => Samples > 0 && Math.Abs(Suggested - Current) > 1e-9;
}

/// <summary>
/// Auto-tunes a whole fuel/airflow map (2D or 3D, addressed by RPM and load/MAP) from a log — the cell-by-cell
/// version of <see cref="MafTuner"/>. Each log sample becomes a fuel correction factor (open loop:
/// measured ÷ commanded AFR; closed loop: 1 + total trim), pooled onto the cell the engine was in. A cell moves
/// only when it has enough samples, and never more than a set step per pass, so you re-log and converge. The
/// suggestions are always shown before/after and applied by the owner — nothing is written to the car here.
/// </summary>
public static class FuelTableTuner
{
    /// <summary>
    /// Per-cell suggestions for <paramref name="table"/> from <paramref name="log"/>. <paramref name="current"/>
    /// is the table's values (row-major, length = cells); <paramref name="rom"/> gives the axis breakpoints.
    /// Returns a change for every cell that saw at least one usable sample (so the overlay can show coverage);
    /// filter on <see cref="CellChange.Changed"/> for the ones to write.
    /// </summary>
    public static IReadOnlyList<CellChange> Suggest(RomTable table, byte[] rom, LoggedData log, double[] current, MafTuneOptions? options = null)
    {
        var opt = options ?? new MafTuneOptions();
        int afrCol = log.Role("afr"), cmdCol = log.Role("cmdAfr"), stftCol = log.Role("stft"), ltftCol = log.Role("ltft");
        if (afrCol < 0 && stftCol < 0 && ltftCol < 0) return Array.Empty<CellChange>();

        int rows = table.Rows, cols = table.Cols;
        var sum = new double[rows, cols];
        var cnt = new int[rows, cols];
        var colCache = new Dictionary<string, int>();
        int Col(string role) { if (!colCache.TryGetValue(role, out var c)) { c = log.Role(role); colCache[role] = c; } return c; }

        for (int r = 0; r < log.RowCount; r++)
        {
            double afr = Val(log, r, afrCol), cmd = Val(log, r, cmdCol), stft = Val(log, r, stftCol), ltft = Val(log, r, ltftCol);
            double? factor = MafTuner.FactorFor(afr, cmd, stft, ltft, opt);
            if (factor is not double f || f <= 0.5 || f >= 1.5) continue;

            double? Get(string role) { int c = Col(role); if (c < 0) return null; double x = log.At(r, c); return double.IsFinite(x) ? x : (double?)null; }
            var cell = CellTracking.Cell(table, rom, Get);
            if (cell is not { } cc) continue;
            sum[cc.Row, cc.Col] += f;
            cnt[cc.Row, cc.Col]++;
        }

        double maxUp = 1 + opt.MaxChangePct / 100.0, maxDn = 1 - opt.MaxChangePct / 100.0;
        var result = new List<CellChange>();
        for (int row = 0; row < rows; row++)
            for (int col = 0; col < cols; col++)
            {
                int n = cnt[row, col];
                if (n == 0) continue;
                int idx = table.Index(row, col);
                double cur = idx < current.Length ? current[idx] : 0;
                double avg = sum[row, col] / n;
                double suggested = n >= opt.MinSamples ? cur * Math.Clamp(avg, maxDn, maxUp) : cur;
                result.Add(new CellChange(row, col, cur, suggested, n, Detail: avg));
            }
        return result;
    }

    private static double Val(LoggedData log, int r, int col) => col >= 0 ? log.At(r, col) : double.NaN;
}

public sealed record KnockTimingOptions
{
    /// <summary>A cell needs its worst knock correction at or below this (deg) before timing is pulled there.</summary>
    public double ReactAt { get; init; } = -1.0;
    /// <summary>Never pull more than this much timing (deg) from a cell in one pass.</summary>
    public double MaxPullDeg { get; init; } = 2.0;
    /// <summary>A cell needs at least this many knocking samples before it's acted on (ignore a one-off).</summary>
    public int MinSamples { get; init; } = 2;
}

/// <summary>
/// Suggests pulling ignition timing where a log shows knock. For each cell of a timing table it pools the
/// knock corrections (Feedback + Fine) the ECU applied, and where a cell knocked past the react line it
/// proposes lowering that cell's timing by what the ECU was already pulling — capped per pass. It's a
/// conservative "bake in the correction so the ECU stops having to", always reviewed and applied by the owner.
/// </summary>
public static class KnockTimingAdvisor
{
    /// <summary>
    /// Per-cell timing suggestions for <paramref name="table"/> from the knock channels in <paramref name="log"/>.
    /// <paramref name="current"/> is the table's values (row-major); <paramref name="rom"/> gives the axes.
    /// Returns a change for every cell that knocked; filter on <see cref="CellChange.Changed"/> to write.
    /// </summary>
    public static IReadOnlyList<CellChange> Suggest(RomTable table, byte[] rom, LoggedData log, double[] current, KnockTimingOptions? options = null)
    {
        var opt = options ?? new KnockTimingOptions();
        int fbkc = log.Role("fbkc"), flkc = log.Role("flkc");
        if (fbkc < 0 && flkc < 0) return Array.Empty<CellChange>();

        int rows = table.Rows, cols = table.Cols;
        var worst = new double[rows, cols];   // most-negative total correction seen in the cell
        var cnt = new int[rows, cols];        // samples at or below the react line
        var colCache = new Dictionary<string, int>();
        int Col(string role) { if (!colCache.TryGetValue(role, out var c)) { c = log.Role(role); colCache[role] = c; } return c; }

        for (int r = 0; r < log.RowCount; r++)
        {
            double fb = fbkc >= 0 && double.IsFinite(log.At(r, fbkc)) ? log.At(r, fbkc) : 0;
            double fl = flkc >= 0 && double.IsFinite(log.At(r, flkc)) ? log.At(r, flkc) : 0;
            double corr = fb + fl;
            if (corr > opt.ReactAt) continue; // only where timing was being pulled

            double? Get(string role) { int c = Col(role); if (c < 0) return null; double x = log.At(r, c); return double.IsFinite(x) ? x : (double?)null; }
            var cell = CellTracking.Cell(table, rom, Get);
            if (cell is not { } cc) continue;
            if (corr < worst[cc.Row, cc.Col]) worst[cc.Row, cc.Col] = corr;
            cnt[cc.Row, cc.Col]++;
        }

        var result = new List<CellChange>();
        for (int row = 0; row < rows; row++)
            for (int col = 0; col < cols; col++)
            {
                int n = cnt[row, col];
                if (n == 0) continue;
                int idx = table.Index(row, col);
                double cur = idx < current.Length ? current[idx] : 0;
                // Pull by what the ECU pulled, but never more than the per-pass cap. worst is negative.
                double pull = n >= opt.MinSamples ? Math.Max(worst[row, col], -opt.MaxPullDeg) : 0;
                result.Add(new CellChange(row, col, cur, cur + pull, n, Detail: worst[row, col]));
            }
        return result;
    }
}
