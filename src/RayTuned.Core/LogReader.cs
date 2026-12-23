using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace RayTuned.Core;

/// <summary>Where a log came from, as far as the file says.</summary>
/// <param name="Tool">"COBB Accessport", or "" when nothing says.</param>
/// <param name="Car">The car the Accessport says it's installed on.</param>
/// <param name="Map">The map on the car.</param>
public sealed record LogSource(string Tool = "", string Car = "", string Map = "")
{
    public override string ToString() => string.Join("   ", new[] { Tool, Car, Map.Length > 0 ? "map " + Map : "" }.Where(s => s.Length > 0));
}

/// <summary>
/// Turns a log file from RayTuned, RomRaider, a COBB Accessport, EcuTek or anything else that writes a table of text into plain
/// columns. Other tools put lines above the header, units on a line of their own, time as a clock, a semicolon between columns or a
/// comma for the decimal point, so it looks for the header and works the rest out from the numbers under it.
/// </summary>
public static partial class LogReader
{
    public sealed record Table(IReadOnlyList<string> Headers, double[] TimeS, double[][] Columns, LogSource Source);

    /// <summary>The most a compressed log may unpack to: hours of driving. A bad file could otherwise fill the memory.</summary>
    public const int MaxUnpacked = 100_000_000;

    /// <summary>
    /// Unpacks a gzip file, which is how newer Accessports keep their logs (.csv.gz). Anything else comes back as it was. It goes by
    /// the first bytes, not the name, because a compressed log is sometimes saved as plain .csv.
    /// </summary>
    /// <param name="cutShort">The file ends too early, so this is only the first part of the log.</param>
    public static byte[] Unpack(byte[] file, out bool cutShort, int max = MaxUnpacked)
    {
        cutShort = false;
        if (file.Length < 2 || file[0] != 0x1F || file[1] != 0x8B) return file;

        // GZipStream doesn't say when a file stops too early. So a known ending goes on after it, as a second gzip part: if that
        // comes out at the end, everything before it was whole.
        var end = "end of the log"u8.ToArray();
        using var packed = new MemoryStream();
        packed.Write(file);
        using (var z = new GZipStream(packed, CompressionLevel.Fastest, true)) z.Write(end);
        if (Inflate(packed.ToArray(), max + end.Length) is { } all && all.AsSpan().EndsWith(end)) return all[..^end.Length];

        cutShort = true;
        return Inflate(file, max) is { Length: > 0 } part ? part : throw new InvalidDataException("This compressed log is damaged. Try copying it again.");
    }

    /// <summary>Null if the file is damaged.</summary>
    private static byte[]? Inflate(byte[] file, int max)
    {
        using var to = new MemoryStream();
        try
        {
            using var z = new GZipStream(new MemoryStream(file), CompressionMode.Decompress);
            var part = new byte[81920];
            for (int n; to.Length <= max && (n = z.Read(part, 0, part.Length)) > 0;) to.Write(part, 0, n);
        }
        catch (InvalidDataException) { return null; }
        return to.Length <= max ? to.ToArray() : throw new InvalidDataException("That file is too big to be a log.");
    }

