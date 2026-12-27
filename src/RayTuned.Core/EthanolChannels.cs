namespace RayTuned.Core;

/// <summary>What flex fuel says about its sensor.</summary>
public enum EthanolStatus
{
    /// <summary>No good reading since the engine started. The number is the last one the ECU remembers, or 10%.</summary>
    Waiting,
    Good,
    /// <summary>The reading went away. The number and the fuel stay as they were, and the engine goes back to the map the driver picked.</summary>
    Lost,
    /// <summary>Good, but more ethanol than the tune allows: the fuel follows it, the ethanol map isn't used.</summary>
    OverLimit,
}

/// <summary>
/// The six values our flex fuel code keeps for a logger, one byte each. They're at the same address in every WRX and Forester program that can have
/// it, and in six places of the ECU's logging list that are empty in the factory ROMs. A BRZ, FR-S or 86 has them at an address of its own, and says
/// by a mark in the ROM whether they're there. They're only right while the engine runs.
/// </summary>
public static class EthanolChannels
{
    /// <summary>Where they are in RAM, and their first place in the logging list.</summary>
    public const long Ram = 0xFFF95048;
    /// <summary>Where they are in a BRZ, FR-S or 86.</summary>
    public const long BrzRam = 0xFFF8FFB6;
    public const int Place = 0x330;
    public const int Count = 6;

    /// <summary>Our code sleeps below this engine speed.</summary>
    public const double AwakeRpm = 500;

    public const string Group = "Flex fuel", ContentId = "flex_ethanol", StatusId = "flex_status";

    /// <summary>The names end up in the log, and the phone app uses the same ones. None may contain "fuel correction": on a 2020 WRX that's the short-term trim.</summary>
    public static readonly IReadOnlyList<LogParam> All = At(Ram);
    private static readonly IReadOnlyList<LogParam> OnABrz = At(BrzRam);
    /// <summary>The ones of this car.</summary>
    public static IReadOnlyList<LogParam> For(MapSwitching car) => car.Turbo ? All : OnABrz;

    private static LogParam[] At(long ram)
    {
        // A byte that can't be right gives no value: before the first start they can be anything.
        LogParam One(string id, string name, string unit, int at, bool on, double add, double times, int most, int decimals = 0) =>
            new(id, name, unit, new ParamSource.SubUds(ram + at, 1), decimals, Group, on, b => b[0] <= most ? b[0] * times + add : double.NaN);
        return new[]
        {
            One(ContentId, "Ethanol Content", "%", 0, true, 0, 1, 100),
            One(StatusId, "Ethanol Sensor Status", "0-3", 1, true, 0, 1, 3),
            One("flex_mix", "Ethanol Map Mix", "%", 2, true, 0, 1, 100),
            One("flex_volts", "Ethanol Sensor Voltage", "V", 3, false, 0, 5 / 256.0, 255, 2),
            One("flex_fuel", "Ethanol Fuel Added", "%", 4, true, -100, 1, 255),
            One("flex_slot", "Ethanol CAN Slot", "0-3", 5, false, 0, 1, 3),   // a BRZ has only one, and says 1 while it hears the box
        };
    }

    public static bool Is(LogParam p) => p.Group == Group;

    /// <summary>The status in a word or two, or null if it isn't one.</summary>
    public static string? Word(double status) => status switch { 0 => "waiting", 1 => "good", 2 => "lost", 3 => "over limit", _ => null };

    /// <summary>
    /// Asks the ECU whether its ROM has flex fuel. Without it, the ECU answers FF for all six places. That has to be asked first,
    /// because the RAM answers either way, with numbers that mean nothing. The calibration ID can't tell: a tune with flex fuel keeps it.
    /// </summary>
    public static async Task<bool> AreInAsync(EcuClient ecu, MapSwitching car, CancellationToken ct = default)
    {
        if (!car.Turbo) return await MarkIsThereAsync(ecu, car, ct).ConfigureAwait(false);
        async Task<byte[]?> Ask(int place)
        {
            try { return await Ssm.ReadAddressesAsync(ecu, new[] { place }, ct: ct).ConfigureAwait(false); }
            catch when (!ct.IsCancellationRequested) { return await Ssm.ReadAddressesAsync(ecu, new[] { place }, ct: ct).ConfigureAwait(false); }   // one lost message doesn't settle it
        }
        var got = new byte[Count];
        try
        {
            for (int i = 0; i < Count; i++)
            {
                if (await Ask(Place + i).ConfigureAwait(false) is not { } one) return false;
                got[i] = one[0];
            }
            if (got.All(b => b == 0xFF)) return false;
            // With the engine running they also have to make sense.
            bool sense = got[0] <= 100 && got[1] <= 3 && got[2] <= 100 && got[5] <= 3;
            return sense || await Obd2.ReadPidsAsync(ecu, new[] { 0x0C }, ct).ConfigureAwait(false) is var m && m.TryGetValue(0x0C, out var r) && (r.U(0) * 256 + r.U(1)) / 4.0 < AwakeRpm;
        }
        catch when (!ct.IsCancellationRequested) { return false; }
    }

    /// <summary>A BRZ, FR-S or 86 with flex fuel lets anyone read the start of its settings. Without it the ECU refuses, because the rest of the ROM needs an unlock.</summary>
    private static async Task<bool> MarkIsThereAsync(EcuClient ecu, MapSwitching car, CancellationToken ct)
    {
        var (at, mark) = car.FlexMark;
        var ask = new byte[] { 0x23, 0x14, (byte)(at >> 24), (byte)(at >> 16), (byte)(at >> 8), (byte)at, (byte)mark.Length };
        for (int tries = 0; tries < 2; tries++)   // one lost message doesn't settle it
        {
            try { return await ecu.RequestAsync(ask, 1000, ct: ct).ConfigureAwait(false) is { } got && got.Length == 1 + mark.Length && got[0] == 0x63 && got.AsSpan(1).SequenceEqual(mark); }
            catch when (!ct.IsCancellationRequested) { }
        }
        return false;
    }

    /// <summary>
    /// The chosen channels plus what they mean nothing without: the ethanol content its status, and all of them the engine speed,
    /// because the numbers are only right while the engine runs.
    /// </summary>
    public static IEnumerable<LogParam> Complete(IReadOnlyList<LogParam> chosen, IReadOnlyList<LogParam> catalog)
    {
        if (!chosen.Any(Is)) return chosen;
        var need = new List<LogParam>();
        if (chosen.Any(p => p.Id == ContentId) && catalog.FirstOrDefault(p => p.Id == StatusId) is { } status) need.Add(status);
        if (ChannelMap.ForParams(chosen).Col("rpm") < 0 && ChannelMap.ForParams(catalog).Col("rpm") is >= 0 and var rpm) need.Add(catalog[rpm]);
        return need.All(chosen.Contains) ? chosen : catalog.Where(p => chosen.Contains(p) || need.Contains(p));
    }
}
