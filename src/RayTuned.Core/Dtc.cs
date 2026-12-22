namespace RayTuned.Core;

/// <summary>Where a trouble code was found: currently set, not-yet-confirmed, or kept across clears.</summary>
public enum DtcKind { Stored, Pending, Permanent }

/// <summary>One diagnostic trouble code, e.g. P0171, with a plain-language description.</summary>
public sealed record Dtc(string Code, DtcKind Kind)
{
    /// <summary>A human description from the built-in catalog, or a generic one worked out from the code.</summary>
    public string Description => DtcCatalog.Describe(Code);

    public string KindLabel => Kind switch
    {
        DtcKind.Pending => "Pending",
        DtcKind.Permanent => "Permanent",
        _ => "Stored",
    };
}

/// <summary>The codes read, and the kinds the ECU gave no answer for.</summary>
public sealed record DtcScan(IReadOnlyList<Dtc> Codes, IReadOnlyList<DtcKind> NotAnswered);

/// <summary>
/// Reads and clears OBD-II diagnostic trouble codes — the standard CAN services that work on any car, no
/// definition needed. Mode 03 (stored / confirmed), 07 (pending), 0A (permanent) to read; mode 04 to clear.
/// Read-only until <see cref="ClearAsync"/> is called, which is only ever from an explicit user action.
/// </summary>
public static class TroubleCodes
{
    /// <summary>Reads stored, pending and permanent codes. Throws if the ECU doesn't answer any of them, so silence
    /// is never shown as "no codes".</summary>
    public static async Task<IReadOnlyList<Dtc>> ReadAllAsync(EcuClient ecu, CancellationToken ct = default) =>
        (await ScanAsync(ecu, ct).ConfigureAwait(false)).Codes;

    /// <summary>Like <see cref="ReadAllAsync"/>, and also says which kinds the ECU didn't answer.</summary>
    public static async Task<DtcScan> ScanAsync(EcuClient ecu, CancellationToken ct = default)
    {
        var all = new List<Dtc>();
        var missing = new List<DtcKind>();
        foreach (var (mode, sid, kind) in new[] { (0x03, 0x43, DtcKind.Stored), (0x07, 0x47, DtcKind.Pending), (0x0A, 0x4A, DtcKind.Permanent) })
        {
            if (await ReadModeAsync(ecu, mode, sid, kind, ct).ConfigureAwait(false) is { } codes) all.AddRange(codes);
            else missing.Add(kind);
        }
        if (missing.Count == 3) throw new IsoTpException("The ECU didn't answer. Is the ignition on?");
        return new DtcScan(all, missing);
    }

    /// <summary>Clears stored codes and the check-engine light (OBD-II mode 04). Returns true if the ECU
    /// acknowledged. Permanent codes (mode 0A) only clear once the fault no longer occurs — that's by design.</summary>
    public static async Task<bool> ClearAsync(EcuClient ecu, CancellationToken ct = default)
    {
        byte[] resp;
        try { resp = await ecu.RequestAsync(CanBytes.Of(0x04), 2000, ct: ct).ConfigureAwait(false); }
        catch { return false; }
        return resp.Length >= 1 && resp.U(0) == 0x44;
    }

