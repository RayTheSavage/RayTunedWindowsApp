namespace RayTuned.Core;

/// <summary>Summary numbers for one logged channel, computed over its finite samples (NaN/∞ ignored).</summary>
public sealed record ChannelStats(
    int Count, double Min, double Max, double Mean, double StdDev,
    double Median, double P5, double P95)
{
    public double Range => Max - Min;
}

/// <summary>A histogram of one channel: equal-width bins from <see cref="Start"/>, each <see cref="BinWidth"/> wide.</summary>
public sealed record Histogram(double Start, double BinWidth, int[] Counts)
{
    public int BinCount => Counts.Length;
    public int Total { get { int t = 0; foreach (var c in Counts) t += c; return t; } }
    public int Max { get { int m = 0; foreach (var c in Counts) if (c > m) m = c; return m; } }

    /// <summary>The [low, high) real-value edges of bin <paramref name="i"/>.</summary>
    public (double Low, double High) Edge(int i) => (Start + i * BinWidth, Start + (i + 1) * BinWidth);
}

/// <summary>
/// The descriptive statistics behind the log-analysis views: per-channel min/max/average/spread and
/// histograms, plus how strongly two channels move together (Pearson correlation) and a whole-log
/// correlation matrix. Pure maths over the logged numbers, so every piece is unit-tested; the views
/// just draw the results.
/// </summary>
public static class LogStats
{
    /// <summary>Min, max, mean, standard deviation and a few percentiles for a channel. Null if nothing is finite.</summary>
    public static ChannelStats? Describe(IReadOnlyList<double> values)
    {
        var xs = Finite(values);
        if (xs.Count == 0) return null;
        xs.Sort();

        double min = xs[0], max = xs[^1];
        double sum = 0;
        foreach (var v in xs) sum += v;
        double mean = sum / xs.Count;

        double sq = 0;
        foreach (var v in xs) { double d = v - mean; sq += d * d; }
        double sd = xs.Count > 1 ? Math.Sqrt(sq / (xs.Count - 1)) : 0; // sample standard deviation

        return new ChannelStats(xs.Count, min, max, mean, sd,
            Percentile(xs, 0.50), Percentile(xs, 0.05), Percentile(xs, 0.95));
    }

    /// <summary>The <paramref name="q"/> (0..1) percentile of an already-sorted list, by linear interpolation.</summary>
    public static double Percentile(IReadOnlyList<double> sorted, double q)
    {
        int n = sorted.Count;
        if (n == 0) return double.NaN;
        if (n == 1) return sorted[0];
        double pos = Math.Clamp(q, 0, 1) * (n - 1);
        int lo = (int)Math.Floor(pos);
        int hi = (int)Math.Ceiling(pos);
        if (lo == hi) return sorted[lo];
        double frac = pos - lo;
        return sorted[lo] + (sorted[hi] - sorted[lo]) * frac;
    }

    /// <summary>
    /// Bin a channel into <paramref name="bins"/> equal-width buckets across its finite range. When every
    /// value is the same (zero range) the bins span a tiny window around it so one bar still shows. Null if
    /// nothing is finite.
    /// </summary>
    public static Histogram? MakeHistogram(IReadOnlyList<double> values, int bins = 24)
    {
        bins = Math.Max(1, bins);
        var range = LogSeries.FiniteRange(values);
        if (range is not ({ } min, { } max)) return null;

        double width = max > min ? (max - min) / bins : Math.Max(Math.Abs(min) * 1e-3, 1e-6);
        double start = max > min ? min : min - width * bins / 2;

        var counts = new int[bins];
        foreach (var v in values)
        {
            if (!double.IsFinite(v)) continue;
            int b = (int)((v - start) / width);
            if (b < 0) b = 0; else if (b >= bins) b = bins - 1; // the max value lands in the last bin
            counts[b]++;
        }
        return new Histogram(start, width, counts);
    }

    /// <summary>
    /// Pearson correlation of two channels over the rows where both are finite: +1 move together, −1 opposite,
    /// 0 unrelated. Null when fewer than two shared points or either channel doesn't vary.
    /// </summary>
    public static double? Correlation(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        int n = Math.Min(a.Count, b.Count);
        double sx = 0, sy = 0;
        int m = 0;
        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(a[i]) || !double.IsFinite(b[i])) continue;
            sx += a[i]; sy += b[i]; m++;
        }
        if (m < 2) return null;
        double mx = sx / m, my = sy / m;

        double cov = 0, vx = 0, vy = 0;
        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(a[i]) || !double.IsFinite(b[i])) continue;
            double dx = a[i] - mx, dy = b[i] - my;
            cov += dx * dy; vx += dx * dx; vy += dy * dy;
        }
        if (vx <= 0 || vy <= 0) return null; // a flat channel has no correlation to report
        double r = cov / Math.Sqrt(vx * vy);
        return Math.Clamp(r, -1, 1);
    }

    /// <summary>
    /// Correlation of every pair of the given channels: <c>result[i, j]</c> is <see cref="Correlation"/> of
    /// channel i with channel j (NaN where it's undefined). The diagonal is 1 for a channel that varies.
    /// </summary>
    public static double[,] CorrelationMatrix(IReadOnlyList<IReadOnlyList<double>> channels)
    {
        int n = channels.Count;
        var m = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = i; j < n; j++)
            {
                double v = (i == j ? Correlation(channels[i], channels[i]) : Correlation(channels[i], channels[j])) ?? double.NaN;
                m[i, j] = v;
                m[j, i] = v;
            }
        return m;
    }

    private static List<double> Finite(IReadOnlyList<double> values)
    {
        var xs = new List<double>(values.Count);
        foreach (var v in values) if (double.IsFinite(v)) xs.Add(v);
        return xs;
    }
}
