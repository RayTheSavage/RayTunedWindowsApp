using System.Globalization;

namespace RayTuned.Core;

/// <summary>
/// Works out which logged channel is which. Logs name the same thing many ways ("Long Term Fuel Trim",
/// "Long-Term Fuel Trim (Learned Cell)") and in different units (psi, psia, kPa, km/h, lambda, AFR), so
/// everything that reads a log or a live sample goes through a <see cref="ChannelMap"/> and gets values by role
/// in one fixed unit:
///   rpm · throttle/pedal/trims/duty % · maf g/s · mafv V · map psia · boost/targetBoost psi gauge · baro psia ·
///   speed mph · afr/cmdAfr lambda · temperatures °F · timing and knock degrees · torque ft-lb · load g/rev · rail psi.
/// </summary>
public static class Channels
{
    public const double StandardBaroPsi = 14.696;
    public const double GasolineStoich = 14.7;

    private enum Kind { Plain, AbsPressure, GaugePressure, Pressure, Speed, Lambda, Temp, Torque, GramsPerRev }

    private sealed record RoleDef(string Label, Kind Kind, string[] Names, string[] Not, bool ExactOk = true);

    private static readonly string[] NotActual = { "target", "limit", "error", "desired", "command", "control", "max", "initial" };

    private static readonly string[] NotCamAngle = { "target", "error", "ocv", "duty", "current" };