    private static async Task<List<Dtc>?> ReadModeAsync(EcuClient ecu, int mode, int respSid, DtcKind kind, CancellationToken ct)
    {
        byte[] resp;
        try { resp = await ecu.RequestAsync(CanBytes.Of(mode), 1000, ct: ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
        return resp.Length > 0 && resp.U(0) == respSid ? ParseDtcs(resp, respSid, kind) : null;
    }

    /// <summary>
    /// Parses a mode 03/07/0A response into codes. On CAN the response is SID, then a DTC count, then two bytes
    /// per code — but some ECUs omit the count and send pairs straight. The data after the SID is an odd length
    /// exactly when a count byte is present (pairs are always even), so that tells the two apart. 00 00 pairs
    /// are padding and dropped.
    /// </summary>
    public static List<Dtc> ParseDtcs(byte[] resp, int respSid, DtcKind kind)
    {
        var outList = new List<Dtc>();
        if (resp.Length < 1 || resp.U(0) != respSid) return outList;
        var data = resp[1..];
        if (data.Length % 2 == 1) data = data[1..]; // drop the leading DTC-count byte
        var seen = new HashSet<string>();
        for (int i = 0; i + 1 < data.Length; i += 2)
        {
            int hi = data.U(i), lo = data.U(i + 1);
            if (hi == 0 && lo == 0) continue;
            var code = DecodeDtc(hi, lo);
            if (seen.Add(code)) outList.Add(new Dtc(code, kind));
        }
        return outList;
    }

    /// <summary>Turns two raw DTC bytes into text like "P0171" (SAE J2012 encoding).</summary>
    public static string DecodeDtc(int hi, int lo)
    {
        char letter = (hi >> 6) switch { 0 => 'P', 1 => 'C', 2 => 'B', _ => 'U' };
        int d1 = (hi >> 4) & 0x3;
        int d2 = hi & 0xF;
        int d3 = (lo >> 4) & 0xF;
        int d4 = lo & 0xF;
        return $"{letter}{d1}{d2:X}{d3:X}{d4:X}";
    }
}

/// <summary>A small built-in catalog of common codes (WRX-relevant first), with a sensible generic fallback.</summary>
public static class DtcCatalog
{
    public static string Describe(string code)
    {
        if (Known.TryGetValue(code, out var d)) return d;

        // Misfire family: P0301..P0312 is "cylinder N misfire".
        if (code.Length == 5 && code.StartsWith("P03") && int.TryParse(code.AsSpan(3), out int cyl) && cyl is >= 1 and <= 12)
            return $"Cylinder {cyl} misfire detected";

        char cat = code.Length > 0 ? code[0] : 'P';
        bool mfr = code.Length >= 2 && code[1] == '1'; // x1xxx = manufacturer-specific range
        string area = cat switch
        {
            'P' => "Powertrain (engine / transmission)",
            'C' => "Chassis",
            'B' => "Body",
            'U' => "Network / communication",
            _ => "Unknown",
        };
        return mfr ? $"{area} — manufacturer-specific code" : $"{area} — generic code";
    }

    private static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>
    {
        ["P0011"] = "Intake camshaft timing over-advanced (bank 1) — AVCS",
        ["P0014"] = "Exhaust camshaft timing over-advanced (bank 1) — AVCS",
        ["P0021"] = "Intake camshaft timing over-advanced (bank 2) — AVCS",
        ["P0026"] = "Intake valve control solenoid range/performance",
        ["P0028"] = "Exhaust valve control solenoid range/performance",
        ["P0030"] = "O2 sensor heater control circuit (bank 1 sensor 1)",
        ["P0087"] = "Fuel rail / system pressure too low",
        ["P0088"] = "Fuel rail / system pressure too high",
        ["P0101"] = "Mass air flow (MAF) sensor range/performance",
        ["P0102"] = "Mass air flow (MAF) sensor circuit low",
        ["P0106"] = "MAP / barometric pressure sensor range/performance",
        ["P0107"] = "MAP sensor circuit low",
        ["P0128"] = "Coolant thermostat below regulating temperature",
        ["P0171"] = "System too lean (bank 1)",
        ["P0172"] = "System too rich (bank 1)",
        ["P0244"] = "Wastegate solenoid A range/performance",
        ["P0245"] = "Wastegate solenoid A circuit low",
        ["P0299"] = "Turbo/supercharger underboost",
        ["P0300"] = "Random / multiple cylinder misfire detected",
        ["P0325"] = "Knock sensor 1 circuit (bank 1)",
        ["P0328"] = "Knock sensor 1 circuit high (bank 1)",
        ["P0335"] = "Crankshaft position sensor circuit",
        ["P0340"] = "Camshaft position sensor circuit (bank 1)",
        ["P0420"] = "Catalyst system efficiency below threshold (bank 1)",
        ["P0442"] = "EVAP system small leak detected",
        ["P0455"] = "EVAP system large leak detected",
        ["P0456"] = "EVAP system very small leak detected",
        ["P0638"] = "Throttle actuator control range/performance (bank 1)",
        ["P0700"] = "Transmission control system (request MIL)",
        ["P1086"] = "Oil control valve — manufacturer-specific (Subaru AVCS)",
        ["P2096"] = "Post-catalyst fuel trim system too lean (bank 1)",
        ["P2101"] = "Throttle actuator control motor circuit range/performance",
        ["P2135"] = "Throttle/pedal position sensor A/B voltage correlation",
    };
}
