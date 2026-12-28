namespace RayTuned.Core;

/// <summary>
/// The cars RayTuned has read and written for real. Everything else has only been checked against simulated ECUs, and the
/// Flash page says so. It goes by the car and not only the chip: an Ascent has the 2020 WRX's chip, but other flashing code.
/// Add a line here once it has worked on a real car, and update the table in docs/supported-cars.md with it.
/// </summary>
public static class Proven
{
    /// <summary>A 2020 WRX, LF9G002T, on 23 December 2026.</summary>
    public static IReadOnlyList<CalFamily> Read { get; } = new[] { CalFamily.For("LF9G002T")! };

    /// <summary>The same car on 25 December 2026, with an OBDX Pro VX over USB: 2,536 KB in just over 3 minutes, and the ECU's checksum was right.</summary>
    public static IReadOnlyList<CalFamily> Written { get; } = new[] { CalFamily.For("LF9G002T")! };

    /// <summary>What to know before reading one of these cars, or null if a real one has been read. <paramref name="ecu"/> is for a car whose calibration isn't known.</summary>
    public static string? ReadNote(CalFamily? cars, RomLayout? ecu = null) => ReadNote(cars, ecu, Read);
    /// <summary>What to know before writing one of these cars, or null if a real one has been written.</summary>
    public static string? WriteNote(CalFamily? cars, RomLayout? ecu = null) => WriteNote(cars, ecu, Written);

    public static string? ReadNote(CalFamily? cars, RomLayout? ecu, IReadOnlyList<CalFamily> read) =>
        cars != null && read.Contains(cars) ? null
        : $"Beta: RayTuned hasn't read {Kind(cars, ecu, read)}. Reading doesn't change the program in the ECU. Please report how it goes, either way.";

    public static string? WriteNote(CalFamily? cars, RomLayout? ecu, IReadOnlyList<CalFamily> written) =>
        cars != null && written.Contains(cars) ? null
        : $"Beta: RayTuned hasn't written to {(written.Count == 0 ? "a real car yet, on any model" : Kind(cars, ecu, written))}. It passes every check on simulated ECUs, but a car can still surprise it. " +
          "Do a test write first. Only write if you can recover the ECU another way, or can do without the car until it's fixed.";

    private static string Kind(CalFamily? cars, RomLayout? ecu, IReadOnlyList<CalFamily> done) =>
        (cars?.Layout ?? ecu) is not { } l ? "this kind of ECU in a real car yet"
        : cars != null && done.Any(d => d.Layout == l) ? $"a real car of this kind yet ({cars.Cars})"   // the chip has been done, in another car
        : $"this kind of ECU ({l.Name}) in a real car yet";
}
