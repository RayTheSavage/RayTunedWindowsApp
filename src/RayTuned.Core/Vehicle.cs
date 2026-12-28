namespace RayTuned.Core;

/// <summary>
/// Car families told apart by VIN. Logging and trouble codes use standard OBD-II, so they work on any car. What can be read,
/// edited and written depends on the ECU's calibration, not on this: see <see cref="CalFamily"/>.
/// </summary>
public enum Platform
{
    /// <summary>2015–2018 Subaru WRX (FA20DIT), 2 MB ECU.</summary>
    WrxVa,
    /// <summary>2019–2021 Subaru WRX (FA20DIT), 2.5 MB ECU.</summary>
    WrxVaLate,
    /// <summary>2015–2021 Subaru WRX STI (EJ257). Logging and codes.</summary>
    WrxStiVa,
    /// <summary>2022–2026 Subaru WRX (FA24DIT). Logging, codes and editing files; the car isn't read or written yet.</summary>
    WrxVb,
    /// <summary>2013–2020 Subaru BRZ / Scion FR-S / Toyota 86 (FA20D), 1.25 MB Denso ECU.</summary>
    BrzGen1,
    /// <summary>2022+ Subaru BRZ / Toyota GR86 (FA24D). Can be read; not written yet.</summary>
    BrzGen2,
    /// <summary>Any other Subaru; <see cref="Vehicle.Name"/> has the model where the VIN gives it away.</summary>
    OtherSubaru,
    Other,
    Unknown,
}

public static class PlatformInfo
{
    /// <summary>Any Subaru.</summary>
    public static bool IsSubaru(this Platform p) =>
        p is Platform.WrxVa or Platform.WrxVaLate or Platform.WrxStiVa or Platform.WrxVb or Platform.BrzGen1 or Platform.BrzGen2 or Platform.OtherSubaru;
}

/// <summary>The car RayTuned detected, e.g. "2020 Subaru WRX".</summary>
public sealed record Vehicle(Platform Platform, int? Year, string Name);

/// <summary>
/// Works out the car from its VIN.
///   positions 1-3   maker (JF1/JF2 = Subaru Japan, 4S3/4S4 = Subaru USA)
///   positions 4-5   model line (VA = WRX/STI 2015-21, VB = WRX 2022+, ZC/ZN = BRZ/FR-S/86, ZD = BRZ 2022+, others below)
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

    /// <summary>The other model lines RayTuned can say the name of. Impreza and Crosstrek share theirs: a crossover's VIN starts JF2.</summary>
    private static string? Model(string line, bool crossover) => line switch
    {
        "SH" or "SJ" or "SK" or "SL" => "Forester",
        "GP" or "GT" => crossover ? "XV / Crosstrek" : "Impreza",
        "GJ" or "GK" => "Impreza",
        "BM" or "BN" or "BW" => "Legacy",
        "BR" or "BS" or "BT" => "Outback",
        "WM" => "Ascent",
        "VM" => "Levorg",
        _ => null,
    };

    public static Vehicle Detect(string? vin)
    {
        if (vin == null || vin.Length != 17 || Obd2.IsFiller(vin)) return new Vehicle(Platform.Unknown, null, "Unknown vehicle");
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
        if (subaru && (line == "ZC" || (line == "ZN" && year is null or <= 2021)))
            return new Vehicle(Platform.BrzGen1, year, line == "ZC" ? $"{yp}Subaru BRZ" : $"{yp}Scion FR-S / Toyota 86");
        if (subaru && line is "ZD" or "ZN")
            return new Vehicle(Platform.BrzGen2, year, line == "ZD" ? $"{yp}Subaru BRZ" : $"{yp}Toyota GR86");
        if (subaru)
            return new Vehicle(Platform.OtherSubaru, year, $"{yp}Subaru {Model(line, v.StartsWith("JF2"))}".TrimEnd());
        return new Vehicle(Platform.Other, year, $"{yp}vehicle (VIN {v.Substring(0, 3)})");
    }
}
