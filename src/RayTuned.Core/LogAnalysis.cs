using System.Globalization;
using System.IO;

namespace RayTuned.Core;

/// <summary>
/// A saved RayTuned log loaded back for analysis: the "Time (msec)" column plus one column per logged
/// parameter, with header "Name (Unit)". Reads the same CSV <see cref="DataLogger"/> writes (and anything
/// in that RomRaider-style format). Missing cells are <see cref="double.NaN"/>. Columns are found by role
/// (rpm, throttle, afr…) so analysis works whether a value came from OBD-II, SSM or SUBUDS.
/// </summary>
public sealed class LoggedData
{
    public IReadOnlyList<string> Headers { get; }
    /// <summary>Time of each row in seconds from the first sample.</summary>
    public double[] TimeS { get; }
    public int RowCount => TimeS.Length;
    public int ColCount => Headers.Count;

    private readonly double[][] _cols;  // _cols[col][row]

    private LoggedData(IReadOnlyList<string> headers, double[] timeS, double[][] cols)
    {
        Headers = headers; TimeS = timeS; _cols = cols;
    }

    public static LoggedData Load(string csvPath) => Parse(File.ReadAllLines(csvPath));

    public static LoggedData Parse(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) throw new InvalidDataException("The log is empty.");
        var headers = SplitCsv(lines[0]);
        int n = headers.Count;
        var cols = new List<double[]>();
        var rows = new List<double[]>();
        for (int i = 1; i < lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var parts = SplitCsv(lines[i]);
            var row = new double[n];
            for (int c = 0; c < n; c++)
                row[c] = c < parts.Count && double.TryParse(parts[c], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                    ? v : double.NaN;
            rows.Add(row);
        }

        var colArrays = new double[n][];
        for (int c = 0; c < n; c++)
        {
            colArrays[c] = new double[rows.Count];
            for (int r = 0; r < rows.Count; r++) colArrays[c][r] = rows[r][c];
        }

        // Column 0 is time, in milliseconds. Re-base to seconds from the first sample.
        var timeS = new double[rows.Count];
        double t0 = rows.Count > 0 ? rows[0][0] : 0;
        for (int r = 0; r < rows.Count; r++) timeS[r] = (colArrays[0][r] - t0) / 1000.0;

        return new LoggedData(headers, timeS, colArrays);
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

    /// <summary>The column that plays a known role, or -1. Roles mirror the logged-parameter names.</summary>
    public int Role(string role) => role switch
    {
        "rpm" => Find("engine speed", "rpm"),
        "throttle" => Find("throttle position", "throttle pos", "throttle ("),
        "pedal" => Find("accelerator pedal", "pedal"),
        "maf" => Find("mass airflow", "mass air", "maf ("),
        "mafv" => Find("maf sensor voltage", "maf voltage", "maf v"),
        "map" => Find("manifold absolute", "manifold "),
        "boost" => Find("boost ("),
        "speed" => Find("vehicle speed", "road speed"),
        // Prefer a dedicated wideband column wherever it sits in the log — if a tuner wired an external wideband,
        // that's the reference AFR, not the ECU's narrowband-trimmed sensor. Otherwise fall back to the ECU sensor.
        "afr" => Find("wideband", "lambda (wide") is var w && w >= 0 ? w
                 : Find("air/fuel ratio", "air/fuel", "afr", "a/f sensor", "a/f sensor lambda"),
        "cmdAfr" => Find("commanded afr", "commanded air", "target afr", "commanded lambda", "closed loop lambda", "target lambda"),
        "stft" => Find("short term fuel", "short trim", "stft"),
        "ltft" => Find("long term fuel", "long trim", "ltft"),
        "dam" => Find("knock learning", "dam", "advance multiplier"),
        "fbkc" => Find("feedback knock", "knock correction", "fbkc"),
        "flkc" => Find("fine knock", "knock learning (f", "flkc"),
        "timing" => Find("ignition timing", "ignition total", "timing ("),
        "coolant" => Find("coolant"),
        "iat" => Find("intake air temp", "iat"),
        "load" => Find("engine load (g/rev", "g/rev", "calculated load", "engine load"),
        "injpw" => Find("injector", "pulse width"),
        _ => -1,
    };

    private static List<string> SplitCsv(string line)
    {
        var result = new List<string>();
        var field = new System.Text.StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else field.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { result.Add(field.ToString()); field.Clear(); }
            else field.Append(ch);
        }
        result.Add(field.ToString());
        return result;
    }
}

/// <summary>One wide-open-throttle acceleration run found in a log: a contiguous stretch of rising RPM at high throttle.</summary>
public sealed record Pull(int StartRow, int EndRow, double StartS, double EndS, double RpmStart, double RpmEnd)
{
    public double DurationS => EndS - StartS;
    public int Rows => EndRow - StartRow + 1;
}

/// <summary>
/// Finds the WOT pulls in a log — the part a virtual dyno and MAF/fuel tuning care about. A pull is a run of
/// rows where throttle (or pedal) is near the floor and RPM climbs across a wide span for long enough.
/// </summary>
public static class PullDetector
{
    public static IReadOnlyList<Pull> Find(LoggedData log,
        double throttleMin = 80, double minDurationS = 1.5, double minRpmSpan = 1500)
    {
        int rpmCol = log.Role("rpm");
        int thrCol = log.Role("throttle");
        if (thrCol < 0) thrCol = log.Role("pedal");
        if (rpmCol < 0 || thrCol < 0) return Array.Empty<Pull>();

        var pulls = new List<Pull>();
        int r = 0;
        while (r < log.RowCount)
        {
            // Skip until throttle is open.
            while (r < log.RowCount && !(log.At(r, thrCol) >= throttleMin)) r++;
            if (r >= log.RowCount) break;
            int start = r;
            double peakRpm = log.At(r, rpmCol);
            int end = r;
            // Extend while throttle stays open and RPM keeps making new highs (allow small dips).
            while (r < log.RowCount && log.At(r, thrCol) >= throttleMin)
            {
                double rpm = log.At(r, rpmCol);
                if (!double.IsNaN(rpm))
                {
                    if (rpm >= peakRpm - 150) { if (rpm > peakRpm) peakRpm = rpm; end = r; }
                    else break; // RPM fell off (shift or lift) — the pull ends here
                }
                r++;
            }

            double rpmStart = log.At(start, rpmCol), rpmEnd = log.At(end, rpmCol);
            double dur = log.TimeS[end] - log.TimeS[start];
            if (dur >= minDurationS && (rpmEnd - rpmStart) >= minRpmSpan)
                pulls.Add(new Pull(start, end, log.TimeS[start], log.TimeS[end], rpmStart, rpmEnd));

            if (r <= start) r = start + 1;
        }
        return pulls;
    }
}