    // Names are tried in order, so the first is the best match. "=x" means the whole name is x.
    private static readonly Dictionary<string, RoleDef> Roles = new()
    {
        ["rpm"] = new("Engine speed", Kind.Plain, new[] { "engine speed", "=rpm", "engine rpm" }, new[] { "target", "error", "limit" }),
        ["throttle"] = new("Throttle position", Kind.Plain, new[] { "throttle position", "throttle pos", "=throttle", "=tps", "throttle opening", "throttle angle" }, new[] { "target", "command", "relative", "position b", "sensor 2" }),
        ["pedal"] = new("Accelerator pedal", Kind.Plain, new[] { "accelerator pedal", "pedal position", "=pedal", "=accelerator", "accel position", "accel pedal", "accel. pedal", "accelerator position" }, new[] { "signal" }),
        ["maf"] = new("Mass airflow", Kind.Plain, new[] { "mass airflow", "mass air flow", "=maf", "maf corr", "=air flow", "=airflow" }, new[] { "volt", "target" }),
        ["mafv"] = new("MAF sensor voltage", Kind.Plain, new[] { "maf sensor voltage", "maf voltage", "mass airflow voltage", "=maf v", "maf volt" }, Array.Empty<string>()),
        ["mapAbs"] = new("Manifold absolute pressure", Kind.AbsPressure, new[] { "manifold absolute", "=map", "=manifold pressure", "man abs press", "man. abs. press" }, NotActual),
        ["mapRel"] = new("Boost", Kind.GaugePressure, new[] { "manifold relative", "manifold rel", "=boost", "boost pressure", "actual boost" }, NotActual),
        ["targetBoost"] = new("Target boost", Kind.GaugePressure, new[] { "target boost", "boost target", "desired boost", "commanded boost" }, new[] { "error" }),
        ["baro"] = new("Barometric pressure", Kind.AbsPressure, new[] { "barometric", "atmospheric pressure", "=baro", "baro press", "baro. press" }, Array.Empty<string>()),
        ["speed"] = new("Vehicle speed", Kind.Speed, new[] { "vehicle speed", "road speed", "=speed" }, Array.Empty<string>()),
        // An external wideband is the reference if there is one; then the ECU's own front sensor.
        ["afr"] = new("Measured lambda", Kind.Lambda, new[] { "wideband afr", "wideband", "a/f sensor", "air/fuel ratio", "=afr", "=lambda", "measured afr", "measured lambda", "af sens 1 ratio", "a/f sens 1 ratio", "af ratio", "=af", "=a/f", "=afr 1", "=afr1", "=lambda 1", "=afr bank 1" },
            new[] { "command", "target", "correction", "learning", "closed loop", "trim" }),
        ["cmdAfr"] = new("Commanded lambda", Kind.Lambda, new[] { "commanded afr", "commanded lambda", "commanded air", "commanded fuel", "final fueling", "target afr", "target lambda", "target air/fuel", "comm fuel final", "comm. fuel final", "comm fuel", "afr target", "lambda target", "afr commanded" },
            new[] { "closed loop" }),
        ["stft"] = new("Short-term fuel trim", Kind.Plain, new[] { "short term fuel", "short-term fuel", "short trim", "stft", "fuel correction", "a/f correction", "af correction 1", "af correction", "fuel trim short", "short fuel trim" }, new[] { "target" }),
        ["ltft"] = new("Long-term fuel trim", Kind.Plain, new[] { "long term fuel", "long-term fuel", "long trim", "ltft", "a/f learning", "af learning 1", "af learning", "fuel trim long", "long fuel trim" }, new[] { "target" }),
        ["dam"] = new("DAM", Kind.Plain, new[] { "knock learning (dam", "dynamic advance multiplier", "advance multiplier", "dyn adv mult", "dyn. adv. mult", "=dam", "(dam)", "knock learning (iam", "=iam", "(iam)", "=knock learning" }, new[] { "fine", "initial" }),
        ["fbkc"] = new("Feedback knock", Kind.Plain, new[] { "feedback knock", "fbkc", "=knock correction" }, new[] { "fine", "total" }),
        ["flkc"] = new("Fine learning knock", Kind.Plain, new[] { "fine learning knock", "fine knock", "flkc" }, Array.Empty<string>()),
        ["timing"] = new("Ignition timing", Kind.Plain, new[] { "ignition timing", "ignition total", "total timing", "=timing" }, new[] { "base", "target" }),
        ["coolant"] = new("Coolant temperature", Kind.Temp, new[] { "coolant" }, Array.Empty<string>()),
        ["iat"] = new("Intake air temperature", Kind.Temp, new[] { "intake air temp", "intake temp", "=iat" }, Array.Empty<string>()),
        ["oil"] = new("Oil temperature", Kind.Temp, new[] { "oil temp" }, Array.Empty<string>()),
        // Only a real g/rev load. OBD "calculated load" is a percentage and must never be read on a g/rev axis.
        ["loadRev"] = new("Engine load", Kind.GramsPerRev, new[] { "engine load", "calculated load", "=load" }, Array.Empty<string>()),
        ["rail"] = new("Fuel rail pressure", Kind.Pressure, new[] { "fuel rail pressure", "rail pressure" }, new[] { "target", "command", "desired" }),
        ["railTarget"] = new("Target fuel rail pressure", Kind.Pressure, new[] { "target fuel rail", "target rail", "commanded fuel rail" }, Array.Empty<string>()),
        ["wgdc"] = new("Wastegate duty", Kind.Plain, new[] { "wastegate duty (full", "=wastegate duty", "wastegate duty" }, new[] { "feedback", "max", "initial" }),
        ["targetTorque"] = new("Target torque", Kind.Torque, new[] { "target torque" }, Array.Empty<string>()),
        ["reqTorque"] = new("Requested torque", Kind.Torque, new[] { "requested torque" }, new[] { "ratio", "reduction" }),
        // Bank 1, which one definition calls the right one. The other bank follows the same target.
        ["inCam"] = new("Intake cam", Kind.Plain, new[] { "intake cam angle (bank 1)", "intake cam advance bank 1", "intake cam advance (right)", "intake cam angle", "intake cam advance", "intake vvt advance", "avcs in" }, NotCamAngle),
        ["inCamTarget"] = new("Intake cam target", Kind.Plain, new[] { "intake cam target (bank 1)", "intake cam target (right)", "intake cam target" }, Array.Empty<string>()),
        ["exCam"] = new("Exhaust cam", Kind.Plain, new[] { "exhaust cam angle (bank 1)", "exhaust cam retard bank 1", "exhaust cam retard (right)", "exhaust cam angle", "exhaust cam retard", "exhaust vvt retard", "avcs ex" }, NotCamAngle),
        ["exCamTarget"] = new("Exhaust cam target", Kind.Plain, new[] { "exhaust cam target (bank 1)", "exhaust cam target (right)", "exhaust cam target" }, Array.Empty<string>()),
        // Neither is the commanded fuel. A WRX's closed-loop target stays at 0.96 at full throttle while the engine is given 0.78.
        ["clTarget"] = new("Closed-loop target", Kind.Lambda, new[] { "closed loop target (lambda)", "closed loop target" }, Array.Empty<string>()),
        ["olTarget"] = new("Open-loop target", Kind.Lambda, new[] { "open loop target" }, Array.Empty<string>()),
        ["injPw"] = new("Injector pulse width", Kind.Plain, new[] { "injector pulse width (injector 1)", "injector pulse width cylinder 1", "injector 1 pulse width", "injector pulse width" }, new[] { "before", "port", "latency" }),
        ["volts"] = new("Battery voltage", Kind.Plain, new[] { "battery voltage", "=battery" }, Array.Empty<string>()),
        // Flex fuel, from a tune that has it. See EthanolChannels.
        ["ethanol"] = new("Ethanol content", Kind.Plain, new[] { "ethanol content" }, Array.Empty<string>()),
        ["ethanolStatus"] = new("Ethanol sensor status", Kind.Plain, new[] { "ethanol sensor status" }, Array.Empty<string>()),
        ["ethanolMix"] = new("Ethanol map mix", Kind.Plain, new[] { "ethanol map mix" }, Array.Empty<string>()),
        ["ethanolFuel"] = new("Fuel added for ethanol", Kind.Plain, new[] { "ethanol fuel added", "ethanol fuel correction" }, Array.Empty<string>()),
    };