    /// <summary>File bytes to lines. An Accessport writes its degree signs in Latin-1, most others in UTF-8.</summary>
    public static List<string> Lines(byte[] file)
    {
        string text;
        if (file.Length >= 2 && ((file[0] == 0xFF && file[1] == 0xFE) || (file[0] == 0xFE && file[1] == 0xFF))) text = (file[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(file, 2, file.Length - 2);
        else
            try { text = new UTF8Encoding(false, true).GetString(file); }
            catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(file); }
        return text.TrimStart('\uFEFF').Split('\n').Select(l => l.TrimEnd('\r')).ToList();
    }

    public static Table Read(IReadOnlyList<string> lines)
    {
        if (lines.All(string.IsNullOrWhiteSpace)) throw new InvalidDataException("The log is empty.");
        if (FindHeader(lines) is not { } at) throw new InvalidDataException("RayTuned couldn't find a line of column names with numbers under it. Is this a log?");
        var (row, sep) = at;
        var headers = Split(lines[row], sep).Select(CleanHeader).ToList();
        int first = row + 1;
        // Some tools put the units on their own line.
        while (first < lines.Count && string.IsNullOrWhiteSpace(lines[first])) first++;
        if (first < lines.Count && Split(lines[first], sep) is var units && Numbers(units) == 0 && units.Count(u => u.Trim().Length > 0) > 0)
        {
            for (int i = 0; i < headers.Count && i < units.Count; i++)
                if (units[i].Trim().Trim('[', ']', '(', ')') is { Length: > 0 } u && !headers[i].EndsWith(')')) headers[i] += $" ({u})";
            first++;
        }

        // The Accessport's last column is only a label: its version, the car, and the map.
        var source = new LogSource();
        int info = headers.FindIndex(h => h.StartsWith("AP Info", StringComparison.OrdinalIgnoreCase));
        if (info >= 0)
        {
            var parts = Bracketed().Matches(headers[info]).Select(m => m.Groups[1].Value.Trim()).ToList();
            source = new("COBB Accessport",
                Regex.Replace(parts.Skip(1).FirstOrDefault(p => !p.Contains(':')) ?? "", @"\s*COBB Custom Features.*$", ""),
                (parts.FirstOrDefault(p => p.StartsWith("Reflash:", StringComparison.OrdinalIgnoreCase)) is { } m2 ? m2[8..] : "").Trim());
        }
        var use = Enumerable.Range(0, headers.Count).Where(i => i != info && headers[i].Length > 0).ToList();

        bool comma = sep != ',' && DecimalComma(lines, first, sep);
        var cells = new List<string[]>();
        for (int i = first; i < lines.Count; i++)
            if (!string.IsNullOrWhiteSpace(lines[i])) cells.Add(Split(lines[i], sep).ToArray());

        int time = TimeColumn(headers, use, cells);
        if (time < 0) throw new InvalidDataException("This log has no time column.");
        var (clock, scale) = TimeFormat(headers[time], cells, time, comma);
        var order = use.Where(i => i != time).Prepend(time).ToList();

        var rows = new List<double[]>();
        double dayStart = 0, last = double.NaN;
        foreach (var c in cells)
        {
            double t = Time(c.Length > time ? c[time] : "", clock, comma);
            if (double.IsNaN(t)) continue;                       // a half-written last line, a repeated header, or a note
            if (clock && !double.IsNaN(last) && t + dayStart < last - 43200) dayStart += 86400;   // past midnight
            t += dayStart;
            last = t;
            var v = new double[order.Count];
            v[0] = t;
            for (int k = 1; k < order.Count; k++) v[k] = order[k] < c.Length ? Number(c[order[k]], comma) : double.NaN;
            rows.Add(v);
        }

        var cols = new double[order.Count][];
        for (int k = 0; k < cols.Length; k++) { cols[k] = new double[rows.Count]; for (int r = 0; r < rows.Count; r++) cols[k][r] = rows[r][k]; }
        double t0 = rows.Count > 0 ? rows[0][0] : 0;
        return new(order.Select(i => headers[i]).ToList(), cols[0].Select(t => (t - t0) / scale).ToArray(), cols, source);
    }

    [GeneratedRegex(@"\[([^\]]*)\]")] private static partial Regex Bracketed();

    /// <summary>The header is the first line of names whose next lines hold numbers in as many columns. Lines above it are notes.</summary>
    private static (int Row, char Sep)? FindHeader(IReadOnlyList<string> lines)
    {
        for (int i = 0; i < Math.Min(lines.Count, 80); i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            foreach (var sep in new[] { ',', ';', '\t' })
            {
                var h = Split(lines[i], sep);
                if (h.Count < 2 || Numbers(h) > h.Count / 4) continue;
                // Numbers have to follow within two lines (a line of units may be between). A log that ends at its header has none yet.
                bool any = false;
                for (int k = i + 1, seen = 0; k < lines.Count && seen < 2; k++)
                {
                    if (string.IsNullOrWhiteSpace(lines[k])) continue;
                    seen++;
                    any = true;
                    var d = Split(lines[k], sep);
                    if (Math.Abs(d.Count - h.Count) <= 1 && Numbers(d) >= 1 && d.Count(x => x.Trim().Length > 0) >= 1 && LooksLikeTime(d, h)) return (i, sep);
                }
                if (!any && h.Any(x => x.Contains("time", StringComparison.OrdinalIgnoreCase))) return (i, sep);
            }
        }
        return null;
    }

    /// <summary>A data line has a number or a clock under the time column, or numbers all along if no column is called time.</summary>
    private static bool LooksLikeTime(List<string> data, List<string> headers)
    {
        int t = headers.FindIndex(h => h.Contains("time", StringComparison.OrdinalIgnoreCase));
        return t >= 0 && t < data.Count ? !double.IsNaN(Number(data[t], data[t].Contains(',') && !data[t].Contains('.'))) || !double.IsNaN(Time(data[t], true, false)) : Numbers(data) >= data.Count * 0.6;
    }

    private static int Numbers(List<string> f) => f.Count(x => !double.IsNaN(Number(x, x.Contains(',') && !x.Contains('.'))));

    private static string CleanHeader(string h)
    {
        h = h.Trim().Trim('"').Trim();
        if (h.StartsWith("AP Info", StringComparison.OrdinalIgnoreCase)) return h;
        if (h.EndsWith(']') && h.LastIndexOf('[') is > 0 and var b) h = $"{h[..b].TrimEnd()} ({h[(b + 1)..^1].Trim()})";
        return h;
    }

    /// <summary>"12,5" with something other than a comma between columns.</summary>
    private static bool DecimalComma(IReadOnlyList<string> lines, int first, char sep)
    {
        int commas = 0, points = 0;
        foreach (var l in lines.Skip(first).Take(50))
            foreach (var f in Split(l, sep))
                if (Regex.IsMatch(f.Trim(), @"^-?\d+,\d+$")) commas++;
                else if (Regex.IsMatch(f.Trim(), @"^-?\d+\.\d+$")) points++;
        return commas > points;
    }

    private static double Number(string s, bool comma)
    {
        s = s.Trim().Trim('"');
        if (comma) s = s.Replace(',', '.');
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return double.IsFinite(v) ? v : double.NaN;
        return s.ToLowerInvariant() switch { "on" or "true" or "yes" => 1, "off" or "false" or "no" => 0, _ => double.NaN };
    }

    private static int TimeColumn(List<string> headers, List<int> use, List<string[]> cells)
    {
        bool Named(int i, params string[] names) => names.Any(n => headers[i].Equals(n, StringComparison.OrdinalIgnoreCase) || headers[i].StartsWith(n + " (", StringComparison.OrdinalIgnoreCase));
        foreach (int i in use) if (Named(i, "Time", "Log Time", "Elapsed Time", "Timestamp", "Time Stamp", "Time Elapsed", "Elapsed", "Log Entry Seconds", "Offset")) return i;
        foreach (int i in use) if (headers[i].StartsWith("time", StringComparison.OrdinalIgnoreCase)) return i;
        // Not named: the first column, if it only ever goes up.
        if (use.Count == 0) return -1;
        double last = double.NegativeInfinity;
        int n = 0;
        foreach (var c in cells.Take(200)) { double v = c.Length > use[0] ? Number(c[use[0]], false) : double.NaN; if (double.IsNaN(v)) continue; if (v < last) return -1; last = v; n++; }
        return n > 1 || cells.Count == 0 ? use[0] : -1;
    }

    /// <summary>Whether time is a clock, and how many of its units make a second.</summary>
    private static (bool Clock, double PerSecond) TimeFormat(string header, List<string[]> cells, int col, bool comma)
    {
        var sample = cells.Take(400).Where(c => c.Length > col).Select(c => c[col]).ToList();
        if (sample.Count(s => !double.IsNaN(Number(s, comma))) < Math.Max(1, sample.Count / 2) && sample.Any(s => !double.IsNaN(Time(s, true, false)))) return (true, 1);
        var h = header.ToLowerInvariant();
        if (h.Contains("msec") || h.Contains("milli") || h.Contains("(ms)")) return (false, 1000);
        if (h.Contains("sec") || h.EndsWith("(s)")) return (false, 1);
        // Nothing says: no logger takes a sample every 3 seconds, and none is faster than every 3 milliseconds.
        var t = sample.Select(s => Number(s, comma)).Where(double.IsFinite).ToList();
        var steps = t.Zip(t.Skip(1), (a, b) => b - a).Where(d => d > 0).OrderBy(d => d).ToList();
        return (false, steps.Count == 0 || steps[steps.Count / 2] >= 3 ? 1000 : 1);
    }

    private static double Time(string s, bool clock, bool comma)
    {
        if (!clock) return Number(s, comma) is var v && s.Trim().Length > 0 && (char.IsDigit(s.Trim().Trim('"')[0]) || s.Trim().Trim('"')[0] is '-' or '.' or '+') ? v : double.NaN;
        s = s.Trim().Trim('"');
        // h:mm:ss.fff or m:ss.fff, alone or after a date.
        var m = Regex.Match(s, @"(?:(\d+):)?(\d{1,2}):(\d{1,2}(?:[.,:]\d+)?)\s*(am|pm)?$", RegexOptions.IgnoreCase);
        if (!m.Success) return double.NaN;
        double h = m.Groups[1].Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        if (m.Groups[4].Success) h = h % 12 + (m.Groups[4].Value.Equals("pm", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        return h * 3600 + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60 + double.Parse(m.Groups[3].Value.Replace(',', '.').Replace(':', '.'), CultureInfo.InvariantCulture);
    }

    public static List<string> Split(string line, char sep)
    {
        var result = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (quoted)
            {
                if (ch != '"') field.Append(ch);
                else if (i + 1 < line.Length && line[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = false;
            }
            else if (ch == '"') quoted = true;
            else if (ch == sep) { result.Add(field.ToString()); field.Clear(); }
            else field.Append(ch);
        }
        result.Add(field.ToString());
        return result;
    }
}
