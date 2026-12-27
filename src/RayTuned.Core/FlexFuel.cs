using System.Buffers.Binary;

namespace RayTuned.Core;

/// <summary>Where the ethanol content comes from. The numbers are the ones our code in the ROM uses.</summary>
public enum EthanolInput
{
    Can,
    LeftTumbleValve,
    RightTumbleValve,
    RearO2,
    /// <summary>The leak check's pressure sensor on the fuel tank vent, on a BRZ, FR-S or 86.</summary>
    EvapPressure,
}

/// <summary>A box that puts the ethanol content on the car's CAN bus: what its message looks like.</summary>
/// <param name="Id">The message's ID.</param>
/// <param name="Byte">The byte with the ethanol content, from 0.</param>
/// <param name="PercentPerCount">What one count of that byte is worth.</param>
/// <param name="PercentAtZero">The ethanol content when that byte is 0.</param>
/// <param name="StatusByte">The byte that says whether the sensor is all right, or null if there's none.</param>
/// <param name="StatusGood">What that byte is when it is.</param>
public sealed record CanBox(int Id, int Byte = 0, double PercentPerCount = 1, double PercentAtZero = 0, int? StatusByte = null, int StatusGood = 0)
{
    /// <summary>Zeitronix ECA-2 CAN, and Total Racing Products' kit for MHD and EcuTek, which sends the same.</summary>
    public static readonly CanBox Zeitronix = new(0x0EC, StatusByte: 7);
    /// <summary>Total Racing Products Mission Control.</summary>
    public static readonly CanBox MissionControl = new(0x0E1, StatusByte: 7);
}

/// <summary>What there is to set for flex fuel, besides its tables.</summary>
/// <param name="LowVolts">What a sensor on a wire puts out at 0% ethanol.</param>
/// <param name="HighVolts">What it puts out at 100%.</param>
/// <param name="Start">The ethanol content, in %, where the ethanol map starts to mix in.</param>
/// <param name="Full">From here on it's the ethanol map alone.</param>
/// <param name="Limit">Above this it goes back to the map the driver picked. The fuel amount still follows the ethanol.</param>
public sealed record FlexSettings(EthanolInput Input, CanBox Box, double LowVolts = 0.5, double HighVolts = 4.5, int Start = 10, int Full = 30, int Limit = 35)
{
    /// <summary>Where the ethanol content comes from, in a few words.</summary>
    public string From => Input switch
    {
        EthanolInput.LeftTumbleValve => $"left tumble valve wire, {LowVolts:0.##} to {HighVolts:0.##} V",
        EthanolInput.RightTumbleValve => $"right tumble valve wire, {LowVolts:0.##} to {HighVolts:0.##} V",
        EthanolInput.RearO2 => $"rear O2 wire, {LowVolts:0.##} to {HighVolts:0.##} V",
        EthanolInput.EvapPressure => $"EVAP pressure wire, {LowVolts:0.##} to {HighVolts:0.##} V",
        _ => $"CAN {Box.Id:X3}",
    };
    public string Summary => FormattableString.Invariant($"{From}; mixes from {Start}% to {Full}%, up to {Limit}%");

    /// <summary>How they come.</summary>
    public static readonly FlexSettings Usual = new(EthanolInput.Can, CanBox.Zeitronix);
    /// <summary>About as much ethanol as the factory fuel system can feed, going by COBB's guide for this car. The limit comes a little above it, so a sensor that reads slightly high doesn't end it.</summary>
    public const int FactoryFuelSystem = 35;

    /// <summary>IDs one of the 2015–2021 WRX ECUs sends or listens for itself, and the ones a scan tool uses. A box on one of them would mix up the ECU.</summary>
    private static readonly HashSet<int> Taken = new()
    {
        0x0D0, 0x0D1, 0x0D2, 0x0D3, 0x0D4, 0x140, 0x141, 0x142, 0x144, 0x148, 0x149, 0x152, 0x15A, 0x161, 0x162, 0x188, 0x280, 0x282, 0x360, 0x361, 0x362, 0x368, 0x370, 0x372, 0x3D1,
        0x410, 0x411, 0x412, 0x420, 0x421, 0x422, 0x501, 0x512, 0x513, 0x514, 0x550, 0x600, 0x601, 0x620, 0x660, 0x6FC,
    };

    /// <summary>The ones a BRZ, FR-S or 86 ECU uses that a WRX's doesn't.</summary>
    private static readonly HashSet<int> TakenOnABrz = new() { 0x14A, 0x3D7, 0x4C1, 0x63B };
    internal static string IdTaken(int id) => $"The car uses CAN ID {id:X3} itself. Set the box to another one.";
    internal bool TakenThere => Input == EthanolInput.Can && TakenOnABrz.Contains(Box.Id);

