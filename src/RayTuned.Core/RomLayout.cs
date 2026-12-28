using System.Text;
using System.Text.RegularExpressions;

namespace RayTuned.Core;

/// <summary>How an ECU is read and written. Each way is one of FastECU's.</summary>
public enum EcuMethod
{
    /// <summary>Not yet: files can be opened, edited and saved, but the car isn't read or written.</summary>
    None,
    /// <summary>Hitachi SH7059, SH72543R and SH72544R: <see cref="SubaruFlasher"/>.</summary>
    Hitachi,
    /// <summary>Denso SH72531 and MPC574xR, through the program already in the ECU: <see cref="DensoFlasher"/>.</summary>
    DensoKernel,
    /// <summary>Denso SH7058, through a small program that's sent to the ECU first: <see cref="DensoSh7058Flasher"/>.</summary>
    DensoUpload,
}

/// <summary>What RayTuned knows about one kind of ECU ROM: size, checksum, areas it must never change, cal ID.</summary>
public sealed class RomLayout
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Car { get; init; }
    public required int Size { get; init; }
    public required EcuMethod Method { get; init; }
    /// <summary>First address that's written. The boot area below it is never touched, so a failed write can be tried again.</summary>
    public required int CodeStart { get; init; }
    /// <summary>Bytes written, from <see cref="CodeStart"/>.</summary>
    public required int CodeLength { get; init; }
    /// <summary>What the ECU's own address is above the file offset. 0 on every ECU but the MPC574xR ones.</summary>
    public uint CpuBase { get; init; }
    public required IChecksum Checksum { get; init; }
    /// <summary>Inclusive ranges that are never edited (boot code, checksum tables).</summary>
    public required (int Start, int End)[] DoNotTouch { get; init; }
    public required Func<byte[], string?> CalId { get; init; }

    public string SizeText => Size switch { 0x100000 => "1 MB", 0x140000 => "1.25 MB", 0x180000 => "1.5 MB", 0x184000 => "1.52 MB", 0x200000 => "2 MB", 0x280000 => "2.5 MB", 0x3E4000 => "3.89 MB", _ => "3.94 MB" };

    public bool TouchesProtected(int address, int length)
    {
        int last = address + length - 1;
        return DoNotTouch.Any(r => address <= r.End && r.Start <= last);
    }

    // ---- Finding the calibration ID ----

    /// <summary>
    /// The last character can be a small letter (every 2019 WRX: "LF9D010h"), and capitals matter: LF9C000B and
    /// LF9C000b are two different calibrations. Compare calibration IDs exactly. The Ascent, Legacy XT and Outback XT have
    /// more behind theirs: "LT8F101C00G", where the definitions have the first 8, or the engine's name with nothing between
    /// ("LT8DA00A2.4 TURBO").
    /// </summary>
    private static readonly Regex HitachiCalId = new(
        @"(?<![A-Za-z0-9])(?:(?:L[FVHGT]|AF|AV)[0-9A-Z]{5}[0-9A-Za-z](?![A-Za-z0-9])|L(?:T8|G7)[0-9A-Z]{4}[0-9A-Za-z](?:[0-9]{2}[A-Z](?![A-Za-z0-9])|(?=2\.4 TURBO)))", RegexOptions.Compiled);

    /// <summary>The first ID of a family RayTuned knows; if there's none, the first that looks like a WRX one.</summary>
    private static string? FindHitachi(byte[] rom, int from, int to)
    {
        if (rom.Length < to) return null;
        var s = Encoding.Latin1.GetString(rom, from, to - from);
        string? looksRight = null;
        foreach (Match m in HitachiCalId.Matches(s))
        {
            if (CalFamily.For(m.Value) != null) return m.Value;
            if (m.Value[1] is 'F' or 'V' && m.Value[0] == 'L') looksRight ??= m.Value;
        }
        return looksRight;
    }

    /// <summary>A 2022+ one: "LHBHB10B00G" in the ROM, where the definitions have its first 8 characters.</summary>
    private static readonly Regex Rh850CalId = new(@"(?<![A-Za-z0-9])LHB[0-9A-Z]{4}[0-9A-Za-z](?:[0-9A-Z]{3})?(?![A-Za-z0-9])", RegexOptions.Compiled);

    /// <summary>A Denso ID at a fixed address: 8 characters, or 11 on some MPC574xR ROMs ("XF2L710e00G"). Small letters count here too.</summary>
    private static string? DensoAt(byte[] rom, int address, bool canBeLong)
    {
        if (rom.Length < address + 12) return null;
        static bool Is(byte b) => b is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z';
        int n = 0;
        while (n < 12 && Is(rom[address + n])) n++;
        if (n < 8 || rom[address] is < (byte)'A' or > (byte)'Z') return null;
        return Encoding.Latin1.GetString(rom, address, canBeLong && n == 11 ? 11 : 8);
    }

    // ---- Known layouts ----

    /// <summary>2014–2018 turbo cars: Hitachi SH72543R, 2 MB.</summary>
    public static readonly RomLayout Wrx2Mb = new()
    {
        Id = "wrx2mb",
        Name = "Hitachi SH72543R, 2 MB",
        Car = "a 2014–2018 turbo Subaru, such as the 2015–2018 WRX",
        Size = 0x200000,
        Method = EcuMethod.Hitachi,
        CodeStart = 0x6000,
        CodeLength = 0x1FA000,
        Checksum = new Sum16Checksum(),
        DoNotTouch = new[] { (0x000000, 0x0060FF), (0x1FFFE0, 0x1FFFFF) },
        CalId = rom => FindHitachi(rom, 0x20000, 0x60000),
    };

    /// <summary>2019–2021 WRX and Levorg, 2019–2022 Ascent, 2020–2022 Legacy and Outback XT: Hitachi SH72544R, 2.5 MB. Same checksum rule as the 2 MB ECU.</summary>
    public static readonly RomLayout Wrx2_5Mb = new()
    {
        Id = "wrx25mb",
        Name = "Hitachi SH72544R, 2.5 MB",
        Car = "a 2019–2022 turbo Subaru, such as the 2019–2021 WRX",
        Size = 0x280000,
        Method = EcuMethod.Hitachi,
        CodeStart = 0x6000,
        CodeLength = 0x27A000,
        Checksum = new Sum16Checksum(0x280000),
        DoNotTouch = new[] { (0x000000, 0x0060FF), (0x27FFE0, 0x27FFFF) },
        CalId = rom => FindHitachi(rom, 0x20000, 0x80000),
    };

    /// <summary>2013–2015 Forester XT: Hitachi SH7059, 1.5 MB. The code starts at 0x8000 and there are no reference words at the end.</summary>
    public static readonly RomLayout Sh7059 = new()
    {
        Id = "sh7059",
        Name = "Hitachi SH7059, 1.5 MB",
        Car = "a 2013–2015 Forester XT",
        Size = 0x180000,
        Method = EcuMethod.Hitachi,
        CodeStart = 0x8000,
        CodeLength = 0x178000,
        Checksum = new Sum16Checksum(0x180000, 0x8000, endReferences: false, bootWord: false),
        DoNotTouch = new[] { (0x000000, 0x0080FF), (0x17FFE0, 0x17FFFF) },
        CalId = rom => FindHitachi(rom, 0x10000, 0x60000),
    };

    /// <summary>
    /// 2013–2020 FR-S / BRZ / 86 and the other non-turbo cars with a Denso SH72531, 1.25 MB. 0x13F600–0x13FEFF has a
    /// separate check nobody has worked out, so it's protected.
    /// </summary>
    public static readonly RomLayout Sh72531 = new()
    {
        Id = "fa20d",
        Name = "Denso SH72531, 1.25 MB",
        Car = "a 2013–2020 FR-S, BRZ or 86, or another 2013–2020 non-turbo Subaru",
        Size = 0x140000,
        Method = EcuMethod.DensoKernel,
        CodeStart = 0x8000,
        CodeLength = 0x137F00,
        Checksum = new SubaruDbwChecksum(0x13F500, 0x13F5E8),
        DoNotTouch = new[] { (0x000000, 0x007FFF), (0x13F500, 0x13FFFF) },
        CalId = rom => DensoAt(rom, 0x8000, false),
    };

    /// <summary>2011–2016 non-turbo Impreza, XV / Crosstrek and Forester: Denso SH7058, 1 MB. The calibration ID is in the boot area.</summary>
    public static readonly RomLayout Sh7058 = new()
    {
        Id = "sh7058",
        Name = "Denso SH7058, 1 MB",
        Car = "a 2011–2016 non-turbo Impreza, XV, Crosstrek or Forester",
        Size = 0x100000,
        Method = EcuMethod.DensoUpload,
        CodeStart = 0x8000,
        CodeLength = 0xF8000,
        Checksum = new SubaruDbwChecksum(0xFFB80, null),
        DoNotTouch = new[] { (0x000000, 0x007FFF), (0xFFB80, 0xFFFFF) },
        CalId = rom => DensoAt(rom, 0x2004, false),
    };

    private const uint MpcBase = 0x08F9C000;

    /// <summary>2017–2021 non-turbo cars with a Denso MPC5743R, 1.5 MB.</summary>
    public static readonly RomLayout Mpc5743 = new()
    {
        Id = "mpc5743",
        Name = "Denso MPC5743R, 1.5 MB",
        Car = "a 2017–2021 non-turbo Impreza, XV, Crosstrek or Forester",
        Size = 0x184000,
        Method = EcuMethod.DensoKernel,
        CodeStart = 0x10000,
        CodeLength = 0x173F00,
        CpuBase = MpcBase,
        Checksum = new SubaruDbwChecksum(0x183E00, 0x183EE0, MpcBase),
        DoNotTouch = new[] { (0x000000, 0x00FFFF), (0x183E00, 0x183FFF) },
        CalId = rom => DensoAt(rom, 0x16040, false),
    };

    /// <summary>
    /// The MPC5746R calibrations whose factory ROMs have no outer checksum: every 2022+ BRZ and GR86, and a 2020 Legacy. The
    /// definitions have no table for one on just these.
    /// </summary>
    private static readonly string[] NoOuter = { "XF2", "ZF2", "ZSU", "XE1J301" };

    /// <summary>2019–2021 non-turbo cars and the 2022+ BRZ / GR86: Denso MPC5746R, 4 MB.</summary>
    public static readonly RomLayout Mpc5746 = new()
    {
        Id = "mpc5746",
        Name = "Denso MPC5746R, 4 MB",
        Car = "a 2019–2021 non-turbo Subaru or a 2022+ BRZ or GR86",
        Size = 0x3E4000,
        Method = EcuMethod.DensoKernel,
        CodeStart = 0x10000,
        CodeLength = 0x3D3F00,
        CpuBase = MpcBase,
        Checksum = new SubaruDbwChecksum(0x3E3E00, 0x3E3EE0, MpcBase, rom => DensoAt(rom, 0x1C040, true) is { } cal && NoOuter.Any(p => cal.StartsWith(p, StringComparison.Ordinal))),
        DoNotTouch = new[] { (0x000000, 0x00FFFF), (0x3E3E00, 0x3E3FFF) },
        CalId = rom => DensoAt(rom, 0x1C040, true),
    };

    /// <summary>2022+ WRX and 2023+ Ascent, Legacy and Outback XT: Hitachi RH850, 4 MB without its boot block. Files only; the car isn't read or written yet.</summary>
    public static readonly RomLayout Rh850 = new()
    {
        Id = "rh850",
        Name = "Hitachi RH850, 4 MB",
        Car = "a 2022+ WRX or another 2023+ turbo Subaru",
        Size = 0x3F0000,
        Method = EcuMethod.None,
        CodeStart = 0,
        CodeLength = 0x3F0000,
        Checksum = new Sum16LittleEndianChecksum(0x3F0000, 0x3EFF7E),
        DoNotTouch = new[] { (0x3EFF00, 0x3EFFFF) },
        CalId = rom => rom.Length >= 0x20000 && Rh850CalId.Match(Encoding.Latin1.GetString(rom, 0x1000, 0x1F000)) is { Success: true } m ? m.Value : null,
    };

    public static readonly RomLayout[] All = { Wrx2Mb, Wrx2_5Mb, Sh7059, Sh72531, Sh7058, Mpc5743, Mpc5746, Rh850 };

    public static RomLayout? For(byte[] rom) => All.FirstOrDefault(l => l.Size == rom.Length);
}

