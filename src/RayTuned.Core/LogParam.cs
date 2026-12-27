namespace RayTuned.Core;

/// <summary>Where a logged value comes from.</summary>
public abstract record ParamSource
{
    /// <summary>Standard OBD-II mode-01 PID. Works on any modern car.</summary>
    public sealed record Obd(int Pid) : ParamSource;

    /// <summary>
    /// A Subaru Select Monitor value read from ECU RAM. <see cref="Key"/> names the value; its address
    /// depends on the ROM and comes from <see cref="SsmAddressBook"/>. <see cref="Bytes"/> consecutive
    /// bytes are read starting there (big-endian).
    /// </summary>
    public sealed record Ssm(string Key, int Bytes) : ParamSource;

    /// <summary>
    /// A Subaru RAM value read over UDS dynamic identifiers (SUBUDS): <see cref="Length"/> bytes at the full
    /// 32-bit <see cref="Address"/>. No unlock, read-only. Addresses come from the SUBUDS logger definition
    /// for this ECU's ID. Carries whether the bytes are little-endian (RH850) and how to scale them.
    /// </summary>
    public sealed record SubUds(long Address, int Length) : ParamSource;

    /// <summary>A value read with UDS ReadDataByIdentifier (mode 22): identifier <see cref="Did"/>, <see cref="Length"/> bytes.</summary>
    public sealed record Did(int Identifier, int Length) : ParamSource;

    /// <summary>Worked out from other parameters (e.g. boost = MAP − baro).</summary>
    public sealed record Derived(IReadOnlyList<string> Inputs, Func<double[], double> Compute) : ParamSource;

    /// <summary>A value supplied from outside the ECU — e.g. an external wideband controller on a serial port.
    /// The logging engine doesn't read it; the caller injects the value into each sample. <see cref="Device"/>
    /// names the source for the log's metadata.</summary>
    public sealed record External(string Device) : ParamSource;
}

/// <summary>
/// One thing RayTuned can log: a name, a unit, where the raw bytes come from, and how to turn them into a
/// number. Written fresh for the desktop app; the catalog mirrors the phone app so logs read the same.
/// </summary>
public sealed class LogParam
{
    public string Id { get; }
    public string Name { get; }
    /// <summary>ASCII unit for CSV headers, e.g. "psi" → column "Boost (psi)".</summary>
    public string Unit { get; }
    public ParamSource Source { get; }
    public int Decimals { get; }
    public string Group { get; }
    /// <summary>On by default when the live screen first opens (kept short so polling stays fast).</summary>
    public bool DefaultOn { get; }
    public Func<byte[], double> Decode { get; }

    public LogParam(string id, string name, string unit, ParamSource source, int decimals, string group, bool defaultOn, Func<byte[], double>? decode = null)
    {
        Id = id; Name = name; Unit = unit; Source = source;
        Decimals = decimals; Group = group; DefaultOn = defaultOn;
        Decode = decode ?? (_ => 0.0);
    }

    public string ColumnHeader => $"{Name} ({Unit})";
    public string Format(double value) => value.ToString("F" + Decimals, System.Globalization.CultureInfo.InvariantCulture);

    public string SourceLabel() => Source switch
    {
        ParamSource.Obd o => $"OBD2 PID 0x{o.Pid:X2}",
        ParamSource.Ssm s => $"Subaru SSM {s.Key}",
        ParamSource.SubUds u => $"Subaru RAM 0x{u.Address:X8} (SUBUDS)",
        ParamSource.Did d => $"UDS mode 22, DID {d.Identifier:X4}",
        ParamSource.Derived d => "calculated from " + string.Join(", ", d.Inputs),
        ParamSource.External x => $"external ({x.Device})",
        _ => "unknown",
    };
}

/// <summary>The built-in list of loggable parameters, and which ones a given car supports.</summary>
public static class StandardParams
{
    private const double KpaToPsi = 0.145038;

    private static double Ab(byte[] b) => b.U(0) * 256 + b.U(1);
    private static double CToF(double c) => c * 9.0 / 5.0 + 32.0;
    private static double S16(byte[] b) => (short)((b.U(0) << 8) | b.U(1));

    private static double Float32(byte[] b)
    {
        uint bits = ((uint)b.U(0) << 24) | ((uint)b.U(1) << 16) | ((uint)b.U(2) << 8) | (uint)b.U(3);
        return BitConverter.Int32BitsToSingle(unchecked((int)bits));
    }

    /// <summary>Target boost as the ECU stores it: ((raw + 3404) / 256 − 101.325) kPa gauge, in psi.</summary>
    public static double TargetBoostPsi(int raw) => ((raw + 3404) / 256.0 - 101.325) * KpaToPsi;