    public static IEnumerable<string> AllRoles => Roles.Keys;

    /// <summary>What a car's own tuning world calls how much of its extra timing the ECU trusts: IAM on a BRZ, FR-S or 86, DAM on the others.</summary>
    public static string DamWord(string? calId) => calId?.Trim().StartsWith("ZA1", StringComparison.OrdinalIgnoreCase) == true ? "IAM" : "DAM";
    /// <summary>The same, from the channel a logger or a log has it in: "Knock Learning (IAM)".</summary>
    public static bool SaysIam(string name) => name.Trim().ToLowerInvariant() is var n && (n == "iam" || n.Contains("(iam"));

    public static string Label(string role) => role switch
    {
        "map" => "Manifold pressure",
        "boost" => "Boost",
        "load" => "Engine load (g/rev)",
        "afrRatio" => "Measured AFR",
        _ => Roles.TryGetValue(role, out var d) ? d.Label : role,
    };

    /// <summary>"Knock Learning (DAM) (DAM)" → ("Knock Learning (DAM)", "DAM"). No bracket at the end = no unit.</summary>
    public static (string Name, string Unit) SplitHeader(string header)
    {
        var h = header.Trim();
        if (!h.EndsWith(')')) return (h, "");
        int depth = 0;
        for (int i = h.Length - 1; i >= 0; i--)
        {
            if (h[i] == ')') depth++;
            else if (h[i] == '(' && --depth == 0) return (h[..i].Trim(), h[(i + 1)..^1].Trim());
        }
        return (h, "");
    }

    /// <summary>Index of the channel that plays <paramref name="role"/>, or -1.</summary>
    public static int Pick(string role, IReadOnlyList<(string Name, string Unit)> channels)
    {
        if (!Roles.TryGetValue(role, out var def)) return -1;
        foreach (var want in def.Names)
            for (int i = 0; i < channels.Count; i++)
            {
                var name = channels[i].Name.Trim().ToLowerInvariant();
                bool hit = want[0] == '=' ? name == want[1..] : name.Contains(want);
                if (!hit || def.Not.Any(name.Contains)) continue;
                // What flex fuel adds for the ethanol isn't a fuel trim, whatever a log calls it.
                if (name.StartsWith("ethanol") && !role.StartsWith("ethanol")) continue;
                if (def.Kind == Kind.GramsPerRev && !IsGramsPerRev(channels[i].Unit)) continue;
                // An FR-S / BRZ / 86 logs its front A/F sensor's current in mA. That isn't a lambda.
                if (def.Kind == Kind.Lambda && (channels[i].Unit.Trim().ToLowerInvariant() is "ma" or "a" or "v" or "mv" or "ohm" or "ohms" || name.Contains("current") || name.Contains("voltage"))) continue;
                return i;
            }
        return -1;
    }

