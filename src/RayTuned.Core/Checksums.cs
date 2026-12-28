namespace RayTuned.Core;

/// <summary>A factory checksum scheme: check it, fix it after edits, and say which bytes hold it.</summary>
public interface IChecksum
{
    bool IsValid(byte[] rom);
    void Fix(byte[] rom);
    /// <summary>Inclusive byte range holding checksum values (skipped when fingerprinting a tune).</summary>
    (int Start, int End) Area(byte[] rom);
}

/// <summary>
/// Hitachi turbo ECUs: the 16-bit big-endian words from the start of the code to the end of flash add up to 0x5AA5; one
/// correction word at end-2 makes it so. Fixed marker words must also be in place. The rule is the same for the 2 MB (end
/// 0x200000), 2.5 MB (end 0x280000) and 1.5 MB (SH7059, code from 0x8000) ECUs; only the addresses move, and the SH7059
/// has no reference words at the end. Source: Jengacat's subaru-dit-defs tools/checksum.ps1.
/// </summary>
public sealed class Sum16Checksum : IChecksum
{
    private const int Target = 0x5AA5;
    private readonly int _start, _end, _correctionAt;
    private readonly bool _bootWord;
    private readonly (int Addr, int Value)[] _markers;

    public Sum16Checksum(int end = 0x200000, int start = 0x6000, bool endReferences = true, bool bootWord = true)
    {
        _start = start;
        _end = end;
        _correctionAt = end - 2;
        _bootWord = bootWord;
        _markers = new[] { (start, 0x5555), (end - 0xE, 0xAAAA) }
            .Concat(endReferences ? new[] { (end - 0x20, 0x5AA5), (end - 0x1E, 0x5AA5) } : Array.Empty<(int, int)>()).ToArray();
    }

    private int Sum(byte[] rom, bool skipCorrection)
    {
        int s = 0;
        for (int a = _start; a < _end; a += 2)
            if (!(skipCorrection && a == _correctionAt)) s += (rom[a] << 8) | rom[a + 1];
        return s & 0xFFFF;
    }

    public bool IsValid(byte[] rom) =>
        rom.Length >= _end && Sum(rom, false) == Target &&
        _markers.All(m => Bytes.U16(rom, m.Addr) == m.Value) &&
        (!_bootWord || Bytes.U16(rom, 0x006C) == Bytes.U16(rom, 0x6010));

    public void Fix(byte[] rom) => Bytes.Put16(rom, _correctionAt, (Target - Sum(rom, true)) & 0xFFFF);

    public (int Start, int End) Area(byte[] rom) => (_correctionAt, _correctionAt + 1);
}

/// <summary>Hitachi RH850 (2022+ WRX): the 16-bit little-endian words of the whole file add up to 0x5AA5. From the checksum line in Jengacat's FA24DIT definitions.</summary>
public sealed class Sum16LittleEndianChecksum : IChecksum
{
    private const int Target = 0x5AA5;
    private readonly int _end, _correctionAt;

    public Sum16LittleEndianChecksum(int end, int correctionAt) { _end = end; _correctionAt = correctionAt; }

    private int Sum(byte[] rom)
    {
        int s = 0;
        for (int a = 0; a < _end; a += 2) s += rom[a] | (rom[a + 1] << 8);
        return s & 0xFFFF;
    }

    public bool IsValid(byte[] rom) => rom.Length >= _end && Sum(rom) == Target;

    public void Fix(byte[] rom)
    {
        int now = rom[_correctionAt] | (rom[_correctionAt + 1] << 8);
        int want = (now + Target - Sum(rom)) & 0xFFFF;
        rom[_correctionAt] = (byte)want;
        rom[_correctionAt + 1] = (byte)(want >> 8);
    }

    public (int Start, int End) Area(byte[] rom) => (_correctionAt, _correctionAt + 1);
}