    private static LogParam Obd(string id, string name, string unit, int pid, int decimals, string group, bool defaultOn, Func<byte[], double> decode)
        => new(id, name, unit, new ParamSource.Obd(pid), decimals, group, defaultOn, decode);

    private static LogParam Ssm(string id, string name, string unit, int bytes, int decimals, string group, bool defaultOn, Func<byte[], double> decode)
        => new(id, name, unit, new ParamSource.Ssm(id, bytes), decimals, group, defaultOn, decode);

    private static LogParam Derived(string id, string name, string unit, string[] inputs, int decimals, string group, bool defaultOn, Func<double[], double> compute)
        => new(id, name, unit, new ParamSource.Derived(inputs, compute), decimals, group, defaultOn);

    public static readonly IReadOnlyList<LogParam> All = new List<LogParam>
    {
        // ---- Engine (standard OBD-II) ----
        Obd("rpm", "Engine Speed", "rpm", 0x0C, 0, "Engine", true, b => Ab(b) / 4.0),
        Obd("throttle", "Throttle Position", "%", 0x11, 1, "Engine", true, b => b.U(0) * 100.0 / 255.0),
        Obd("pedal", "Accelerator Pedal", "%", 0x49, 1, "Engine", false, b => b.U(0) * 100.0 / 255.0),
        Obd("load", "Calculated Load", "%", 0x04, 1, "Engine", false, b => b.U(0) * 100.0 / 255.0),
        Obd("absLoad", "Absolute Load", "%", 0x43, 1, "Engine", false, b => Ab(b) * 100.0 / 255.0),
        Obd("relThrottle", "Relative Throttle", "%", 0x45, 1, "Engine", false, b => b.U(0) * 100.0 / 255.0),
        Obd("cmdThrottle", "Commanded Throttle", "%", 0x4C, 1, "Engine", false, b => b.U(0) * 100.0 / 255.0),
        Obd("timing", "Ignition Timing", "deg", 0x0E, 1, "Engine", true, b => b.U(0) / 2.0 - 64.0),
        Obd("maf", "Mass Airflow", "g/s", 0x10, 2, "Engine", true, b => Ab(b) / 100.0),
        Derived("loadGrev", "Engine Load", "g/rev", new[] { "maf", "rpm" }, 2, "Engine", false,
            v => v[1] < 200 ? 0.0 : v[0] * 60.0 / v[1]),

        // ---- Boost ----
        Derived("boost", "Boost", "psi", new[] { "map", "baro" }, 1, "Boost", true, v => (v[0] - v[1]) * KpaToPsi),
        Obd("map", "Manifold Absolute Pressure", "kPa", 0x0B, 0, "Boost", false, b => b.U(0)),
        Obd("baro", "Barometric Pressure", "kPa", 0x33, 0, "Boost", false, b => b.U(0)),

        // ---- Fueling ----
        Derived("afr", "Air/Fuel Ratio", "AFR", new[] { "lambda" }, 2, "Fueling", true, v => v[0] * 14.7),
        Derived("cmdAfr", "Commanded AFR", "AFR", new[] { "cmdLambda" }, 2, "Fueling", false, v => v[0] * 14.7),
        Obd("lambda", "Lambda (Wideband)", "lambda", 0x34, 3, "Fueling", false, b => Ab(b) * 2.0 / 65536.0),
        Obd("cmdLambda", "Commanded Lambda", "lambda", 0x44, 3, "Fueling", false, b => Ab(b) * 2.0 / 65536.0),
        Obd("stft", "Short Term Fuel Trim", "%", 0x06, 1, "Fueling", true, b => (b.U(0) - 128) * 100.0 / 128.0),
        Obd("ltft", "Long Term Fuel Trim", "%", 0x07, 1, "Fueling", true, b => (b.U(0) - 128) * 100.0 / 128.0),
        Derived("trimTotal", "Total Fuel Trim", "%", new[] { "stft", "ltft" }, 1, "Fueling", false, v => v[0] + v[1]),
        Obd("o2rear", "Rear O2 Sensor", "V", 0x15, 3, "Fueling", false, b => b.U(0) / 200.0),
        Obd("rail", "Fuel Rail Pressure", "psi", 0x23, 0, "Fueling", false, b => Ab(b) * 10.0 * KpaToPsi),
        Obd("fuelLevel", "Fuel Level", "%", 0x2F, 0, "Fueling", false, b => b.U(0) * 100.0 / 255.0),

        // ---- Temps ----
        Obd("coolant", "Coolant Temp", "F", 0x05, 0, "Temps", true, b => CToF(b.U(0) - 40.0)),
        Obd("iat", "Intake Air Temp", "F", 0x0F, 0, "Temps", true, b => CToF(b.U(0) - 40.0)),
        Obd("oil", "Oil Temp", "F", 0x5C, 0, "Temps", false, b => CToF(b.U(0) - 40.0)),
        Obd("ambient", "Ambient Air Temp", "F", 0x46, 0, "Temps", false, b => CToF(b.U(0) - 40.0)),

        // ---- Vehicle ----
        Obd("speed", "Vehicle Speed", "mph", 0x0D, 0, "Vehicle", false, b => b.U(0) * 0.621371),
        Obd("volts", "Battery Voltage", "V", 0x42, 2, "Vehicle", false, b => Ab(b) / 1000.0),
        Obd("runtime", "Engine Run Time", "s", 0x1F, 0, "Vehicle", false, b => Ab(b)),

        // ---- Subaru-only (SSM). Standard FA20DIT addresses, same across every 2015–2021 WRX ROM. ----
        Ssm("ssmDam", "Knock Learning (DAM)", "DAM", 1, 3, "Subaru (SSM)", true, b => b.U(0) / 16.0),
        Ssm("ssmAf", "A/F Sensor", "lambda", 1, 3, "Fueling (SSM)", false, b => b.U(0) / 128.0),
        Ssm("ssmInj", "Injector 1 Pulse Width", "ms", 1, 2, "Fueling (SSM)", false, b => b.U(0) * 0.256),
        Ssm("ssmMafV", "MAF Sensor Voltage", "V", 1, 2, "Subaru (SSM)", false, b => b.U(0) * 0.02),
        Ssm("ssmManRel", "Manifold Rel. Pressure", "psi", 1, 1, "Boost (SSM)", false, b => (b.U(0) - 128) * KpaToPsi),
        Ssm("ssmIntakeCam", "Intake Cam Advance (Bank 1)", "deg", 1, 1, "Subaru (SSM)", false, b => b.U(0) - 50.0),
        Ssm("ssmExhaustCam", "Exhaust Cam Retard (Bank 1)", "deg", 1, 1, "Subaru (SSM)", false, b => b.U(0) - 50.0),
        Ssm("ssmFanDuty", "Radiator Fan Duty", "%", 1, 0, "Subaru (SSM)", false, b => b.U(0)),
        Ssm("ssmFuelCorr", "Closed-Loop Fuel Correction", "%", 1, 1, "Fueling (SSM)", false, b => (b.U(0) - 128) / 1.28),

        // ECU boost control (2015–2018 WRX; addresses depend on the calibration ID, see SsmAddressBook).
        Ssm("targetBoost", "Target Boost", "psi", 2, 1, "Boost (SSM)", false, b => TargetBoostPsi((int)Ab(b))),
        Ssm("wgdc", "Wastegate Duty", "%", 2, 1, "Boost (SSM)", false, b => Ab(b) / 256.0),
        Ssm("wgdcMax", "Wastegate Duty Maximum", "%", 2, 1, "Boost (SSM)", false, b => Ab(b) / 256.0),
        Ssm("boostError", "Boost Error (target − actual)", "psi", 2, 2, "Boost (SSM)", false, b => S16(b) / 256.0 * KpaToPsi),
    };

