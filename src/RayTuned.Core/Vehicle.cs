namespace RayTuned.Core;

/// <summary>
/// Car families RayTuned knows about, and what it can do on each. Ported from the phone app so the desktop
/// identifies the same cars the same way. Logging and trouble codes use standard OBD-II, so they work on any
/// car; tuning (ROM backup, tune editing, flashing) is Subaru-only and, for now, WRX-only.
/// </summary>
public enum Platform
{
    /// <summary>2015–2018 Subaru WRX (FA20DIT), 2 MB ECU. Full support.</summary>
    WrxVa,
    /// <summary>2019–2021 Subaru WRX (FA20DIT), 2.5 MB ECU. Backup works; writing is in bench testing.</summary>
    WrxVaLate,
    /// <summary>2015–2021 Subaru WRX STI (EJ257). Logging and codes; tuning planned.</summary>
    WrxStiVa,
    /// <summary>2022–2026 Subaru WRX (FA24DIT). Logging, codes and the table viewer; ECU read/write not yet.</summary>
    WrxVb,
    OtherSubaru,
    Other,
    Unknown,
}

public static class PlatformInfo
{
    public static string Family(this Platform p) => p switch
    {
        Platform.WrxVa => "2015–2018 Subaru WRX (FA20DIT)",
        Platform.WrxVaLate => "2019–2021 Subaru WRX (FA20DIT)",
        Platform.WrxStiVa => "2015–2021 Subaru WRX STI (EJ257)",
        Platform.WrxVb => "2022–2026 Subaru WRX (FA24DIT)",
        Platform.OtherSubaru => "Subaru",
        Platform.Other => "Other vehicle",
        _ => "Unknown vehicle",
    };

    public static string SupportNote(this Platform p) => p switch
    {
        Platform.WrxVa => "Full support: logging, codes, and tuning as it's released.",
        Platform.WrxVaLate => "Full support: logging, codes, ROM backup, tune editing and writing (2.5 MB ECU).",
        Platform.WrxStiVa => "Logging and codes. STI tuning is planned for later.",
        Platform.WrxVb => "Logging (OBD-II plus Subaru values), codes and the table viewer. Reading or writing this ECU isn't possible yet.",
        Platform.OtherSubaru => "Logging and codes. This model isn't supported for tuning.",
        Platform.Other => "Logging and codes (standard OBD-II). RayTuned tuning is Subaru-only.",
        _ => "Couldn't read the VIN, so the car can't be identified. Logging and codes still work.",
    };

    /// <summary>RayTuned tuning (ROM backup, tune editing, flashing) is being built for this car.</summary>
    public static bool Tuning(this Platform p) => p is Platform.WrxVa or Platform.WrxVaLate;

    /// <summary>Any Subaru, tuned by RayTuned or not.</summary>
    public static bool IsSubaru(this Platform p) =>
        p is Platform.WrxVa or Platform.WrxVaLate or Platform.WrxStiVa or Platform.WrxVb or Platform.OtherSubaru;
}

/// <summary>The car RayTuned detected, e.g. "2020 Subaru WRX".</summary>
public sealed record Vehicle(Platform Platform, int? Year, string Name)
{
    public bool TuningSupported => Platform.Tuning();
}

/// <summary>
/// Works out the car from its VIN.
///   positions 1-3   maker (JF1/JF2 = Subaru Japan, 4S3/4S4 = Subaru USA)
///   positions 4-5   model line (VA = WRX/STI 2015-21, VB = WRX 2022+)
///   position 6      VA: 1 = WRX, 2 = STI
///   position 10     model year
/// </summary>
public static class VehicleDetector
{
    private static readonly Dictionary<char, int> Years = new()
    {
        ['A'] = 2010, ['B'] = 2011, ['C'] = 2012, ['D'] = 2013, ['E'] = 2014, ['F'] = 2015, ['G'] = 2016,
        ['H'] = 2017, ['J'] = 2018, ['K'] = 2019, ['L'] = 2020, ['M'] = 2021, ['N'] = 2022, ['P'] = 2023,
        ['R'] = 2024, ['S'] = 2025, ['T'] = 2026, ['V'] = 2027,
    };

    public static Vehicle Detect(string? vin)
    {
        if (vin == null || vin.Length != 17) return new Vehicle(Platform.Unknown, null, "Unknown vehicle");
        var v = vin.ToUpperInvariant();
        int? year = Years.TryGetValue(v[9], out var y) ? y : null;
        string yp = year is int yy ? $"{yy} " : "";
        bool subaru = v.StartsWith("JF1") || v.StartsWith("JF2") || v.StartsWith("4S3") || v.StartsWith("4S4");
        string line = v.Substring(3, 2);

        if (subaru && line == "VA" && v[5] == '1' && year is >= 2015 and <= 2018)
            return new Vehicle(Platform.WrxVa, year, $"{yp}Subaru WRX");
        if (subaru && line == "VA" && v[5] == '1' && year is >= 2019 and <= 2021)
            return new Vehicle(Platform.WrxVaLate, year, $"{yp}Subaru WRX");
        if (subaru && line == "VA" && v[5] == '2' && year is >= 2015 and <= 2021)
            return new Vehicle(Platform.WrxStiVa, year, $"{yp}Subaru WRX STI");
        if (subaru && line == "VB")
            return new Vehicle(Platform.WrxVb, year, $"{yp}Subaru WRX");
        if (subaru)
            return new Vehicle(Platform.OtherSubaru, year, $"{yp}Subaru");
        return new Vehicle(Platform.Other, year, $"{yp}vehicle (VIN {v.Substring(0, 3)})");
    }
}
