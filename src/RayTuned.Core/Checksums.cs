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
/// FA20DIT Hitachi (2015–2021 WRX): the 16-bit big-endian words from 0x6000 to the end of flash add up to
/// 0x5AA5; one correction word at end-2 makes it so. Fixed marker words must also be in place. The rule is
/// the same for the 2 MB (end 0x200000, correction 0x1FFFFE) and 2.5 MB (end 0x280000, correction 0x27FFFE)
/// ECUs — only the end and the marker addresses move. Source: Jengacat's subaru-dit-defs tools/checksum.ps1.
/// </summary>
public sealed class Sum16Checksum : IChecksum
{
    private const int Start = 0x6000, Target = 0x5AA5;
    private readonly int _end, _correctionAt;
    private readonly (int Addr, int Value)[] _markers;
    private static readonly (int A, int B)[] EqualWords = { (0x006C, 0x6010) };

    /// <summary>end = 0x200000 (2 MB) or 0x280000 (2.5 MB).</summary>
    public Sum16Checksum(int end = 0x200000)
    {
        _end = end;
        _correctionAt = end - 2;
        _markers = new[] { (0x6000, 0x5555), (end - 0xE, 0xAAAA), (end - 0x20, 0x5AA5), (end - 0x1E, 0x5AA5) };
    }

    private int Sum(byte[] rom, bool skipCorrection)
    {
        int s = 0;
        for (int a = Start; a < _end; a += 2)
            if (!(skipCorrection && a == _correctionAt)) s += (rom[a] << 8) | rom[a + 1];
        return s & 0xFFFF;
    }

    public bool IsValid(byte[] rom) =>
        rom.Length >= _end && Sum(rom, false) == Target &&
        _markers.All(m => Bytes.U16(rom, m.Addr) == m.Value) &&
        EqualWords.All(w => Bytes.U16(rom, w.A) == Bytes.U16(rom, w.B));

    public void Fix(byte[] rom) => Bytes.Put16(rom, _correctionAt, (Target - Sum(rom, true)) & 0xFFFF);

    public (int Start, int End) Area(byte[] rom) => (_correctionAt, _correctionAt + 1);
}

/// <summary>
/// FR-S / BRZ / 86 (Denso), EcuFlash calls it "subarudbw". A table of 12-byte entries (start, end inclusive, value):
/// sum of the 32-bit big-endian words in [start..end] + value == 0x5AA5A55A. An unused entry (0, 0, 0x5AA5A55A)
/// ends the table. An "outer" entry after it covers the table itself, so it's fixed last.
/// </summary>
public sealed class SubaruDbwChecksum : IChecksum
{
    private const uint Magic = 0x5AA5A55A;
    private readonly int _table;
    private readonly int? _outer;

    public SubaruDbwChecksum(int tableAddress, int? outerAddress)
    {
        _table = tableAddress;
        _outer = outerAddress;
    }

    public sealed record Entry(int At, uint Start, uint End, uint Value, bool Ok);

    private static uint Sum(byte[] r, uint s, uint e)
    {
        uint t = 0;
        for (long i = s; i + 3 <= e; i += 4) t += Bytes.U32(r, (int)i);
        return t;
    }

    private static Entry Read(byte[] r, int at)
    {
        uint s = Bytes.U32(r, at), e = Bytes.U32(r, at + 4), v = Bytes.U32(r, at + 8);
        bool inBounds = s < e && e < r.Length && (e + 1 - s) % 4 == 0;
        return new Entry(at, s, e, v, inBounds && Sum(r, s, e) + v == Magic);
    }

    public List<Entry> Entries(byte[] r)
    {
        var list = new List<Entry>();
        for (int off = _table, n = 0; n < 64 && off + 12 <= r.Length; n++, off += 12)
        {
            if (Bytes.U32(r, off) == 0 && Bytes.U32(r, off + 4) == 0 && Bytes.U32(r, off + 8) == Magic) break;
            list.Add(Read(r, off));
        }
        if (_outer is int o && o + 12 <= r.Length) list.Add(Read(r, o));
        return list;
    }

    public bool IsValid(byte[] rom)
    {
        var l = Entries(rom);
        return l.Count > 0 && l.All(x => x.Ok);
    }

    public void Fix(byte[] rom)
    {
        foreach (var x in Entries(rom))
            if (x.At != _outer && x.Start < x.End && x.End < rom.Length)
                Bytes.Put32(rom, x.At + 8, Magic - Sum(rom, x.Start, x.End));
        if (_outer is int o)
            Bytes.Put32(rom, o + 8, Magic - Sum(rom, Bytes.U32(rom, o), Bytes.U32(rom, o + 4)));
    }

    public (int Start, int End) Area(byte[] rom)
    {
        int count = Entries(rom).Count - (_outer != null ? 1 : 0);
        return (_table, Math.Max(_outer is int o ? o + 11 : 0, _table + 12 * count + 11));
    }
}