    private static bool IsGramsPerRev(string unit) => unit.ToLowerInvariant().Replace(" ", "") is "g/rev" or "grev" or "gperrev";

    /// <summary>A raw value of <paramref name="role"/> in <paramref name="unit"/>, converted to the role's fixed unit.</summary>
    public static double ToStandard(string role, string unit, double v)
    {
        var kind = Roles.TryGetValue(role, out var d) ? d.Kind : Kind.Plain;
        var u = unit.Trim().ToLowerInvariant();
        return kind switch
        {
            Kind.AbsPressure or Kind.GaugePressure or Kind.Pressure => v * PsiPer(u),
            Kind.Speed => u.StartsWith("km") || u is "kph" ? v * 0.621371 : v,
            Kind.Temp => IsCelsius(u) ? v * 9 / 5 + 32 : v,
            Kind.Torque => u.Replace("·", "").Replace("-", "") is "nm" ? v * 0.737562 : v,
            // A header can say either; a lambda is never above ~2 and a petrol AFR never below ~5.
            Kind.Lambda => u.Contains("afr") || u.Contains(":1") || (u.Length == 0 && v > 4) ? v / GasolineStoich : v,
            _ => v,
        };
    }

    public static double PsiPer(string unit)
    {
        var u = unit.ToLowerInvariant();
        return u.Contains("kpa") ? 0.1450377 : u.Contains("mpa") ? 145.0377 : u.Contains("mbar") || u.Contains("hpa") ? 0.01450377 : u.Contains("bar") ? 14.50377
             : u.Contains("inhg") ? 0.4911542 : u.Contains("mmhg") ? 0.01933677 : 1;
    }

    public static bool IsCelsius(string unit)
    {
        var u = unit.ToLowerInvariant().Replace("degrees", "").Replace("deg", "").Replace("°", "").Trim();
        return u is "c" or "celsius";
    }
}

/// <summary>The channels of one log (or one live session), looked up by role and read in fixed units.</summary>
public sealed class ChannelMap
{
    private readonly IReadOnlyList<(string Name, string Unit)> _channels;
    private readonly Dictionary<string, int> _cols = new();

    public ChannelMap(IReadOnlyList<(string Name, string Unit)> channels) => _channels = channels;

    public static ChannelMap ForParams(IReadOnlyList<LogParam> ps) => new(ps.Select(p => (p.Name, p.Unit)).ToList());

    /// <summary>Column of a role, or -1. "map" and "boost" accept either pressure channel; "load" is g/rev only.</summary>
    public int Col(string role) => role switch
    {
        "map" => First("mapAbs", "mapRel"),
        "boost" => First("mapRel", "mapAbs"),
        "load" => One("loadRev"),
        _ => One(role),
    };

    private int First(string a, string b) => One(a) is var c && c >= 0 ? c : One(b);

    private int One(string role)
    {
        if (!_cols.TryGetValue(role, out var c)) _cols[role] = c = Channels.Pick(role, _channels);
        return c;
    }

    /// <summary>True if <see cref="Get"/> can give this role, directly or worked out from other channels.</summary>
    public bool Has(string role) => role switch
    {
        "load" => Col("load") >= 0 || (One("maf") >= 0 && One("rpm") >= 0),
        "afrRatio" => One("afr") >= 0,
        _ => Col(role) >= 0,
    };

    /// <summary>The role's value in its fixed unit, or null. <paramref name="raw"/> gives a column's raw value (NaN = missing).</summary>
    public double? Get(string role, Func<int, double> raw)
    {
        switch (role)
        {
            case "map":
                return Direct("mapAbs", raw) ?? (Direct("mapRel", raw) is double rel ? rel + Baro(raw) : null);
            case "boost":
                return Direct("mapRel", raw) ?? (Direct("mapAbs", raw) is double abs ? abs - Baro(raw) : null);
            case "load":
                // load (g/rev) = airflow (g/s) × 60 ÷ rpm
                return Direct("loadRev", raw)
                    ?? (Direct("maf", raw) is double maf && Direct("rpm", raw) is double rpm && rpm > 200 ? maf * 60 / rpm : null);
            case "afrRatio":
                return Direct("afr", raw) is double l ? l * Channels.GasolineStoich : null;
            default:
                return Direct(role, raw);
        }
    }

