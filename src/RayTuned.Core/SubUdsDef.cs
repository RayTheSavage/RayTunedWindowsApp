using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace RayTuned.Core;

/// <summary>One value from a SUBUDS logger definition, with its RAM address on each ECU that has it.</summary>
public sealed class SubUdsParamDef
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Units { get; init; }
    public required string Expr { get; init; }
    public required string StorageType { get; init; }
    public string? Format { get; init; }
    /// <summary>ECU ID (5-byte hex, as the SSM ROM ID / 22 F182 report it) → full 32-bit RAM address and byte length.</summary>
    public required IReadOnlyDictionary<string, (long Address, int Length)> Addresses { get; init; }
    /// <summary>The value is stored low byte first (RH850 conversions marked endian="little").</summary>
    public bool LittleEndian { get; init; }

    public bool Signed => StorageType.StartsWith("int", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Reads RomRaider SUBUDS logger definitions (Jengacat's DIT_Logger_SUBUDS.xml for the turbo WRX and
/// H4NA_Logger_SUBUDS.xml for the naturally-aspirated FR-S / BRZ / 86, both GPL-3.0) and turns the values an
/// ECU lists into loggable <see cref="LogParam"/>s. Both files share one format, so they are loaded and merged;
/// every value is keyed by ECU ID, so a WRX ECU only resolves WRX addresses and a BRZ ECU only BRZ ones. Every
/// value is read-only RAM; addresses differ per ROM. FA20DIT / H4 NA (SH725xx) addresses are written as 3 bytes
/// (0xF8CD54 means 0xFFF8CD54) and read big-endian; RH850 / MPC574xR addresses are full (0xFExxxxxx) and marked
/// endian="little". The first conversion listed is used. Nothing from the file is ever run as code — conversions
/// go through <see cref="ScalingExpr"/>.
/// </summary>
public static class SubUdsDef
{
    /// <summary>The knock corrections a tuner watches live, on by default when the car exposes them.</summary>
    /// <summary>The channels that log by default: Feedback Knock Correction (FBKC) and Fine Learning Knock
    /// Correction (FLKC). Matched by NAME, not ecuparam id — the upstream def has renumbered ids before
    /// (L04/L05 → E10/E12), and a name match keeps the knock defaults from silently dropping when it does again.</summary>
    private static bool IsDefaultOn(string name)
    {
        var s = name.ToLowerInvariant();
        return s.Contains("feedback knock") || s.Contains("fine knock") || s.Contains("fine learning knock");
    }

    /// <summary>
    /// CAL ID → stock 5-byte ECU ID fallback for Cobb-flashed ROMs whose modified ECU ID
    /// collides with sibling calibrations in DIT_Logger_SUBUDS.xml.
    /// </summary>
    private static readonly Dictionary<string, string> CalIdToStockEcuId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LF9G001T"] = "CD29B07207",
        ["LF9G002T"] = "CD29B07207",
    };

    public static List<SubUdsParamDef> Parse(Stream input)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(input, settings);
        var doc = XDocument.Load(reader);
        var result = new List<SubUdsParamDef>();
        foreach (var e in doc.Descendants("ecuparam"))
        {
            var p = ParseParam(e);
            if (p != null) result.Add(p);
        }
        return result;
    }

    public static List<SubUdsParamDef> ParseFile(string path)
    {
        using var fs = File.OpenRead(path);
        return Parse(fs);
    }

    /// <summary>Finds and parses every SUBUDS logger definition (DIT + H4NA) under any of <paramref name="folders"/>
    /// and merges them, falling back to the embedded copies. Merging is safe because params resolve by ECU ID.</summary>
    public static List<SubUdsParamDef> LoadFromFolders(IEnumerable<string> folders)
    {
        var merged = new List<SubUdsParamDef>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var file in FindSubUdsFiles(folder))
            {
                // The same logger file placed in two folders is loaded once; a DIT file and an H4NA file both load.
                if (!seenNames.Add(Path.GetFileName(file))) continue;
                try { merged.AddRange(ParseFile(file)); }
                catch { /* skip a bad file, keep the rest */ }
            }
        }
        return merged.Count > 0 ? merged : LoadEmbedded();
    }

    /// <summary>Loads and merges the DIT + H4NA SUBUDS logger definitions embedded in RayTuned.Core.</summary>
    public static List<SubUdsParamDef> LoadEmbedded()
    {
        var asm = typeof(SubUdsDef).Assembly;
        var merged = new List<SubUdsParamDef>();
        foreach (var res in new[] { "DIT_Logger_SUBUDS.xml", "H4NA_Logger_SUBUDS.xml" })
        {
            var name = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(res, StringComparison.OrdinalIgnoreCase));
            if (name == null) continue;
            using var stream = asm.GetManifestResourceStream(name);
            if (stream == null) continue;
            try { merged.AddRange(Parse(stream)); }
            catch { /* skip a bad resource, keep the other */ }
        }
        return merged;
    }

    /// <summary>
    /// Finds the SUBUDS logger definition in <paramref name="folder"/>. A plain recursive glob
    /// (<c>*SUBUDS*.xml</c>) was seen to return nothing in one long-running process even though the folder
    /// existed and the file was on disk (a rare directory-enumeration quirk) — so this does NOT rely on a single
    /// enumeration. It stats the known filename directly first (no enumeration at all, the most robust path),
    /// then falls back to scanning the folder's XML files by name with explicit options, so a Hidden/System
    /// attribute or a glob miss can't silently drop it. Returns null only when nothing SUBUDS-looking is present.
    /// </summary>
    public static string? FindSubUdsFile(string folder) => FindSubUdsFiles(folder).FirstOrDefault();

    /// <summary>Every SUBUDS logger definition in <paramref name="folder"/> (DIT and/or H4NA), robustly: it stats the
    /// known filenames directly first (no enumeration, the surest path), then scans the folder's XML by name with
    /// explicit options so a Hidden/System attribute or a glob miss can't silently drop one. De-duplicated by path.</summary>
    public static IReadOnlyList<string> FindSubUdsFiles(string folder)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string p) { if (seen.Add(p)) results.Add(p); }

        foreach (var known in new[] { "DIT_Logger_SUBUDS.xml", "H4NA_Logger_SUBUDS.xml" })
        {
            var p = Path.Combine(folder, known);
            try { if (File.Exists(p)) Add(p); } catch { /* fall through to scanning */ }
        }
        foreach (var recurse in new[] { false, true })
        {
            try
            {
                var opts = new EnumerationOptions
                {
                    RecurseSubdirectories = recurse,
                    IgnoreInaccessible = true,
                    AttributesToSkip = 0,
                    MatchCasing = MatchCasing.CaseInsensitive,
                };
                foreach (var p in Directory.EnumerateFiles(folder, "*.xml", opts))
                    if (Path.GetFileName(p).Contains("SUBUDS", StringComparison.OrdinalIgnoreCase)) Add(p);
            }
            catch { /* try the next strategy, then the next folder */ }
        }
        return results;
    }

    private static SubUdsParamDef? ParseParam(XElement e)
    {
        var id = (string?)e.Attribute("id");
        var name = (string?)e.Attribute("name");
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) return null;

        var conv = e.Descendants("conversion").FirstOrDefault();
        if (conv == null) return null;
        var storage = ((string?)conv.Attribute("storagetype") ?? "").ToLowerInvariant();
        int size = storage switch
        {
            "uint8" or "int8" => 1,
            "uint16" or "int16" => 2,
            "uint32" or "int32" or "float" => 4, // H4 NA (FR-S/BRZ/86) logs 4-byte IEEE-754 floats
            _ => 0,
        };
        if (size == 0) return null;
        var expr = (string?)conv.Attribute("expr");
        if (string.IsNullOrEmpty(expr) || !IsSafeExpr(expr)) return null;

        var addresses = new Dictionary<string, (long, int)>();
        foreach (var ecu in e.Descendants("ecu"))
        {
            var addrEl = ecu.Descendants("address").FirstOrDefault();
            if (addrEl == null) continue;
            var text = addrEl.Value.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
            if (!long.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var a)) continue;
            if (a <= 0xFFFFFF) a |= 0xFF000000L; // 3-byte form: top byte is FF on these ECUs
            int len = int.TryParse((string?)addrEl.Attribute("length"), out var l) ? l : size;
            if (len != size) continue; // a length that disagrees with the storage type: skip rather than misread
            foreach (var ecuId in ((string?)ecu.Attribute("id") ?? "").Split(',').Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0))
                addresses[ecuId] = (a, len);
        }
        if (addresses.Count == 0) return null;

        return new SubUdsParamDef
        {
            Id = id!,
            Name = name!,
            Units = (string?)conv.Attribute("units") ?? "",
            Expr = expr!,
            StorageType = storage,
            Format = (string?)conv.Attribute("format"),
            Addresses = addresses,
            LittleEndian = string.Equals((string?)conv.Attribute("endian"), "little", StringComparison.OrdinalIgnoreCase),
        };
    }

    /// <summary>The parameters <paramref name="defs"/> offer on the ECU whose ID is <paramref name="ecuId"/>.</summary>
    public static List<LogParam> ForEcu(IEnumerable<SubUdsParamDef> defs, string? ecuId, string? calId = null)
    {
        var keys = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(ecuId)) keys.Add(ecuId.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(calId) && CalIdToStockEcuId.TryGetValue(calId.Trim(), out var mapped)
            && !keys.Contains(mapped))
            keys.Add(mapped);

        if (keys.Count == 0) return new List<LogParam>();

        var result = new List<LogParam>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // merged DIT+H4NA defs: never list a param twice
        foreach (var d in defs)
        {
            foreach (var key in keys)
            {
                if (ResolveAddress(d.Addresses, key, out var ad))
                {
                    if (seenIds.Add(d.Id)) result.Add(ToParam(d, ad.Address, ad.Length));
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Finds the RAM address for this ECU. A flashed tune (Cobb and others) alters the trailing byte(s) of the
    /// SSM ROM ID to mark the ROM modified — the last byte alone, or, as seen on a Cobb-flashed LF9G002T car
    /// (stock CD29B072·07 → flashed CD29B070·87), the last byte and part of the one before it. The base
    /// calibration, and so the RAM layout SUBUDS addresses depend on, is unchanged. So after an exact miss,
    /// match on the longest run of leading hex chars (8, then 7, then 6) that points at a SINGLE address, and
    /// refuse to guess when that run spans entries with different addresses (an ambiguous match is worse than none
    /// for a knock monitor). The def already groups IDs that share RAM, so a non-ambiguous near-match is reliable.
    /// </summary>
    private static bool ResolveAddress(IReadOnlyDictionary<string, (long Address, int Length)> addresses, string key, out (long Address, int Length) ad)
    {
        if (addresses.TryGetValue(key, out ad)) return true;
        // 8 hex chars = first 4 bytes (last-byte bump), 7 = last 1.5 bytes (e.g. CD29B07207 → CD29B07087), 6 = 3-byte floor.
        foreach (int hexLen in new[] { 8, 7, 6 })
        {
            if (key.Length < hexLen) continue;
            var prefix = key[..hexLen];
            (long Address, int Length)? agreed = null;
            bool ambiguous = false;
            foreach (var kv in addresses)
            {
                if (kv.Key.Length < hexLen || kv.Key[..hexLen] != prefix) continue;
                if (agreed is null) agreed = kv.Value;
                else if (!agreed.Value.Equals(kv.Value)) { ambiguous = true; break; }
            }
            if (!ambiguous && agreed is { } v) { ad = v; return true; }
        }
        ad = default;
        return false;
    }

    private static LogParam ToParam(SubUdsParamDef d, long address, int length)
    {
        var expr = new ScalingExpr(d.Expr);
        bool little = d.LittleEndian, signed = d.Signed;
        bool isFloat = d.StorageType.Equals("float", StringComparison.OrdinalIgnoreCase);
        int decimals = d.Format?.Contains('.') == true ? d.Format.Length - d.Format.IndexOf('.') - 1 : 1;
        return new LogParam(
            id: "subuds_" + d.Id,
            name: d.Name,
            unit: d.Units,
            source: new ParamSource.SubUds(address, length),
            decimals: Math.Clamp(decimals, 0, 4),
            group: "Subaru RAM (SUBUDS)",
            defaultOn: IsDefaultOn(d.Name),
            decode: b =>
            {
                if (isFloat)
                {
                    // 4-byte IEEE-754 (H4 NA). RAM bytes are MSB-first unless the conversion is marked little;
                    // reorder into the little-endian layout BitConverter expects, then reinterpret.
                    Span<byte> le = stackalloc byte[4];
                    for (int i = 0; i < 4; i++) le[i] = b[little ? i : 3 - i];
                    float f = BitConverter.ToSingle(le);
                    return float.IsFinite(f) ? expr.Eval(f) : double.NaN;
                }
                long v = 0;
                for (int i = 0; i < length; i++) v = (v << 8) | b[little ? length - 1 - i : i];
                if (signed && v >= 1L << (8 * length - 1)) v -= 1L << (8 * length);
                return expr.Eval(v);
            });
    }

    private static bool IsSafeExpr(string expr)
    {
        try { _ = new ScalingExpr(expr); return true; } catch { return false; }
    }

    // ---- Simulator: a small SUBUDS set for the built-in fake ECU (ROM ID SIM01), so the knock values can
    // be seen and tested offline. Real cars load the addresses above from the RomRaider def. ----
    private const string SimEcuId = "53494D3031";

    private static readonly SubUdsParamDef[] SimDefs =
    {
        Sim("J01", "Engine Speed", "rpm", "x*0.25", "uint16", 0xFFF8B496, 2, "0"),
        Sim("J05", "Mass Airflow", "g/s", "x/100", "uint16", 0xFFF8B4A0, 2, "0.00"),
        Sim("J08", "Manifold Relative Pressure", "psi", "(x-128)*0.145038", "uint8", 0xFFF8B4A6, 1, "0.0"),
        Sim("J02", "Coolant Temperature", "C", "x-40", "uint8", 0xFFF8B4A4, 1, "0"),
        Sim("J15", "Throttle Position", "%", "x*100/255", "uint8", 0xFFF8B4A5, 1, "0"),
        Sim("L04", "Feedback Knock Correction", "degrees", "((x+128)%256-128)*0.3515625", "uint8", 0xFFF8A79A, 1, "0.00"),
        Sim("L05", "Fine Learning Knock Correction", "degrees", "((x+128)%256-128)*0.3515625", "uint8", 0xFFF8A7A7, 1, "0.00"),
    };

    /// <summary>What <see cref="SimulatedDrive"/> moves on top of <see cref="SimDefs"/>.</summary>
    private static readonly SubUdsParamDef[] DriveDefs =
    {
        Sim("D01", "MAF Sensor Voltage", "V", "x*0.001", "uint16", 0xFFF8B4A8, 2, "0.00"),
        Sim("D02", "Knock Learning (DAM)", "DAM", "x*0.0625", "uint8", 0xFFF8B4AA, 1, "0.00"),
        Sim("D03", "Target Boost", "psi", "x*0.1", "uint8", 0xFFF8B4AB, 1, "0.0"),
        Sim("D04", "A/F Sensor Lambda", "lambda", "x*0.0001", "uint16", 0xFFF8B4AC, 2, "0.000"),
        Sim("D05", "Short Term Fuel Trim", "%", "(x-128)/1.28", "uint8", 0xFFF8B4AE, 1, "0.0"),
        Sim("D06", "Long Term Fuel Trim", "%", "(x-128)/1.28", "uint8", 0xFFF8B4AF, 1, "0.0"),
        Sim("D07", "Target Torque", "ft-lb", "x", "uint16", 0xFFF8B4B0, 2, "0"),
        Sim("D08", "Ignition Timing", "degrees", "(x-64)*0.5", "uint8", 0xFFF8B4B2, 1, "0.0"),
        Sim("D09", "Accelerator Pedal", "%", "x*100/255", "uint8", 0xFFF8B4B3, 1, "0"),
        // Spread out, as in a real ECU, so not everything fits in the fast slots.
        Sim("D10", "Wastegate Duty (Full Resolution)", "%", "x*0.01", "uint16", 0xFFF8B600, 2, "0.0"),
        Sim("D11", "Closed Loop Target (Lambda)", "lambda", "x*0.0001", "uint16", 0xFFF8B610, 2, "0.000"),
        Sim("D12", "Fuel Rail Pressure", "psi", "x", "uint16", 0xFFF8B620, 2, "0"),
        Sim("D13", "Target Fuel Rail Pressure", "psi", "x", "uint16", 0xFFF8B630, 2, "0"),
        Sim("D14", "Injector Pulse Width (Injector 1)", "ms", "x*0.01", "uint16", 0xFFF8B640, 2, "0.00"),
        Sim("D15", "Intake Cam Advance Bank 1", "degrees", "x-50", "uint8", 0xFFF8B650, 1, "0"),
        Sim("D16", "Exhaust Cam Retard Bank 1", "degrees", "x-50", "uint8", 0xFFF8B651, 1, "0"),
        Sim("D17", "Intake Cam Target", "degrees", "((x+32768)%65536-32768)*180/65536", "uint16", 0xFFF8B660, 2, "0.0"),
        Sim("D18", "Exhaust Cam Target", "degrees", "((x+32768)%65536-32768)*180/65536", "uint16", 0xFFF8B662, 2, "0.0"),
        Sim("D19", "Intake Air Temperature", "F", "(x-40)*9/5+32", "uint8", 0xFFF8B670, 1, "0"),
        Sim("D20", "Barometric Pressure", "psia", "x*0.145038", "uint8", 0xFFF8B671, 1, "0.0"),
        Sim("D21", "Vehicle Speed", "km/h", "x", "uint8", 0xFFF8B672, 1, "0"),
    };

    /// <summary>The simulator's channels with the pretend drive running.</summary>
    public static List<LogParam> SimulatorDriveParams() => ForEcu(SimDefs.Concat(DriveDefs), SimEcuId);

    public const string SimulatorEcuId = SimEcuId;

    private static SubUdsParamDef Sim(string id, string name, string units, string expr, string storage, long addr, int len, string fmt) => new()
    {
        Id = id, Name = name, Units = units, Expr = expr, StorageType = storage, Format = fmt,
        Addresses = new Dictionary<string, (long, int)> { [SimEcuId] = (addr, len) },
    };

    /// <summary>The SUBUDS parameters the built-in simulator answers, so the feature is testable without a car.</summary>
    public static List<LogParam> SimulatorParams() => ForEcu(SimDefs, SimEcuId);

    /// <summary>Simulator RAM: address → byte, matching <see cref="SimDefs"/>. Big-endian 0xB8 0x80 = 12000 → 3000 rpm.</summary>
    public static readonly IReadOnlyDictionary<long, byte> SimulatorRam = new Dictionary<long, byte>
    {
        [0xFFF8A79A] = 0x00,                    // feedback knock: 0.00 deg
        [0xFFF8A7A7] = 0xFC,                    // fine knock learn: -4 count = -1.41 deg
        [0xFFF8B496] = 0x2E, [0xFFF8B497] = 0xE0, // engine speed: 0x2EE0 = 12000 → 3000 rpm
        [0xFFF8B4A0] = 0x04, [0xFFF8B4A1] = 0xB0, // MAF: 0x04B0 = 1200 → 12.00 g/s
        [0xFFF8B4A6] = 0xD0,                    // manifold rel: (208-128)*0.145 ≈ 11.6 psi
        [0xFFF8B4A4] = 0x82,                    // coolant: 130-40 = 90 C
        [0xFFF8B4A5] = 0x73,                    // throttle: 115*100/255 ≈ 45 %
    };
}