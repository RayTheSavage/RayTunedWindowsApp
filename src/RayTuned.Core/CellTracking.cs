using System.Globalization;

namespace RayTuned.Core;

/// <summary>What a table axis measures, worked out from its name and units — so logged data can be matched to it.</summary>
public enum AxisKind { Rpm, Load, Map, Throttle, Pedal, Temp, IntakeTemp, OilTemp, MafVoltage, TargetTorque, Speed, Baro, Dam, RailPressure, Other }

/// <summary>
/// Maps an operating point (live or logged) onto the cell of a table — "map tracing". Matching is strict on
/// purpose: an axis RayTuned isn't sure about ("RPM Change", "Boost Error", "Manifold Vacuum", torque as a
/// percentage) is <see cref="AxisKind.Other"/> and isn't traced, because a wrong cell is worse than none.
/// </summary>
public static class CellTracking
{
    public static AxisKind Classify(TableAxis? axis)
    {
        if (axis == null) return AxisKind.Other;
        var (name, unit) = NameAndUnit(axis);
        bool Has(params string[] keys) => keys.Any(name.Contains);

        if (Has("error", "difference", "change", "swing", "band", "count", "vacuum", "ratio", "delta", "rate", "above", "fraction", "area", "at start", "unidentified"))
            return AxisKind.Other;
        if (Has("engine speed") || name is "rpm" or "engine rpm") return AxisKind.Rpm;
        if (Has("load") && unit.Replace(" ", "") is "g/rev" or "grev") return AxisKind.Load;
        if (Has("baro", "atmospheric")) return AxisKind.Baro;
        if (Has("rail pressure")) return AxisKind.RailPressure;
        if (Has("manifold") && Has("pressure") || name is "map" or "boost" or "boost pressure") return AxisKind.Map;
        if (Has("maf") && Has("volt") || Has("mass airflow") && Has("volt")) return AxisKind.MafVoltage;
        if (Has("target torque") && IsTorqueUnit(unit)) return AxisKind.TargetTorque;
        if (Has("pedal")) return AxisKind.Pedal;
        if (name is "throttle" or "throttle position" or "throttle opening" or "throttle angle") return AxisKind.Throttle;
        if (Has("coolant")) return AxisKind.Temp;
        if (Has("intake air temp", "intake temp") || name == "iat") return AxisKind.IntakeTemp;
        if (Has("oil temp")) return AxisKind.OilTemp;
        if (name is "vehicle speed" or "speed" or "road speed" && (unit.StartsWith("km") || unit is "mph" or "kph")) return AxisKind.Speed;
        if (Has("dynamic advance multiplier") || name == "dam") return AxisKind.Dam;
        return AxisKind.Other;
    }

    private static bool IsTorqueUnit(string u) => u.Contains("ft") && u.Contains("lb") || u.Replace("·", "").Replace("-", "") == "nm";

    /// <summary>Lower-case name without its bracketed unit, and the unit from either place ("Coolant Temp (F)", "").</summary>
    private static (string Name, string Unit) NameAndUnit(TableAxis axis)
    {
        var (n, u) = Channels.SplitHeader(axis.Name ?? "");
        var unit = string.IsNullOrWhiteSpace(axis.Units) ? u : axis.Units;
        return (n.ToLowerInvariant(), unit.Trim().ToLowerInvariant());
    }

    /// <summary>The log role an axis kind is read from.</summary>
    public static string? RoleOf(AxisKind kind) => kind switch
    {
        AxisKind.Rpm => "rpm", AxisKind.Load => "load", AxisKind.Map => "map", AxisKind.Throttle => "throttle", AxisKind.Pedal => "pedal",
        AxisKind.Temp => "coolant", AxisKind.IntakeTemp => "iat", AxisKind.OilTemp => "oil", AxisKind.MafVoltage => "mafv",
        AxisKind.TargetTorque => "targetTorque", AxisKind.Speed => "speed", AxisKind.Baro => "baro", AxisKind.Dam => "dam",
        AxisKind.RailPressure => "rail", _ => null,
    };

