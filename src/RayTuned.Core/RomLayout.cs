using System.Text;
using System.Text.RegularExpressions;

namespace RayTuned.Core;

/// <summary>What RayTuned knows about one kind of ECU ROM: size, checksum, areas it must never change, cal ID.</summary>
public sealed class RomLayout
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Car { get; init; }
    public required int Size { get; init; }
    public required IChecksum Checksum { get; init; }
    /// <summary>Inclusive ranges that are never edited (boot code, checksum tables).</summary>
    public required (int Start, int End)[] DoNotTouch { get; init; }
    /// <summary>Where unused 0xFF space for the RayTuned signature may be taken from.</summary>
    public required (int Start, int End) SignatureArea { get; init; }
    public required Func<byte[], string?> CalId { get; init; }

    public bool TouchesProtected(int address, int length)
    {
        int last = address + length - 1;
        return DoNotTouch.Any(r => address <= r.End && r.Start <= last);
    }

    /// <summary>Start of a 4-byte-aligned run of unused (0xFF) bytes big enough for [bytes], with 16 bytes margin.</summary>
    public int? FindFreeSpace(byte[] rom, int bytes)
    {
        int bestStart = -1, bestLen = 0;
        var (lo, hi) = SignatureArea;
        int i = lo;
        while (i <= hi)
        {
            if (rom[i] == 0xFF)
            {
                int j = i;
                while (j <= hi && rom[j] == 0xFF) j++;
                if (j - i > bestLen) { bestStart = i; bestLen = j - i; }
                i = j;
            }
            else i++;
        }
        if (bestStart < 0) return null;
        int start = (bestStart + 16 + 3) / 4 * 4;
        return start + bytes + 16 <= bestStart + bestLen ? start : null;
    }

    // ---- Known layouts ----

    private static readonly Regex WrxCalId = new(@"(?<![A-Z0-9])L[FV][0-9A-Z]{6}(?![A-Z0-9])", RegexOptions.Compiled);

    /// <summary>2015–2018 WRX: FA20DIT, Hitachi SH72543R, 2 MB.</summary>
    public static readonly RomLayout Wrx2Mb = new()
    {
        Id = "wrx2mb",
        Name = "FA20DIT Hitachi, 2 MB",
        Car = "2015–2018 WRX",
        Size = 0x200000,
        Checksum = new Sum16Checksum(),
        DoNotTouch = new[] { (0x000000, 0x0060FF), (0x1FFFE0, 0x1FFFFF) },
        SignatureArea = (0x006100, 0x1FFFDF),
        CalId = rom =>
        {
            if (rom.Length <= 0x5FFFF) return null;
            var s = Encoding.Latin1.GetString(rom, 0x20000, 0x40000);
            var m = WrxCalId.Match(s);
            return m.Success ? m.Value : null;
        },
    };

    /// <summary>FR-S / BRZ / 86 2013–2020: FA20D, Denso, 1.25 MB. 0x13F600–0x13FEFF has a separate check nobody has worked out, so it's protected.</summary>
    public static readonly RomLayout Fa20dDenso = new()
    {
        Id = "fa20d",
        Name = "FA20D Denso, 1.25 MB",
        Car = "FR-S / BRZ / 86",
        Size = 0x140000,
        Checksum = new SubaruDbwChecksum(0x13F500, 0x13F5E8),
        DoNotTouch = new[] { (0x000000, 0x007FFF), (0x13F500, 0x13FFFF) },
        SignatureArea = (0x008000, 0x13F4FF),
        CalId = rom =>
        {
            if (rom.Length < 0x8008) return null;
            var s = Encoding.Latin1.GetString(rom, 0x8000, 8);
            return Regex.IsMatch(s, "^[A-Z0-9]{8}$") ? s : null;
        },
    };

    /// <summary>2019–2021 WRX: FA20DIT, Hitachi SH72544R, 2.5 MB. Same checksum rule as the 2 MB ECU, end 0x280000.</summary>
    public static readonly RomLayout Wrx2_5Mb = new()
    {
        Id = "wrx25mb",
        Name = "FA20DIT Hitachi, 2.5 MB",
        Car = "2019–2021 WRX",
        Size = 0x280000,
        Checksum = new Sum16Checksum(0x280000),
        DoNotTouch = new[] { (0x000000, 0x0060FF), (0x27FFE0, 0x27FFFF) },
        SignatureArea = (0x006100, 0x27FFDF),
        CalId = rom =>
        {
            if (rom.Length < 0x280000) return null;
            var s = Encoding.Latin1.GetString(rom, 0x20000, 0x60000);
            var m = WrxCalId.Match(s);
            return m.Success ? m.Value : null;
        },
    };

    public static readonly RomLayout[] All = { Wrx2Mb, Wrx2_5Mb, Fa20dDenso };

    public static RomLayout? For(byte[] rom) => All.FirstOrDefault(l => l.Size == rom.Length);
}
