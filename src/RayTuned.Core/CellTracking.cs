namespace RayTuned.Core;

/// <summary>What a table axis measures, worked out from its name and units — so live data can be matched to it.</summary>
public enum AxisKind { Rpm, Load, Map, Throttle, Temp, Other }

/// <summary>
/// Maps a live operating point onto the cell of an open table — "cell tracking" / map tracing. A table is
/// almost always RPM across the columns and load (g/rev) or manifold pressure down the rows; this classifies
/// each axis from its name/units, then finds the nearest cell for the current live values.
/// </summary>
public static class CellTracking
{
    public static AxisKind Classify(TableAxis? axis)
    {
        var s = ((axis?.Name ?? "") + " " + (axis?.Units ?? "")).ToLowerInvariant();
        if (Has(s, "rpm", "engine speed", "rev/min", "rev ", "revs")) return AxisKind.Rpm;
        if (Has(s, "g/rev", "grev", "g per rev", "load", "mass per")) return AxisKind.Load;
        if (Has(s, "manifold", "map", "boost", "kpa", "psi", "bar", "pressure")) return AxisKind.Map;
        if (Has(s, "throttle", "tps", "pedal", "accel")) return AxisKind.Throttle;
        if (Has(s, "temp", "iat", "coolant", "intake air")) return AxisKind.Temp;
        return AxisKind.Other;
    }

    private static bool Has(string s, params string[] keys) => keys.Any(s.Contains);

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
    /// The live value for an axis of <paramref name="kind"/>, from the latest sample: RPM, load (g/rev,
    /// computed from MAF and RPM when no direct value exists), manifold pressure, throttle or a temperature.
    /// Null if the inputs for it aren't in this sample. <paramref name="get"/> returns a live value by role.
    /// </summary>
    public static double? AxisValue(AxisKind kind, Func<string, double?> get) => kind switch
    {
        AxisKind.Rpm => get("rpm"),
        AxisKind.Map => get("map"),
        AxisKind.Throttle => get("throttle"),
        AxisKind.Temp => get("coolant") ?? get("iat"),
        AxisKind.Load => get("load") ?? (get("maf") is double maf && get("rpm") is double rpm && rpm > 200 ? maf * 60.0 / rpm : null),
        _ => null,
    };

    /// <summary>The logged parameter that plays <paramref name="role"/> (rpm, maf, map, throttle, coolant, iat, load), by name/units.</summary>
    public static LogParam? RoleParam(string role, IEnumerable<LogParam> live)
    {
        string[] keys = role switch
        {
            "rpm" => new[] { "engine speed", "rpm" },
            "maf" => new[] { "mass air", "maf" },
            "map" => new[] { "manifold", "map", "boost" },
            "throttle" => new[] { "throttle" },
            "coolant" => new[] { "coolant" },
            "iat" => new[] { "intake air", "iat" },
            "load" => new[] { "g/rev", "engine load" },
            _ => Array.Empty<string>(),
        };
        return live.FirstOrDefault(p =>
        {
            var s = (p.Name + " " + p.Unit).ToLowerInvariant();
            return keys.Any(s.Contains);
        });
    }

    /// <summary>The cell the live point lands in, or null if either axis can't be resolved this sample.</summary>
    public static (int Row, int Col)? Cell(RomTable table, byte[] rom, Func<string, double?> get)
    {
        var xs = table.X?.Values(rom);
        var ys = table.Y?.Values(rom);
        int col = Resolve(table.X, table.Cols, xs, get);
        int row = Resolve(table.Y, table.Rows, ys, get);
        return row >= 0 && col >= 0 ? (row, col) : null;
    }

    private static int Resolve(TableAxis? axis, int count, double[]? values, Func<string, double?> get)
    {
        if (count == 1) return 0;                         // a 1-wide/1-tall table: that single line always applies
        if (values == null || values.Length == 0) return -1;
        var v = AxisValue(Classify(axis), get);
        return v is double d ? Nearest(values, d) : -1;
    }
}
