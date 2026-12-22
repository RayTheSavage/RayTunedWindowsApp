using System.Globalization;
using System.Text;

namespace RayTuned.Core;

/// <summary>
/// One air/fuel reading from a wideband source — either the ECU's own sensor (logged over SUBUDS/OBD) or an
/// external controller on a serial port. <see cref="Lambda"/> is the primary quantity (1.0 = stoichiometric);
/// <see cref="Afr"/> is lambda × the fuel's stoichiometric ratio so the fuel tuner can work in AFR when a user
/// prefers it. <see cref="Valid"/> is false while a controller reports an error (warm-up, no sensor, lean/rich
/// past range), so a bad reading never pulls a map.
/// </summary>
public readonly record struct WidebandReading(double Lambda, double Afr, bool Valid, string? Status)
{
    /// <summary>Gasoline stoichiometric AFR. Tuners running E85 etc. can override the ratio.</summary>
    public const double Gasoline = 14.7;

    public static WidebandReading FromLambda(double lambda, double stoich = Gasoline, string? status = null)
        => new(lambda, lambda * stoich, Plausible(lambda, lambda * stoich), status);

    public static WidebandReading FromAfr(double afr, double stoich = Gasoline, string? status = null)
        => new(stoich > 0 ? afr / stoich : double.NaN, afr, Plausible(stoich > 0 ? afr / stoich : double.NaN, afr), status);

    /// <summary>A reading is usable only if lambda and AFR are finite and inside a sane combustion range.</summary>
    private static bool Plausible(double lambda, double afr)
        => double.IsFinite(lambda) && double.IsFinite(afr) && lambda is >= 0.4 and <= 2.0;

    public static readonly WidebandReading None = new(double.NaN, double.NaN, false, "no data");
}

/// <summary>
/// Holds a wideband's newest reading for as long as it's still true. A controller that is unplugged, warming up or
/// reporting an error stops sending good readings, and the last good one must not go on being logged as if it were live.
/// </summary>
public sealed class WidebandLatch
{
    /// <summary>The slowest controllers send about ten readings a second.</summary>
    public const long MaxAgeMs = 1000;

    private readonly object _lock = new();
    private WidebandReading _last = WidebandReading.None;
    private long _at;

    public void Set(WidebandReading r, long nowMs) { if (r.Valid) lock (_lock) { _last = r; _at = nowMs; } }
    public void Clear() { lock (_lock) _last = WidebandReading.None; }

    /// <summary>The newest reading, or <see cref="WidebandReading.None"/> if it's older than <see cref="MaxAgeMs"/>.</summary>
    public WidebandReading At(long nowMs) { lock (_lock) return nowMs - _at <= MaxAgeMs ? _last : WidebandReading.None; }
}

/// <summary>
/// Turns a raw serial byte stream from a wideband controller into <see cref="WidebandReading"/>s. Implementations
/// are stateful: they buffer partial data between <see cref="Feed"/> calls and emit a reading only once a whole
/// frame or line has arrived. Lives in Core (no serial I/O) so the decode is unit-testable; the App owns the
/// actual <c>SerialPort</c> and hands the bytes here.
/// </summary>
public interface IWidebandParser
{
    string Name { get; }
    /// <summary>The controller's usual serial baud, offered as the default in the UI.</summary>
    int DefaultBaud { get; }
    /// <summary>Feed newly-read bytes; returns the readings that completed, in order (often zero or one).</summary>
    IReadOnlyList<WidebandReading> Feed(ReadOnlySpan<byte> data);
    /// <summary>Drop any buffered partial frame (e.g. after reopening the port).</summary>
    void Reset();
}

/// <summary>
/// A line-oriented ASCII wideband decoder: one reading per line, the value being a number somewhere on the line.
/// Covers the plain "serial out" modes common to AEM, 14Point7 and Zeitronix gauges, where each line is a lambda
/// or AFR value (optionally among other comma/space separated fields). The exact line layout varies by controller
/// and firmware, so a controller is a <see cref="WidebandControllers.Preset"/> over this parser — confirm the
/// field against the real unit before trusting it on a dyno.
/// </summary>
public sealed class AsciiWidebandParser : IWidebandParser
{
    private readonly StringBuilder _buf = new();
    private readonly bool _valueIsLambda;
    private readonly double _stoich;
    private readonly int _fieldIndex;

    public string Name { get; }
    public int DefaultBaud { get; }

