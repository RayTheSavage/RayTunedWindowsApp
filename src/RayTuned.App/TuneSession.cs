using System.IO;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// The open tune and what its tables are being looked at against: the reference (stock, or another ROM) and the data
/// source (the live session, or a saved log). Every table tab and window shares one of these.
/// </summary>
public sealed class TuneSession
{
    public TuneDocument Doc { get; }
    public LogSession Live { get; }

    public TuneSession(TuneDocument doc, LogSession live) { Doc = doc; Live = live; }

    /// <summary>The ROM opened to compare against, or null for stock.</summary>
    public TuneDocument? Compare { get; private set; }
    public string RefName => Compare == null ? "Stock" : "Other ROM";
    public event Action? ReferenceChanged;
    public void SetCompare(TuneDocument? d) { Compare = d; ReferenceChanged?.Invoke(); }

    /// <summary>The reference values for a table, or null if the compared ROM has no matching table.</summary>
    public double[]? Reference(RomTable t)
    {
        if (Compare == null) return Doc.StockValues(t);
        return Compare.Table(t.Name) is { } o && o.Rows == t.Rows && o.Cols == t.Cols && o.Codec.Units == t.Codec.Units ? Compare.Values(o) : null;
    }

    /// <summary>A saved log to read the tables against, or null to use live data.</summary>
    public LoggedData? Log { get; private set; }
    public string? LogPath { get; private set; }
    /// <summary>Why the log may not belong to this ROM, or null.</summary>
    public string? LogWarning { get; private set; }
    public IChannelRows? Rows => Log ?? (IChannelRows?)Live.Buffer;
    public bool IsLive => Log == null;
    public event Action? DataChanged;

    public void UseLog(string? path)
    {
        LoggedData? log = path == null ? null : LoggedData.Load(path);
        if (log is { RowCount: 0 }) throw new InvalidDataException("That log has no samples in it.");
        Log = log;
        LogPath = path;
        LogWarning = null;
        if (path != null)
        {
            var meta = LogMeta.ForCsv(path);
            var cal = Doc.Status.CalId ?? Doc.Definition.RomId.XmlId;
            if (meta?.CalId is { Length: > 0 } c && !c.Equals(cal, StringComparison.Ordinal))
                LogWarning = $"This log was recorded on calibration {c}, but the open ROM is {cal}. Don't apply suggestions from it.";
        }
        DataChanged?.Invoke();
    }

    // Cells whose suggestion has been applied, per data source. The log was made on the old values, so applying its
    // suggestion to the same cell twice would double the correction. Undoing the change offers it again.
    private readonly Dictionary<(string Source, string Table), Dictionary<int, double>> _applied = new();
    private string Source => LogPath ?? "live";

    public void MarkApplied(string table, IEnumerable<(int Index, double Value)> cells)
    {
        if (!_applied.TryGetValue((Source, table), out var d)) _applied[(Source, table)] = d = new();
        foreach (var (i, v) in cells) d[i] = v;
    }

    public bool IsApplied(string table, int index, double current) =>
        _applied.TryGetValue((Source, table), out var d) && d.TryGetValue(index, out var v) && Math.Abs(v - current) < 1e-9;

    /// <summary>The tune was written to the ECU: live data from here on is on the new values.</summary>
    public void Flashed()
    {
        foreach (var k in _applied.Keys.Where(k => k.Source == "live").ToList()) _applied.Remove(k);
        ClearLive();
    }

    /// <summary>Forget the live samples collected so far.</summary>
    public void ClearLive() { Live.Buffer?.Clear(); DataChanged?.Invoke(); }
}

/// <summary>What can be laid over the cells from a log.</summary>
public sealed record OverlayChannel(string Label, string? Role, string Format, bool Worst = false)
{
    public static readonly OverlayChannel Off = new("Off", "off", "");
    public static readonly OverlayChannel[] All =
    {
        Off,
        new("AFR", "afrRatio", "0.0"), new("Lambda", "afr", "0.000"), new("Boost (psi)", "boost", "0.0"), new("Ignition timing (°)", "timing", "0.0"),
        new("Feedback knock, worst (°)", "fbkc", "0.0", true), new("Fine knock, worst (°)", "flkc", "0.0", true), new("DAM, lowest", "dam", "0.00", true),
        new("Fuel trims, total (%)", "trims", "+0.0;-0.0;0.0"), new("Airflow (g/s)", "maf", "0.0"), new("Load (g/rev)", "load", "0.00"), new("Wastegate duty (%)", "wgdc", "0"),
        new("Rail pressure (psi)", "rail", "0"), new("Intake cam (°)", "inCam", "0.0"), new("Intake cam target (°)", "inCamTarget", "0.0"), new("Exhaust cam (°)", "exCam", "0.0"), new("Exhaust cam target (°)", "exCamTarget", "0.0"),
        new("Intake air (°F)", "iat", "0"), new("Sample count", null, "0"),
    };

    /// <summary>The channel that tells you most about a table.</summary>
    public static OverlayChannel For(RomTable t)
    {
        OverlayChannel R(string? role) => All.First(o => o.Role == role);
        var n = t.Name.ToLowerInvariant();
        var u = t.Codec.Units.ToLowerInvariant();
        if (AutoTune.IsMafScaling(t)) return R("trims");
        if (n.Contains("cam target") || n.Contains("cam advance angle") || n.Contains("cam retard angle")) return R(n.StartsWith("exhaust") ? "exCam" : "inCam");
        if (n.Contains("rail pressure") && n.Contains("target")) return R("rail");
        if (n.Contains("ignition") || n.Contains("timing") || n.Contains("knock")) return R("fbkc");
        if (u.Contains("lambda") || u.Contains("λ")) return R("afr");
        if (u.Contains("afr") || n.Contains("fueling")) return R("afrRatio");
        if (n.Contains("boost") || n.Contains("wastegate")) return R("boost");
        return R(null);
    }

    public Func<IChannelRows, int, double?> Reader => Role switch
    {
        null or "off" => (_, _) => null,
        "trims" => (d, r) => d.Get("stft", r) is double s ? s + (d.Get("ltft", r) ?? 0) : null,
        _ => (d, r) => d.Get(Role, r),
    };

    public string Text(double v) => v.ToString(Format, System.Globalization.CultureInfo.InvariantCulture);
    public override string ToString() => Label;
}
