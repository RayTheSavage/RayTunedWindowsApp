using System.IO;

namespace RayTuned.Core;

/// <summary>
/// A saved log loaded for analysis: time, plus one column per logged channel with header "Name (Unit)". Reads RayTuned's own CSV,
/// RomRaider's, a COBB Accessport's and EcuTek's (see <see cref="LogReader"/>). Missing cells are <see cref="double.NaN"/>. Channels
/// are found by role (rpm, throttle, afr…) so analysis works whatever the tool called them.
/// </summary>
public sealed class LoggedData : IChannelRows
{
    public IReadOnlyList<string> Headers { get; }
    /// <summary>Time of each row in seconds from the first sample.</summary>
    public double[] TimeS { get; }
    public int RowCount => TimeS.Length;
    public int ColCount => Headers.Count;
    /// <summary>Which column plays which role, and the unit conversions that go with it.</summary>
    public ChannelMap Channels { get; }
    /// <summary>The tool, car and map the file names, if it does.</summary>
    public LogSource Source { get; }
    /// <summary>The file was compressed and ends too early, so this is only the first part of the drive.</summary>
    public bool CutShort { get; private set; }
    /// <summary>Columns up to here are from the file. The rest are math channels, which never stand in for a real reading.</summary>
    public int FileColumns { get; }

    private readonly double[][] _cols;  // _cols[col][row]

    private LoggedData(IReadOnlyList<string> headers, double[] timeS, double[][] cols, LogSource source, int fileColumns)
    {
        Headers = headers; TimeS = timeS; _cols = cols; Source = source; FileColumns = fileColumns;
        // Column 0 is time: give it a name no role can match, so column numbers stay the same everywhere.
        Channels = new ChannelMap(headers.Select((h, i) => i == 0 || i >= fileColumns ? ("#", "") : Core.Channels.SplitHeader(h)).ToList());
    }

    public static LoggedData Load(string csvPath)
    {
        // Shared read, so a log can be looked at while it's still being recorded.
        using var f = new FileStream(csvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (f.Length > 600_000_000) throw new InvalidDataException("That file is too big to be a log.");
        using var m = new MemoryStream();
        f.CopyTo(m);
        var lines = LogReader.Lines(LogReader.Unpack(m.ToArray(), out bool cutShort));
        if (cutShort) lines.RemoveAt(lines.Count - 1);   // the last row may stop in the middle of a number
        var log = Parse(lines);
        log.CutShort = cutShort;
        return log;
    }

    public static LoggedData Parse(IReadOnlyList<string> lines)
    {
        var t = LogReader.Read(lines);
        return new(t.Headers, t.TimeS, t.Columns, t.Source, t.Headers.Count);
    }

    /// <summary>The same log with math channels added. One the log hasn't the channels for, or that can't be read, is left out.</summary>
    public LoggedData With(IEnumerable<MathChannel> math)
    {
        var headers = Headers.Take(FileColumns).ToList();
        var cols = _cols.Take(FileColumns).ToList();
        foreach (var m in math)
        {
            double[]? v;
            // Each one sees the file's channels and the math channels before it.
            try { v = MathFormula.Parse(m.Formula).Evaluate(new(headers, TimeS, cols.ToArray(), Source, FileColumns)); } catch (FormatException) { continue; }
            if (v == null) continue;
            headers.Add(m.Unit.Length > 0 ? $"{m.Name} ({m.Unit})" : m.Name);
            cols.Add(v);
        }
        return new(headers, TimeS, cols.ToArray(), Source, FileColumns) { CutShort = CutShort };
    }

    /// <summary>The value in a column at a row, or NaN. Column -1/null gives NaN.</summary>
    public double At(int row, int col) => col >= 0 && col < ColCount ? _cols[col][row] : double.NaN;
    public double[] Column(int col) => _cols[col];

    /// <summary>Index of the first column whose header contains any keyword (case-insensitive), or -1.</summary>
    public int Find(params string[] keywords)
    {
        for (int c = 0; c < Headers.Count; c++)
        {
            var h = Headers[c].ToLowerInvariant();
            if (keywords.Any(h.Contains)) return c;
        }
        return -1;
    }

    /// <summary>The column that plays a known role, or -1 (see <see cref="Core.Channels"/>).</summary>
    public int Role(string role) => Channels.Col(role);

    double IChannelRows.TimeOf(int row) => TimeS[row];
    public bool Has(string role) => RowCount > 0 && Channels.Has(role);
    public string DamWord => Channels.DamWord;

    /// <summary>The value of a role at a row in its fixed unit, or null.</summary>
    public double? Get(string role, int row) => Channels.Get(role, c => _cols[c][row]);
    public bool IsWideOpen(int row) => Channels.IsWideOpen(c => _cols[c][row]);

}

/// <summary>One wide-open-throttle acceleration run found in a log: a contiguous stretch of rising RPM at high throttle.</summary>
public sealed record Pull(int StartRow, int EndRow, double StartS, double EndS, double RpmStart, double RpmEnd)
{
    public double DurationS => EndS - StartS;
    public int Rows => EndRow - StartRow + 1;
}

/// <summary>
/// Finds the WOT pulls in a log — the part a virtual dyno and full-throttle checks care about. A pull is a run of
/// rows at full throttle (see <see cref="ChannelMap.IsWideOpen"/>) where RPM climbs across a wide span for long enough.
/// </summary>
public static class PullDetector
{
    public static IReadOnlyList<Pull> Find(LoggedData log, double minDurationS = 1.5, double minRpmSpan = 1500)
    {
        if (!log.Has("rpm") || !log.Channels.HasThrottle) return Array.Empty<Pull>();

        var pulls = new List<Pull>();
        int r = 0;
        while (r < log.RowCount)
        {
            while (r < log.RowCount && !(log.IsWideOpen(r) && log.Get("rpm", r) != null)) r++;
            if (r >= log.RowCount) break;
            int start = r, end = r;
            double peakRpm = log.Get("rpm", r)!.Value;
            // Extend while throttle stays open and RPM keeps making new highs (allow small dips).
            for (; r < log.RowCount && log.IsWideOpen(r); r++)
            {
                if (log.Get("rpm", r) is not double rpm) continue;
                if (rpm < peakRpm - 150) break; // RPM fell off (shift or lift) — the pull ends here
                if (rpm > peakRpm) peakRpm = rpm;
                end = r;
            }

            double rpmStart = log.Get("rpm", start)!.Value, rpmEnd = log.Get("rpm", end)!.Value;
            if (log.TimeS[end] - log.TimeS[start] >= minDurationS && rpmEnd - rpmStart >= minRpmSpan)
                pulls.Add(new Pull(start, end, log.TimeS[start], log.TimeS[end], rpmStart, rpmEnd));

            if (r <= start) r = start + 1;
        }
        return pulls;
    }
}
