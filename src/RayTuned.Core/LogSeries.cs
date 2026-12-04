namespace RayTuned.Core;

/// <summary>
/// Small, testable helpers for the log viewer / playback: finding the sample nearest a scrub time, and a
/// channel's finite value range for scaling a trace. Drawing and channel selection live in the view; this is
/// just the maths that benefits from a test.
/// </summary>
public static class LogSeries
{
    /// <summary>
    /// Index of the row whose timestamp is closest to <paramref name="t"/> seconds. Assumes <paramref name="timeS"/>
    /// is ascending (as a log always is). Returns -1 for an empty series; clamps to the ends outside the range.
    /// </summary>
    public static int NearestRow(IReadOnlyList<double> timeS, double t)
    {
        int n = timeS.Count;
        if (n == 0) return -1;
        if (t <= timeS[0]) return 0;
        if (t >= timeS[n - 1]) return n - 1;

        int lo = 0, hi = n - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (timeS[mid] < t) lo = mid; else hi = mid;
        }
        return (t - timeS[lo]) <= (timeS[hi] - t) ? lo : hi;
    }

    /// <summary>Min and max of a channel, skipping NaN/∞. Null when nothing in it is finite.</summary>
    public static (double Min, double Max)? FiniteRange(IReadOnlyList<double> values)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        bool any = false;
        foreach (var v in values)
        {
            if (!double.IsFinite(v)) continue;
            any = true;
            if (v < min) min = v;
            if (v > max) max = v;
        }
        return any ? (min, max) : null;
    }
}