    /// <summary>What's wrong with these, in a sentence, or null if they can be used. <see cref="MapSwitching.ProblemWith"/> also goes by the car.</summary>
    public string? Problem()
    {
        if (Input == EthanolInput.Can)
        {
            if (Box.Id is < 1 or > 0x7FF) return "The CAN ID has to be from 001 to 7FF.";
            if (Box.Id >= 0x700 || Taken.Contains(Box.Id)) return IdTaken(Box.Id);
            if (Box.Byte is < 0 or > 7 || Box.StatusByte is < 0 or > 7) return "A CAN message has bytes 0 to 7.";
            if (Box.StatusByte == Box.Byte) return "The ethanol content and the sensor check can't be in the same byte.";
            if (Box.StatusGood is < 0 or > 255) return "A byte holds a number from 0 to 255.";
            if (!(Box.PercentPerCount is >= 0.1 and <= 5) || !(Box.PercentAtZero is >= -100 and <= 100)) return "One count has to be worth 0.1% to 5%, and a 0 has to mean -100% to 100%.";
        }
        else
        {
            if (!(LowVolts is >= 0 and <= 5) || !(HighVolts is >= 0 and <= 5)) return "The voltages have to be from 0 to 5.";
            if (HighVolts - LowVolts < 1.995) return "100% ethanol has to be at least 2 V above 0%.";
        }
        if (Start is < 0 or > 95) return "The ethanol map can start to mix in from 0% to 95%.";
        if (Full > 100 || Full - Start < 5) return "The ethanol map has to be alone at least 5% above where it starts to mix in, and by 100%.";
        if (Limit > 100 || Limit < Full) return "The highest ethanol content can't be lower than where the ethanol map is alone, or over 100%.";
        return null;
    }

    // ------------------------------------------------------------ as our code keeps them

    /// <summary>How long the block is.</summary>
    internal const int Length = 80;
    private const int InputAt = 4, StartAt = 14, WidthAt = 16, LimitAt = 18, LowAt = 24, PerVoltAt = 26, PerCountAt = 34, AtZeroAt = 36, ByteAt = 40, StatusAt = 42, GoodAt = 44, LeastAt = 50;
    /// <summary>Two parts of the block are tables: the ethanol content until there's a reading, and the fuel for each 8% of ethanol.</summary>
    internal const int FirstAt = 6, FuelAt = 52, FuelRows = 14;
    /// <summary>Where a box's ID is. On a BRZ, FR-S or 86 it's in the ECU's own list of messages too.</summary>
    internal const int IdAt = 32;
    private const int NoStatus = 0xFFFF;

    private static int U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16BigEndian(b[at..]);
    private static int Percent(double p) => (int)Math.Round(p * 256);

    /// <summary>Puts them in the block at the start of <paramref name="b"/>. The tables and what's never set stay as they are.</summary>
    internal void Write(Span<byte> b)
    {
        static void Put(Span<byte> b, int at, double v) => BinaryPrimitives.WriteUInt16BigEndian(b[at..], (ushort)Math.Clamp(v, 0, 65535));
        Put(b, InputAt, (int)Input);
        Put(b, StartAt, Percent(Start));
        Put(b, WidthAt, 65536 * 256 / (Percent(Full) - Percent(Start)) + 1);
        Put(b, LimitAt, Percent(Limit));
        double low = Math.Round(LowVolts, 2);      // hundredths of a volt come back out as they went in
        Put(b, LowAt, Math.Round(low / 5 * 65536));
        Put(b, PerVoltAt, Math.Round(25600 * 5 / (Math.Round(HighVolts, 2) - low)));
        Put(b, IdAt, Box.Id);
        Put(b, PerCountAt, Percent(Box.PercentPerCount));
        BinaryPrimitives.WriteInt16BigEndian(b[AtZeroAt..], (short)Percent(Box.PercentAtZero));
        Put(b, ByteAt, Box.Byte);
        Put(b, StatusAt, Box.StatusByte ?? NoStatus);
        Put(b, GoodAt, Box.StatusGood);
        Put(b, LeastAt, Math.Max(Box.Byte, Box.StatusByte ?? 0) + 1);
    }

    /// <summary>What's in the block at the start of <paramref name="b"/>, or null if RayTuned wouldn't write it like that.</summary>
    internal static FlexSettings? Read(ReadOnlySpan<byte> b)
    {
        double low = Math.Round(U16(b, LowAt) * 5 / 65536.0, 2), perVolt = U16(b, PerVoltAt), width = U16(b, WidthAt);
        if (perVolt == 0 || width == 0) return null;
        int start = (int)Math.Round(U16(b, StartAt) / 256.0), status = U16(b, StatusAt);
        var box = new CanBox(U16(b, IdAt), U16(b, ByteAt), U16(b, PerCountAt) / 256.0, BinaryPrimitives.ReadInt16BigEndian(b[AtZeroAt..]) / 256.0, status == NoStatus ? null : status, U16(b, GoodAt));
        var s = new FlexSettings((EthanolInput)U16(b, InputAt), box, low, Math.Round(low + 128000 / perVolt, 2), start, start + (int)Math.Round(65536 / (width - 0.5)), (int)Math.Round(U16(b, LimitAt) / 256.0));
        if (!Enum.IsDefined(s.Input) || s.Problem() != null) return null;
        var again = b[..Length].ToArray();
        s.Write(again);
        return b[..Length].SequenceEqual(again) ? s : null;
    }
}