    private static readonly Dictionary<string, LogParam> ById = All.ToDictionary(p => p.Id);

    public static LogParam? Get(string id) => ById.TryGetValue(id, out var p) ? p : null;

    /// <summary>Can this car produce this value? OBD needs the PID; SSM needs a known address.</summary>
    public static bool IsAvailable(LogParam p, IReadOnlySet<int> supportedPids, string? romId = null, string? calId = null) => p.Source switch
    {
        ParamSource.Obd o => supportedPids.Contains(o.Pid),
        ParamSource.Ssm s => SsmAddressBook.Address(romId, s.Key, calId) != null,
        // SUBUDS and mode-22 params are only ever built for an ECU that lists them, so they're available by construction.
        ParamSource.SubUds => true,
        ParamSource.Did => true,
        ParamSource.Derived d => d.Inputs.All(id => Get(id) is { } ip && IsAvailable(ip, supportedPids, romId, calId)),
        _ => false,
    };

    /// <summary>Everything available on this car, in catalog order.</summary>
    public static List<LogParam> Available(IReadOnlySet<int> supportedPids, string? romId = null, string? calId = null)
        => All.Where(p => IsAvailable(p, supportedPids, romId, calId)).ToList();

    /// <summary>
    /// The catalog parameters the user picked (by id), plus any inputs a derived pick needs (so e.g. picking
    /// "boost" also logs map + baro). Order follows the catalog. Empty if none of the ids are in the catalog —
    /// the caller then falls back to the automatic set.
    /// </summary>
    public static List<LogParam> Chosen(IReadOnlyList<LogParam> catalog, IReadOnlyCollection<string> ids)
    {
        var picked = catalog.Where(p => ids.Contains(p.Id)).ToList();
        return picked.Count == 0 ? picked : WithInputs(EthanolChannels.Complete(picked, catalog));
    }