    /// <param name="valueIsLambda">True if each line carries lambda; false if it carries AFR.</param>
    /// <param name="fieldIndex">Which numeric token on the line to read (0-based); -1 = the first number found.</param>
    public AsciiWidebandParser(string name, int baud, bool valueIsLambda, double stoich = WidebandReading.Gasoline, int fieldIndex = -1)
    {
        Name = name; DefaultBaud = baud; _valueIsLambda = valueIsLambda;
        _stoich = stoich > 0 ? stoich : WidebandReading.Gasoline;
        _fieldIndex = fieldIndex;
    }

    public void Reset() => _buf.Clear();

    public IReadOnlyList<WidebandReading> Feed(ReadOnlySpan<byte> data)
    {
        var outp = new List<WidebandReading>();
        foreach (var b in data)
        {
            char c = (char)b;
            if (c is '\n' or '\r') FlushLine(outp);
            else if (_buf.Length < 512) _buf.Append(c);  // guard against a never-terminated line
            else _buf.Clear();
        }
        return outp;
    }

    private void FlushLine(List<WidebandReading> outp)
    {
        if (_buf.Length == 0) return;
        var line = _buf.ToString();
        _buf.Clear();
        var nums = ExtractNumbers(line);
        if (nums.Count == 0) return;
        double v = _fieldIndex >= 0 && _fieldIndex < nums.Count ? nums[_fieldIndex] : nums[0];
        outp.Add(_valueIsLambda ? WidebandReading.FromLambda(v, _stoich) : WidebandReading.FromAfr(v, _stoich));
    }

    /// <summary>Pull every signed decimal number out of a line, in order.</summary>
    public static List<double> ExtractNumbers(string line)
    {
        var nums = new List<double>();
        int i = 0;
        while (i < line.Length)
        {
            char c = line[i];
            bool start = char.IsDigit(c) ||
                         ((c == '-' || c == '+' || c == '.') && i + 1 < line.Length && char.IsDigit(line[i + 1]));
            if (!start) { i++; continue; }
            int j = i + 1;
            bool dot = c == '.';
            while (j < line.Length)
            {
                char d = line[j];
                if (char.IsDigit(d)) { j++; }
                else if (d == '.' && !dot) { dot = true; j++; }
                else break;
            }
            if (double.TryParse(line.AsSpan(i, j - i), NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                nums.Add(val);
            i = j;
        }
        return nums;
    }
}

/// <summary>
/// The external wideband controllers RayTuned offers as presets, each with its usual baud and whether its serial
/// line reports lambda or AFR. ECU-sourced AFR (over SUBUDS) stays the default source and needs none of this; an
/// external controller is for dyno/bench work where a reference wideband is wanted. The ASCII presets route
/// through <see cref="AsciiWidebandParser"/>; Innovate's MTS/ISP2 stream is binary and its decoder is not shipped
/// until it can be checked against a real LC-2/MTX-L, so <see cref="Create"/> returns null for it.
/// </summary>
public static class WidebandControllers
{
    public sealed record Preset(string Key, string Display, int Baud, bool Ascii, bool ValueIsLambda, string Notes);

    public static readonly IReadOnlyList<Preset> All = new[]
    {
        new Preset("aem",       "AEM X-Series UEGO",        9600,  true,  false, "ASCII AFR per line. Confirm serial output is on and the field matches your unit."),
        new Preset("14point7",  "14Point7 Spartan 2/3 / SLC", 9600, true, true,  "ASCII lambda per line."),
        new Preset("zeitronix", "Zeitronix Zt-2 / Zt-3",    9600,  true,  false, "ASCII logging mode: first field is AFR."),
        new Preset("generic",   "Generic ASCII (AFR per line)", 9600, true, false, "One AFR number per line — a safe fallback for any gauge with a plain serial out."),
        new Preset("innovate",  "Innovate MTS (LC-1/LC-2/MTX-L)", 19200, false, true, "Binary ISP2 stream — decoder pending verification against a real unit."),
    };

    public static Preset? Find(string key) => All.FirstOrDefault(p => p.Key == key);

    /// <summary>A parser for the preset, or null if RayTuned can't decode that controller yet (Innovate MTS).</summary>
    public static IWidebandParser? Create(string key, double stoich = WidebandReading.Gasoline)
    {
        var p = Find(key);
        if (p is null || !p.Ascii) return null;
        return new AsciiWidebandParser(p.Display, p.Baud, p.ValueIsLambda, stoich);
    }
}
