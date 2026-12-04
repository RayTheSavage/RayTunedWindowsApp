using System.Globalization;
using System.IO;
using System.Text;

namespace RayTuned.Core;

/// <summary>
/// Writes a logging session to disk as two files:
///   raytuned_&lt;stamp&gt;.csv        "Time (msec),Engine Speed (rpm),Boost (psi),…" — one row per sample,
///                                  the same style as RomRaider logs, so Datazap, MegaLogViewer, Virtual
///                                  Dyno and Excel all open it.
///   raytuned_&lt;stamp&gt;.meta.json  VIN, ROM ID, app version and what every column is and where it came
///                                  from. The log viewer uses this to match a log to the right ROM.
/// </summary>
public sealed class DataLogger
{
    private readonly string _dir;

    public DataLogger(string dir) => _dir = dir;

    /// <summary>Default place logs are kept: %AppData%\RayTuned\logs.</summary>
    public static string DefaultDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RayTuned", "logs");

    public LogWriter Start(IReadOnlyList<LogParam> columns, EcuInfo? info, string appVersion)
    {
        Directory.CreateDirectory(_dir);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var csv = Path.Combine(_dir, $"raytuned_{stamp}.csv");
        return new LogWriter(csv, MetaFor(csv), columns, info, appVersion);
    }

    public List<string> List() =>
        Directory.Exists(_dir)
            ? Directory.GetFiles(_dir, "*.csv").OrderByDescending(File.GetLastWriteTimeUtc).ToList()
            : new List<string>();

    public static string MetaFor(string csv) =>
        Path.Combine(Path.GetDirectoryName(csv)!, Path.GetFileNameWithoutExtension(csv) + ".meta.json");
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
            if (Samples % 50 == 0) _out.Flush();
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
        json.Append($"    \"vin\": {Q(_info?.Vin)},\n");
        json.Append($"    \"romId\": {Q(_info?.RomId)},\n");
        json.Append($"    \"calId\": {Q(_info?.CalId)}\n");
        json.Append("  },\n");
        json.Append($"  \"interface\": {Q(_info?.TransportName)},\n");
        json.Append("  \"timeColumn\": \"Time (msec)\",\n");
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