    /// <summary>The chosen parameters plus anything they're calculated from (those get logged too).</summary>
    public static List<LogParam> WithInputs(IEnumerable<LogParam> selected)
    {
        var result = new Dictionary<string, LogParam>();
        void Add(LogParam p)
        {
            if (p.Source is ParamSource.Derived d)
                foreach (var id in d.Inputs)
                    if (Get(id) is { } ip) Add(ip);
            result[p.Id] = p;
        }
        foreach (var p in selected) Add(p);
        return result.Values.ToList();
    }
}

/// <summary>
/// Where Subaru-only values live in ECU RAM. Standard FA20DIT values share one address across every
/// 2015–2021 WRX ROM. The boost-control block moves per calibration, so those are looked up by calibration
/// ID. Addresses are 24-bit (the low 3 bytes of the RAM address). Source for the standard set and the boost
/// block: Jengacat's subaru-dit-defs FA20DIT logger (GPL-3.0). Not yet checked by RayTuned on a live ECU.
/// </summary>
public static class SsmAddressBook
{
    /// <summary>Simulator ROM ID "SIM01" (hex 53494D3031): made-up addresses the fake ECU answers.</summary>
    private const string SimRomId = "53494D3031";

    private static readonly Dictionary<string, int> Simulator = new()
    {
        ["ssmDam"] = 0x00F9, ["ssmAf"] = 0x0046, ["ssmInj"] = 0x0020, ["ssmMafV"] = 0x001D,
        ["ssmManRel"] = 0x0024, ["ssmIntakeCam"] = 0x003C, ["ssmExhaustCam"] = 0x0118,
        ["ssmFanDuty"] = 0x002F, ["ssmFuelCorr"] = 0x0009,
        ["targetBoost"] = 0xF8B3C0, ["wgdc"] = 0xF8B3C8, ["wgdcMax"] = 0xF8B3AC, ["boostError"] = 0xF8B396,
    };

    /// <summary>Standard FA20DIT SSM addresses, identical across every 2015–2021 WRX ROM.</summary>
    private static readonly Dictionary<string, int> Fa20ditStd = new()
    {
        ["ssmDam"] = 0x0000F9, ["ssmAf"] = 0x000046, ["ssmInj"] = 0x000020, ["ssmMafV"] = 0x00001D,
        ["ssmManRel"] = 0x000024, ["ssmIntakeCam"] = 0x00003C, ["ssmExhaustCam"] = 0x000118,
        ["ssmFanDuty"] = 0x00002F, ["ssmFuelCorr"] = 0x000009,
    };

    /// <summary>Offsets inside the boost-control block (traced from LF75300H).</summary>
    private static readonly Dictionary<string, int> BoostOffsets = new()
    {
        ["boostError"] = 0x00, ["wgdcMax"] = 0x16, ["targetBoost"] = 0x2A, ["wgdc"] = 0x32,
    };

    /// <summary>Start of the boost block (low 24 bits of the RAM address) per calibration ID.</summary>
    private static readonly Dictionary<string, int> BoostBlock = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LF75200S"] = 0xF8B322, ["LF75300H"] = 0xF8B396, ["LF75300S"] = 0xF8B396, ["LF75301K"] = 0xF8B396,
        ["LF79002P"] = 0xF8B9C2, ["LF79100P"] = 0xF8BA12, ["LF79101P"] = 0xF8BA12,
        ["LF9C001P"] = 0xF8C856, ["LF9C100P"] = 0xF8C856, ["LF9C101P"] = 0xF8C856,
        ["LV9N100B"] = 0xF8A770, ["LV9N101C"] = 0xF8A770, ["LV9N101F"] = 0xF8A770,
    };

    /// <summary>The calibrations whose boost block is known here.</summary>
    public static IReadOnlyCollection<string> BoostCalibrations => BoostBlock.Keys;

    /// <summary>The 24-bit address of <paramref name="key"/> on this ROM, or null if RayTuned doesn't know it.</summary>
    public static int? Address(string? romId, string key, string? calId = null)
    {
        if (romId?.ToUpperInvariant() == SimRomId)
            return Simulator.TryGetValue(key, out var sim) ? sim : null;
        if (Fa20ditStd.TryGetValue(key, out var std)) return std;
        if (calId != null && BoostBlock.TryGetValue(calId, out var block) && BoostOffsets.TryGetValue(key, out var off))
            return block + off;
        return null;
    }
}