/// <summary>
/// A group of calibrations: which ECU they run on, which cars have them, and whether RayTuned writes to those cars. This
/// is the only list of supported cars; everything that depends on the calibration asks it. From Jengacat's
/// subaru-dit-defs and subaru-h4na-defs.
/// </summary>
/// <param name="Loader">
/// The version of the factory flashing code in the ECU's boot area, which takes the write. The ROM names the one it needs at
/// 0x6010. Cars with the same chip can have a different one: 0x0506 in the 2019–2021 WRX, 0x0604 in the Ascent, and 0x0605 in the
/// Legacy XT and Outback XT, which doesn't answer the way RayTuned writes. Null: not checked.
/// </param>
/// <param name="NotYet">Why RayTuned doesn't write to these cars, for another reason than their age.</param>
public sealed record CalFamily(string Cars, RomLayout Layout, string[] Prefixes, bool Is2022OrNewer = false, int? Loader = null, string? NotYet = null)
{
    public const string NoWrite2022 = "RayTuned doesn't write to 2022 and newer cars yet.";
    public const string NoWriteLegacyXt = "RayTuned doesn't write to the Legacy XT and Outback XT yet. Their ECU has to be written a different way than a WRX's.";

    public bool CanRead => Layout.Method != EcuMethod.None;
    public bool CanWrite => CanRead && NoWrite == null;
    /// <summary>Why RayTuned won't write to these cars, or null.</summary>
    public string? NoWrite => Is2022OrNewer ? NoWrite2022 : NotYet;

