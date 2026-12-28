using System.IO;
using System.Reflection;

namespace RayTuned.Core;

/// <summary>How a car was found in the SUBUDS logger files, or why it wasn't.</summary>
public enum EcuMatchKind
{
    /// <summary>Not in the files.</summary>
    None,
    /// <summary>The files list this ECU ID.</summary>
    Exact,
    /// <summary>A tune changed the ECU ID, or the ECU didn't give one. The calibration ID says which it is.</summary>
    Calibration,
    /// <summary>A tune changed the ECU ID, and every ID it can have been uses the same addresses.</summary>
    SameAddresses,
    /// <summary>A tune changed the ECU ID, and the IDs it can have been don't agree, so nothing is used.</summary>
    Unsure,
}

/// <summary>The ID to look a car up by in the logger files. No ID: standard OBD-II is all that's safe.</summary>
public readonly record struct EcuMatch(EcuMatchKind Kind, string? EcuId)
{
    public bool Found => EcuId != null;

    /// <summary>What the user should know about it. Empty for an exact match.</summary>
    public string Note => Kind switch
    {
        EcuMatchKind.Calibration => "matched by calibration",
        EcuMatchKind.SameAddresses => "matched by similar ID",
        _ => "",
    };

    /// <summary>The same in full, for a tooltip.</summary>
    public string Explain => Kind switch
    {
        EcuMatchKind.Exact => "Reading the ECU's own values (SUBUDS).",
        EcuMatchKind.Calibration => $"Reading the ECU's own values (SUBUDS). This ECU's ID isn't one the logger definitions list, most likely because a tune changed it, so RayTuned went by the calibration. Its stock ID is {EcuId}.",
        EcuMatchKind.SameAddresses => "Reading the ECU's own values (SUBUDS). A tune changed this ECU's ID. Every stock ID it can have been keeps its values in the same places.",
        EcuMatchKind.Unsure => "Reading standard OBD-II values. A tune changed this ECU's ID, and RayTuned can't be sure where its own values are, so knock and some other channels are missing.",
        _ => "Reading standard OBD-II values. No logger definition matches this ECU, so knock and some other channels are missing.",
    };

    /// <summary>One short sentence for the live screen when only standard values can be read. It shares a line with the buttons.</summary>
    public string WhyStandard => Kind == EcuMatchKind.Unsure
        ? "A tune changed this ECU's ID, so knock isn't available."
        : "No logger definition matches this ECU, so knock isn't available.";

    /// <summary>
    /// Finds the car in <paramref name="defs"/>. A wrong match would log another calibration's addresses and show wrong knock or timing
    /// without any sign of it, so a similar ID alone is never enough:
    /// a stock ID that isn't listed matches nothing, and a tuned one needs its calibration.
    /// </summary>
    public static EcuMatch Find(IEnumerable<SubUdsParamDef> defs, string? ecuId, string? calId)
    {
        var all = defs as IReadOnlyList<SubUdsParamDef> ?? defs.ToList();
        bool Listed(string x) => all.Any(d => d.Addresses.ContainsKey(x));

        var id = ecuId?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(id)) id = null;
        if (id != null && Listed(id)) return new(EcuMatchKind.Exact, id);

        bool tuned = id != null && IsTuned(id);
        if (id != null && !tuned) return new(EcuMatchKind.None, null);

        var known = calId == null ? null : EcuIds.ForCalibration(calId.Trim());
        if (known is { Length: > 0 })
        {
            // The first three bytes stay the same in a tune. If they differ, the ID and the calibration aren't from the same ROM.
            bool fits = id == null || id[..6] == known[..6];
            if (fits && Listed(known)) return new(EcuMatchKind.Calibration, known);
            return new(tuned ? EcuMatchKind.Unsure : EcuMatchKind.None, null);
        }
        if (!tuned) return new(EcuMatchKind.None, null);
        if (known == null) return new(EcuMatchKind.Unsure, null); // not a calibration the files are known to cover, so its ID may not be there

        // Covered, but which ID is its own isn't known. All it can be have to use the same addresses.
        var a = id![..7];
        var b = Raised(id)[..7];
        bool Near(string x) => x.Length == 10 && (x.StartsWith(a, StringComparison.Ordinal) || x.StartsWith(b, StringComparison.Ordinal));
        var near = all.SelectMany(d => d.Addresses.Keys).Where(Near).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        bool complete = near.Count > 0 && EcuIds.All.Where(Near).All(near.Contains); // an older file can lack the right one
        bool same = complete && all.All(d =>
        {
            bool has = d.Addresses.TryGetValue(near[0], out var first);
            return near.All(x => d.Addresses.TryGetValue(x, out var other) == has && other == first);
        });
        return same ? new(EcuMatchKind.SameAddresses, near[0]) : new(EcuMatchKind.Unsure, null);
    }

    /// <summary>Every stock ID in the logger files ends in 07. A tune sets the top bit of that byte (one car seen: CD29B07107 became CD29B07087).</summary>
    private static bool IsTuned(string id) => id.Length == 10 && int.TryParse(id[8..], System.Globalization.NumberStyles.HexNumber, null, out var last) && last >= 0x80;

    /// <summary>The ID with 80 added to its last two bytes, which undoes the change seen on that car.</summary>
    private static string Raised(string id) =>
        int.TryParse(id[6..], System.Globalization.NumberStyles.HexNumber, null, out var v) ? id[..6] + ((v + 0x80) & 0xFFFF).ToString("X4") : id;
}

/// <summary>The stock ECU ID of each calibration (Data/ecu-ids.csv).</summary>
public static class EcuIds
{
    // Capitals matter: LF9C000A and LF9C000a are two calibrations.
    private static readonly Dictionary<string, string> ByCal = new(StringComparer.Ordinal);
    // The other way round. An ID two calibrations share would say nothing about which it is, so that's null.
    private static readonly Dictionary<string, string?> ById = new(StringComparer.Ordinal);
    /// <summary>Every ID the table has.</summary>
    public static IReadOnlySet<string> All { get; }

    static EcuIds()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ecu-ids.csv")
                      ?? throw new InvalidOperationException("ecu-ids.csv is missing from the build");
        using var r = new StreamReader(s);
        var all = new HashSet<string>(StringComparer.Ordinal);
        while (r.ReadLine() is string line)
        {
            if (line.StartsWith('#') || line.IndexOf(',') is var comma && comma < 0) continue;
            var (cal, id) = (line[..comma].Trim(), line[(comma + 1)..].Trim());
            if (cal.Length > 0) ByCal[cal] = id;
            if (id.Length > 0) all.Add(id);
            if (cal.Length > 0 && id.Length > 0) ById[id] = ById.TryGetValue(id, out var other) && other != cal ? null : cal;
        }
        All = all;
    }

    /// <summary>The calibration's ECU ID, "" when the logger files cover it but its ID isn't known, or null.</summary>
    public static string? ForCalibration(string calId) => ByCal.GetValueOrDefault(calId);

    /// <summary>The calibration a stock ECU ID belongs to, or null. Only the exact ID counts: a tune changes it, and a similar one can be another car's.</summary>
    public static string? CalibrationOf(string? ecuId) => ecuId == null ? null : ById.GetValueOrDefault(ecuId.Trim().ToUpperInvariant());
    public static IReadOnlyDictionary<string, string> Calibrations => ByCal;
}