    /// <summary>The index of the axis value nearest to <paramref name="v"/> (axis may ascend or descend). -1 if empty.</summary>
    public static int Nearest(double[] axis, double v)
    {
        if (axis.Length == 0) return -1;
        int best = 0;
        double bd = Math.Abs(axis[0] - v);
        for (int i = 1; i < axis.Length; i++)
        {
            double d = Math.Abs(axis[i] - v);
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }

    /// <summary>
    /// The value for an axis of <paramref name="kind"/> in the role's fixed unit (see <see cref="Channels"/>).
    /// Load is worked out from airflow and rpm when it isn't logged. Null if the inputs aren't there.
    /// </summary>
    public static double? AxisValue(AxisKind kind, Func<string, double?> get) => kind switch
    {
        AxisKind.Load => get("load") ?? (get("maf") is double maf && get("rpm") is double rpm && rpm > 200 ? maf * 60.0 / rpm : null),
        _ => RoleOf(kind) is { } role ? get(role) : null,
    };

    /// <summary>A fixed-unit value converted to the unit the axis is written in.</summary>
    internal static double? ToAxisUnit(AxisKind kind, TableAxis axis, double[] axisValues, double? standard)
    {
        if (standard is not double v) return null;
        var (name, unit) = NameAndUnit(axis);
        switch (kind)
        {
            case AxisKind.Map:
            {
                bool gauge = unit.Contains("gauge") || unit == "psig" || name.Contains("relative") || name.Contains("boost") || axisValues.Any(x => x < -0.5);
                bool absolute = unit.Contains("abs") || unit == "psia" || name.Contains("absolute") || unit.Contains("kpa") || unit.Contains("bar") || unit.Contains("hg");
                if (!gauge && !absolute) return null; // plain "psi": can't tell which, so don't guess
                return (gauge ? v - Channels.StandardBaroPsi : v) / Channels.PsiPer(unit);
            }
            case AxisKind.Baro: case AxisKind.RailPressure:
                return v / Channels.PsiPer(unit);
            case AxisKind.Temp: case AxisKind.IntakeTemp: case AxisKind.OilTemp:
                return Channels.IsCelsius(unit) ? (v - 32) * 5 / 9 : v;
            case AxisKind.Speed:
                return unit.StartsWith("km") || unit == "kph" ? v / 0.621371 : v;
            case AxisKind.TargetTorque:
                return unit.Contains("ft") ? v : v / 0.737562;
            default:
                return v;
        }
    }

    /// <summary>The logged parameter that plays <paramref name="role"/>, by name and unit.</summary>
    public static LogParam? RoleParam(string role, IEnumerable<LogParam> live)
    {
        var list = live as IReadOnlyList<LogParam> ?? live.ToList();
        int i = ChannelMap.ForParams(list).Col(role);
        return i >= 0 ? list[i] : null;
    }

    /// <summary>The cell the point lands in, or null if either axis can't be resolved.</summary>
    public static (int Row, int Col)? Cell(RomTable table, byte[] rom, Func<string, double?> get) => new CellLocator(table, rom).Locate(get);
}

/// <summary>Finds cells in one table quickly: reads the axes once, then locates any number of samples.</summary>
public sealed class CellLocator
{
    private readonly RomTable _t;
    private readonly double[]? _xs, _ys;
    private readonly AxisKind _xk, _yk;

    public CellLocator(RomTable table, byte[] rom)
    {
        _t = table;
        _xs = table.X?.Values(rom);
        _ys = table.Y?.Values(rom);
        _xk = CellTracking.Classify(table.X);
        _yk = CellTracking.Classify(table.Y);
    }

    /// <summary>True if every axis is one RayTuned can follow from logged data (a single value has no axis to follow).</summary>
    public bool CanTrace => _t.Cells > 1 && AxisOk(_t.Cols, _xk, _xs) && AxisOk(_t.Rows, _yk, _ys);

    private static bool AxisOk(int count, AxisKind k, double[]? v) => count == 1 || (k != AxisKind.Other && v is { Length: > 0 });

    /// <summary>The log roles this table's axes need.</summary>
    public IEnumerable<string> Needs()
    {
        if (_t.Cols > 1 && CellTracking.RoleOf(_xk) is { } x) yield return x;
        if (_t.Rows > 1 && CellTracking.RoleOf(_yk) is { } y) yield return y;
    }

    private double? Value(TableAxis? axis, AxisKind kind, double[]? vals, Func<string, double?> get) =>
        axis == null || vals == null || vals.Length == 0 ? null : CellTracking.ToAxisUnit(kind, axis, vals, CellTracking.AxisValue(kind, get));

    public (int Row, int Col)? Locate(Func<string, double?> get)
    {
        int col = _t.Cols == 1 ? 0 : Value(_t.X, _xk, _xs, get) is double x ? CellTracking.Nearest(_xs!, x) : -1;
        int row = _t.Rows == 1 ? 0 : Value(_t.Y, _yk, _ys, get) is double y ? CellTracking.Nearest(_ys!, y) : -1;
        return row >= 0 && col >= 0 && row < _t.Rows && col < _t.Cols ? (row, col) : null;
    }

    /// <summary>
    /// The cells the ECU blends for this point (up to four) with their share. The ECU interpolates, so knock at
    /// 4,320 rpm involves both the 4,000 and 4,400 rows.
    /// </summary>
    public IEnumerable<(int Row, int Col, double Weight)> Blend(Func<string, double?> get)
    {
        var cols = _t.Cols == 1 ? new[] { (0, 1.0) } : Bracket(_xs, Value(_t.X, _xk, _xs, get));
        var rows = _t.Rows == 1 ? new[] { (0, 1.0) } : Bracket(_ys, Value(_t.Y, _yk, _ys, get));
        foreach (var (r, wr) in rows)
            foreach (var (c, wc) in cols)
                if (r < _t.Rows && c < _t.Cols && wr * wc > 0) yield return (r, c, wr * wc);
    }

    private static (int, double)[] Bracket(double[]? axis, double? value)
    {
        if (axis == null || axis.Length == 0 || value is not double v) return Array.Empty<(int, double)>();
        for (int i = 0; i < axis.Length - 1; i++)
        {
            double a = axis[i], b = axis[i + 1];
            if (a == b || !(v >= Math.Min(a, b) && v <= Math.Max(a, b))) continue;
            double f = (v - a) / (b - a);
            return f <= 0 ? new[] { (i, 1.0) } : f >= 1 ? new[] { (i + 1, 1.0) } : new[] { (i, 1 - f), (i + 1, f) };
        }
        return new[] { (CellTracking.Nearest(axis, v), 1.0) }; // off the end: the ECU holds the edge cell
    }
}