    public static readonly IReadOnlyList<CalFamily> All = new CalFamily[]
    {
        new("2014–2018 WRX, WRX S4, Forester XT, Levorg, Legacy and Outback turbo", RomLayout.Wrx2Mb,
            new[] { "LF73", "LF75", "LF76", "LF77", "LF78", "LF79", "LF9B", "LF9C", "LV9H", "LV9N", "LV3C", "AV9D" }),
        new("2019–2021 WRX and 2019–2020 Levorg", RomLayout.Wrx2_5Mb, new[] { "LF9D", "LF9F", "LF9G", "LF9J", "LF9K", "LF9L" }),
        new("2019–2021 Ascent", RomLayout.Wrx2_5Mb, new[] { "LT8D", "LT8F", "LT8H" }, Loader: 0x0604),
        new("2020–2021 Legacy XT and Outback XT", RomLayout.Wrx2_5Mb, new[] { "LG7D", "LG7F" }, Loader: 0x0605, NotYet: NoWriteLegacyXt),
        new("2022 Ascent, Legacy XT and Outback XT", RomLayout.Wrx2_5Mb, new[] { "LT8J", "LG7G" }, Is2022OrNewer: true),
        new("2013–2015 Forester XT", RomLayout.Sh7059, new[] { "AF56", "AF5G", "AF6A", "LF61", "LF6A", "LF7B" }),
        new("2013–2020 BRZ, FR-S and 86", RomLayout.Sh72531, new[] { "ZA1" }),
        new("2013–2020 Impreza, XV, Crosstrek, Forester, Legacy and Outback (non-turbo)", RomLayout.Sh72531, new[] { "EA1", "EB4", "EM2" }),
        new("2011–2016 Impreza, XV, Crosstrek and Forester (non-turbo)", RomLayout.Sh7058, new[] { "EP5" }),
        new("2017–2021 Impreza, XV, Crosstrek and Forester (non-turbo)", RomLayout.Mpc5743, new[] { "EH3", "XH3", "XS1" }),
        new("2019–2021 Impreza, XV, Crosstrek, Forester and Legacy (non-turbo)", RomLayout.Mpc5746, new[] { "XE1", "XHV" }),
        new("2022+ BRZ and GR86", RomLayout.Mpc5746, new[] { "XF2", "ZF2", "ZSU" }, Is2022OrNewer: true),
        new("2022+ WRX, 2023+ Ascent, Legacy XT and Outback XT", RomLayout.Rh850, new[] { "LHB" }, Is2022OrNewer: true),
    };

    /// <summary>The family a calibration ID belongs to, or null for one RayTuned doesn't know. IDs have 8 or 11 characters.</summary>
    public static CalFamily? For(string? calId) =>
        calId?.Trim() is { Length: >= 8 and <= 16 } c ? All.FirstOrDefault(f => f.Prefixes.Any(p => c.StartsWith(p, StringComparison.Ordinal))) : null;

    /// <summary>
    /// True if two calibration IDs name the same calibration. Capitals matter. An ECU can report an 11-character ID
    /// ("XF2L710e00G") cut to its first 8, so one that starts with the other counts as the same.
    /// </summary>
    public static bool SameId(string a, string b)
    {
        a = a.Trim(); b = b.Trim();
        if (a.Length > b.Length) (a, b) = (b, a);
        return a.Length == b.Length ? string.Equals(a, b, StringComparison.Ordinal) : a.Length >= 8 && b.StartsWith(a, StringComparison.Ordinal);
    }
}
