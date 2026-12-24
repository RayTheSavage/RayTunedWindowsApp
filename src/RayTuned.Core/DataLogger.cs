using System.Globalization;
using System.IO;
using System.Text;

namespace RayTuned.Core;

/// <summary>
/// Writes a logging session to disk as two files:
///   raytuned_&lt;stamp&gt;.csv        "Time (msec),Engine Speed (rpm),Boost (psi),…" — one row per sample,
///                                  the same style as RomRaider logs, so Datazap, MegaLogViewer, Virtual
///                                  Dyno and Excel all open it.
///   raytuned_&lt;stamp&gt;.meta.json  the end of the VIN, ROM ID, app version and what every column is and where it came
///                                  from. The log viewer uses this to match a log to the right ROM.
/// </summary>
public sealed class DataLogger
{
    private readonly string _dir;

    public DataLogger(string dir) => _dir = dir;

    /// <summary>Default place logs are kept: the <c>logs</c> subfolder of the RayTuned data folder.</summary>
    public static string DefaultDir => AppPaths.Logs;

    public LogWriter Start(IReadOnlyList<LogParam> columns, EcuInfo? info, string appVersion)
    {
        Directory.CreateDirectory(_dir);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        // Two recordings started within the same second must not share (and overwrite) a file.
        var csv = Path.Combine(_dir, $"raytuned_{stamp}.csv");
        for (int i = 2; File.Exists(csv); i++) csv = Path.Combine(_dir, $"raytuned_{stamp}_{i}.csv");
        return new LogWriter(csv, MetaFor(csv), columns, info, appVersion);
    }

    public List<string> List() =>
        Directory.Exists(_dir)
            ? Directory.GetFiles(_dir, "*.csv").Concat(Directory.GetFiles(_dir, "*.csv.gz")).OrderByDescending(File.GetLastWriteTimeUtc).ToList()
            : new List<string>();

    public static string MetaFor(string csv) =>
        Path.Combine(Path.GetDirectoryName(csv)!, NameOf(csv) + ".meta.json");

    /// <summary>A log's name without its folder or ending, whether that's .csv or .csv.gz.</summary>
    public static string NameOf(string? path) => Path.GetFileNameWithoutExtension(WithoutGz(path ?? ""));

    /// <summary>Whether a file's name says it's a log.</summary>
    public static bool LooksLikeLog(string path) =>
        path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).ToLowerInvariant() is ".csv" or ".txt" or ".log";

    private static string WithoutGz(string path) => path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? path[..^3] : path;
}

/// <summary>A single open logging session. Thread-safe; close it to flush and finish the metadata.</summary>
public sealed class LogWriter : IDisposable
{
    public string CsvPath { get; }
    private readonly string _metaPath;
    private readonly IReadOnlyList<LogParam> _columns;
    private readonly EcuInfo? _info;
    private readonly string _appVersion;

    private readonly StreamWriter _out;
    private readonly DateTime _startedAt = DateTime.UtcNow;
    private readonly object _lock = new();
    private bool _closed;

    public int Samples { get; private set; }
    /// <summary>True if the recording ended with no samples, so its empty files were removed again.</summary>
    public bool Discarded { get; private set; }

    internal LogWriter(string csvPath, string metaPath, IReadOnlyList<LogParam> columns, EcuInfo? info, string appVersion)
    {
        CsvPath = csvPath;
        _metaPath = metaPath;
        _columns = columns;
        _info = info;
        _appVersion = appVersion;

        _out = new StreamWriter(csvPath, append: false, Encoding.ASCII);
        _out.Write("Time (msec)");
        foreach (var c in columns) { _out.Write(','); _out.Write(CsvEscape(c.ColumnHeader)); }
        _out.Write('\n');
        _out.Flush();
        WriteMeta(endedAt: null);
    }

    public void Write(LogSample sample)
    {
        lock (_lock)
        {
            if (_closed) return;
            var sb = new StringBuilder();
            sb.Append(((long)sample.TimeMs).ToString(CultureInfo.InvariantCulture));
            foreach (var c in _columns)
            {
                sb.Append(',');
                if (sample.Values.TryGetValue(c.Id, out var v)) sb.Append(c.Format(v));
            }
            sb.Append('\n');
            _out.Write(sb.ToString());
            Samples++;
            if (double.IsNaN(_firstMs)) _firstMs = (long)sample.TimeMs;
            _lastMs = (long)sample.TimeMs;
            if (Samples % 50 == 0) _out.Flush();
        }
    }