/// <summary>
/// Denso, EcuFlash calls it "subarudbw". A table of 12-byte entries (start, end inclusive, value):
/// sum of the 32-bit big-endian words in [start..end] + value == 0x5AA5A55A. An unused entry (0, 0, 0x5AA5A55A)
/// ends the table. On some an "outer" entry after it covers the table itself, so it's fixed last. The entries hold the ECU's
/// own addresses, which on the MPC574xR are the file offset plus a base.
/// </summary>
public sealed class SubaruDbwChecksum : IChecksum
{
    private const uint Magic = 0x5AA5A55A;
    /// <summary>What FastECU goes through on every one of these ECUs: 17 entries, and up to 2 outer ones.</summary>
    private const int MaxEntries = 17, MaxOuter = 2;
    private readonly int _table;
    private readonly int? _outer;
    private readonly uint _base;
    private readonly Func<byte[], bool>? _outerCanBeBlank;

    /// <param name="outerCanBeBlank">Whether the factory left the outer entries of this ROM blank. On any other, a blank one is damage.</param>
    public SubaruDbwChecksum(int tableAddress, int? outerAddress, uint cpuBase = 0, Func<byte[], bool>? outerCanBeBlank = null)
    {
        _outerCanBeBlank = outerCanBeBlank;
        _table = tableAddress;
        _outer = outerAddress;
        _base = cpuBase;
    }

    /// <summary>One entry. Start and End are file offsets (End inclusive).</summary>
    public sealed record Entry(int At, uint Start, uint End, uint Value, bool Ok);

    private static uint Sum(byte[] r, uint s, uint e)
    {
        uint t = 0;
        for (long i = s; i + 3 <= e; i += 4) t += Bytes.U32(r, (int)i);
        return t;
    }

    private Entry Read(byte[] r, int at)
    {
        uint s = Bytes.U32(r, at) - _base, e = Bytes.U32(r, at + 4) - _base, v = Bytes.U32(r, at + 8);
        bool inBounds = s < e && e < r.Length && (e + 1 - s) % 4 == 0;
        return new Entry(at, s, e, v, inBounds && Sum(r, s, e) + v == Magic);
    }

    public List<Entry> Entries(byte[] r)
    {
        var list = new List<Entry>();
        for (int off = _table, n = 0; n < MaxEntries && off + 12 <= r.Length; n++, off += 12)
        {
            if (Unused(r, off)) break;
            list.Add(Read(r, off));
        }
        return list.Concat(Outer(r)).ToList();
    }

    private static bool Unused(byte[] r, int at) => Bytes.U32(r, at) == 0 && Bytes.U32(r, at + 4) == 0 && Bytes.U32(r, at + 8) == Magic;

    /// <summary>The entries that cover the table itself. The first is always there, but on the ROMs the factory left it blank on; the second only counts if it's filled in.</summary>
    private List<Entry> Outer(byte[] r)
    {
        var list = new List<Entry>();
        if (_outer is int o)
            for (int i = 0; i < MaxOuter && o + 12 * (i + 1) <= r.Length; i++)
            {
                bool blank = Bytes.U32(r, o + 12 * i) == 0xFFFFFFFF;
                if (i == 0 ? !blank || _outerCanBeBlank?.Invoke(r) != true : !blank && !Unused(r, o + 12 * i)) list.Add(Read(r, o + 12 * i));
            }
        return list;
    }

    public bool IsValid(byte[] rom)
    {
        var l = Entries(rom);
        return l.Count > 0 && l.All(x => x.Ok);
    }

    public void Fix(byte[] rom)
    {
        foreach (var x in Entries(rom)) if (_outer == null || x.At < _outer) FixOne(rom, x);
        foreach (var x in Outer(rom)) FixOne(rom, x);   // after the table they cover
    }

    private static void FixOne(byte[] rom, Entry x)
    {
        if (x.Start < x.End && x.End < rom.Length) Bytes.Put32(rom, x.At + 8, Magic - Sum(rom, x.Start, x.End));
    }

    public (int Start, int End) Area(byte[] rom)
    {
        var last = Entries(rom).Max(x => x.At);
        return (_table, last + 11);
    }
}
