namespace RayTuned.Core;

/// <summary>
/// The kinds of ECU RayTuned has read and written in a real car. Everything else has only been checked against simulated
/// ECUs, and the Flash page says so. Add a kind here once it has worked on a real car, and update the table in
/// docs/supported-cars.md with it.
/// </summary>
public static class Proven
{
    /// <summary>A 2020 WRX, LF9G002T, on 23 December 2026.</summary>
    public static IReadOnlyList<RomLayout> Read { get; } = new[] { RomLayout.Wrx2_5Mb };

    /// <summary>The same car on 25 December 2026, with an OBDX Pro VX over USB: 2,536 KB in just over 3 minutes, and the ECU's checksum was right.</summary>
    public static IReadOnlyList<RomLayout> Written { get; } = new[] { RomLayout.Wrx2_5Mb };

    /// <summary>What to know before reading this kind of ECU, or null if a real one has been read.</summary>
    public static string? ReadNote(RomLayout? ecu) => ReadNote(ecu, Read);
    /// <summary>What to know before writing this kind of ECU, or null if a real one has been written.</summary>
    public static string? WriteNote(RomLayout? ecu) => WriteNote(ecu, Written);

    public static string? ReadNote(RomLayout? ecu, IReadOnlyList<RomLayout> read) =>
        ecu != null && read.Contains(ecu) ? null
        : $"Beta: RayTuned hasn't read {Kind(ecu)} in a real car yet. Reading doesn't change the program in the ECU. Please report how it goes, either way.";

    public static string? WriteNote(RomLayout? ecu, IReadOnlyList<RomLayout> written) =>
        ecu != null && written.Contains(ecu) ? null
        : $"Beta: RayTuned hasn't written to {(written.Count == 0 ? "a real car yet, on any model" : Kind(ecu) + " in a real car yet")}. It passes every check on simulated ECUs, but a car can still surprise it. " +
          "Do a test write first. Only write if you can recover the ECU another way, or can do without the car until it's fixed.";

    private static string Kind(RomLayout? ecu) => ecu == null ? "this kind of ECU" : $"this kind of ECU ({ecu.Name})";
}