    private readonly List<LogMarker> _markers = new();
    private double _firstMs = double.NaN, _lastMs;
    public int Markers { get { lock (_lock) return _markers.Count; } }

    /// <summary>Marks the newest sample. Kept beside the log, so the CSV stays readable everywhere. False if nothing is logged yet.</summary>
    public bool Mark(string text, bool alarm = false)
    {
        lock (_lock)
        {
            if (_closed || Samples == 0) return false;
            _markers.Add(new((_lastMs - _firstMs) / 1000, text, alarm));
            try { WriteMeta(endedAt: null); } catch (IOException) { /* written again when the log is closed */ }
            return true;
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            if (_closed) return;
            _closed = true;
            _out.Flush();
            _out.Dispose();
            if (Samples == 0)
            {
                // Nothing was ever logged: don't leave a header-only file that looks like a real log.
                Discarded = true;
                try { File.Delete(CsvPath); File.Delete(_metaPath); } catch { /* harmless if it stays */ }
                return;
            }
            WriteMeta(endedAt: DateTime.UtcNow);
        }
    }

    public void Dispose() => Close();

    private void WriteMeta(DateTime? endedAt)
    {
        long? durationMs = endedAt is DateTime e ? (long)(e - _startedAt).TotalMilliseconds : null;
        double? rate = durationMs is > 0 ? Samples * 1000.0 / durationMs.Value : null;

        var cols = string.Join(",\n", _columns.Select(p =>
            $"    {{\"id\": {Q(p.Id)}, \"name\": {Q(p.Name)}, \"unit\": {Q(p.Unit)}, " +
            $"\"header\": {Q(p.ColumnHeader)}, \"decimals\": {p.Decimals}, \"source\": {Q(p.SourceLabel())}}}"));

        var json = new StringBuilder();
        json.Append("{\n");
        json.Append("  \"format\": \"raytuned-log\",\n");
        json.Append("  \"formatVersion\": 1,\n");
        json.Append($"  \"app\": {Q("RayTuned " + _appVersion)},\n");
        json.Append($"  \"csvFile\": {Q(Path.GetFileName(CsvPath))},\n");
        json.Append($"  \"startedAt\": {Q(_startedAt.ToString("o", CultureInfo.InvariantCulture))},\n");
        json.Append($"  \"endedAt\": {(endedAt is DateTime ee ? Q(ee.ToString("o", CultureInfo.InvariantCulture)) : "null")},\n");
        json.Append($"  \"samples\": {Samples},\n");
        json.Append($"  \"durationMs\": {(durationMs?.ToString(CultureInfo.InvariantCulture) ?? "null")},\n");
        json.Append($"  \"avgSampleRateHz\": {(rate is double r ? r.ToString("F2", CultureInfo.InvariantCulture) : "null")},\n");
        json.Append("  \"vehicle\": {\n");
        json.Append($"    \"model\": {Q(_info?.Vehicle.Name)},\n");
        json.Append($"    \"platform\": {Q(_info?.Vehicle.Platform.ToString())},\n");
        json.Append($"    \"vinEnd\": {Q(LogMeta.EndOf(_info?.Vin))},\n");   // enough to tell two cars apart; the whole number is never kept
        json.Append($"    \"romId\": {Q(_info?.RomId)},\n");
        json.Append($"    \"calId\": {Q(_info?.CalId)}\n");
        json.Append("  },\n");
        json.Append($"  \"interface\": {Q(_info?.TransportName)},\n");
        json.Append("  \"timeColumn\": \"Time (msec)\",\n");
        if (_markers.Count > 0)
            json.Append("  \"markers\": [\n").Append(string.Join(",\n", _markers.Select(m => $"    {{\"t\": {m.TimeS.ToString("0.###", CultureInfo.InvariantCulture)}, \"text\": {Q(m.Text)}, \"alarm\": {(m.Alarm ? "true" : "false")}}}"))).Append("\n  ],\n");
        json.Append("  \"columns\": [\n");
        json.Append(cols);
        json.Append("\n  ]\n}\n");

        File.WriteAllText(_metaPath, json.ToString(), new UTF8Encoding(false));
    }

    private static string Q(string? s)
    {
        if (s == null) return "null";
        var sb = new StringBuilder("\"");
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                default:
                    if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    private static string CsvEscape(string s) =>
        s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
}