    private double Baro(Func<int, double> raw) => Direct("baro", raw) is double b && b > 7 ? b : Channels.StandardBaroPsi;

    private double? Direct(string role, Func<int, double> raw)
    {
        int c = One(role);
        if (c < 0) return null;
        double v = raw(c);
        return double.IsFinite(v) ? Channels.ToStandard(role, _channels[c].Unit, v) : null;
    }

    /// <summary>Full throttle. A 2015–2021 WRX tops out at 78.8% on the throttle channel, so the pedal decides when it's logged.</summary>
    public bool IsWideOpen(Func<int, double> raw) =>
        Get("pedal", raw) is double p ? p >= 90 : Get("throttle", raw) is double t && t >= 75;

    public bool HasThrottle => Col("pedal") >= 0 || Col("throttle") >= 0;

    /// <summary>"IAM" if that's what the channel is called here, "DAM" otherwise.</summary>
    // A log header without a unit, "Knock Learning (IAM)", has it where the unit goes.
    public string DamWord => Col("dam") is var c && c >= 0 && (Core.Channels.SaysIam(_channels[c].Name) || Core.Channels.SaysIam(_channels[c].Unit)) ? "IAM" : "DAM";
}

/// <summary>Logged rows read by role — a saved log or the live session — so one set of code analyses both.</summary>
public interface IChannelRows
{
    int RowCount { get; }
    /// <summary>Seconds from the first row.</summary>
    double TimeOf(int row);
    bool Has(string role);
    double? Get(string role, int row);
    bool IsWideOpen(int row);
    /// <summary>What this car calls DAM. See <see cref="Core.Channels.DamWord"/>.</summary>
    string DamWord { get; }
}

/// <summary>The live session's samples, kept in memory so the tables and auto-tune can use them as they arrive.</summary>
public sealed class LiveBuffer : IChannelRows
{
    /// <summary>About two hours at 25 samples a second, one at 50. After that the oldest quarter is dropped.</summary>
    public const int MaxRows = 180_000;

    public IReadOnlyList<LogParam> Params { get; }
    public ChannelMap Channels { get; }
    private readonly List<(double T, double[] V)> _rows = new();
    private double _t0;

    /// <summary>Rows dropped so far, by age or by <see cref="Clear"/>. Row i now is sample number Dropped + i since the start.</summary>
    public long Dropped { get; private set; }

    public LiveBuffer(IReadOnlyList<LogParam> ps)
    {
        Params = ps;
        Channels = ChannelMap.ForParams(ps);
    }

    public void Add(LogSample s)
    {
        if (_rows.Count >= MaxRows) { _rows.RemoveRange(0, MaxRows / 4); Dropped += MaxRows / 4; }
        if (_rows.Count == 0) _t0 = s.TimeMs;
        var v = new double[Params.Count];
        for (int i = 0; i < v.Length; i++) v[i] = s.Values.TryGetValue(Params[i].Id, out var x) ? x : double.NaN;
        _rows.Add(((s.TimeMs - _t0) / 1000.0, v));
    }

    public void Clear() { Dropped += _rows.Count; _rows.Clear(); }

    public int RowCount => _rows.Count;
    public double TimeOf(int row) => _rows[row].T;
    public bool Has(string role) => _rows.Count > 0 && Channels.Has(role);
    public string DamWord => Channels.DamWord;
    public double? Get(string role, int row) { var v = _rows[row].V; return Channels.Get(role, c => v[c]); }
    public bool IsWideOpen(int row) { var v = _rows[row].V; return Channels.IsWideOpen(c => v[c]); }
    /// <summary>A parameter's raw value in its own unit.</summary>
    public double Raw(int param, int row) => _rows[row].V[param];
}
