using System.Text;

namespace RayTuned.Core;

/// <summary>
/// The RayTuned signature stored in unused space inside a tune. It records the factory ROM it came from, a
/// fingerprint of the finished tune, and the original bytes of every change, so the factory ROM can always be
/// rebuilt and edits by other tools are noticed. Same format as the Android app and the web editor (format 1).
///
/// Layout (big-endian): "RAYTUNES", u16 format, u32 total length, then
///   str baseRomId, 32 bytes base SHA-256, 32 bytes tuned SHA-256, u64 created (unix seconds), str appVersion,
///   u16 n + n × (str featureId, u16 version), u16 n + n × (u32 address, u32 length, original bytes),
/// and a CRC-32 of everything before it. str = u8 length + ASCII.
/// </summary>
public sealed record RayTuneBlock
{
    public const int FormatVersion = 1;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("RAYTUNES");
    private const int Header = 8 + 2 + 4;
    private const int MinLength = Header + 1 + 32 + 32 + 8 + 1 + 2 + 2 + 4;

    public required string BaseRomId { get; init; }
    public required byte[] BaseSha256 { get; init; }
    public required byte[] TunedSha256 { get; init; }
    public required long Created { get; init; }
    public required string AppVersion { get; init; }
    public List<(string Id, int Version)> Features { get; init; } = new();
    public List<(int Address, byte[] Original)> Restore { get; init; } = new();
    public int Version { get; init; } = FormatVersion;

    public sealed record Located(int Offset, int Length, RayTuneBlock? Block, string? Error)
    {
        public (int Start, int End) Range => (Offset, Offset + Length - 1);
    }

    /// <summary>The first signature in the ROM (searched on 4-byte boundaries), or null if there is none.</summary>
    public static Located? Find(byte[] rom)
    {
        for (int i = 0; i <= rom.Length - 8; i += 4)
        {
            bool ok = true;
            for (int k = 0; k < 8; k++) if (rom[i + k] != Magic[k]) { ok = false; break; }
            if (ok) return DecodeAt(rom, i);
        }
        return null;
    }

    public static Located DecodeAt(byte[] rom, int offset)
    {
        Located Damaged(string why, int length = 8) => new(offset, length, null, why);
        if (rom.Length - offset < MinLength) return Damaged("The RayTuned signature is cut off.");
        int version = Bytes.U16(rom, offset + 8);
        long length = Bytes.U32(rom, offset + 10);
        if (length < MinLength || length > rom.Length - offset) return Damaged("The RayTuned signature has a bad length.");
        int len = (int)length;
        if (version > FormatVersion) return Damaged("This tune was made by a newer version of RayTuned.", len);
        if (Bytes.Crc32(rom, offset, offset + len - 4) != Bytes.U32(rom, offset + len - 4))
            return Damaged("The RayTuned signature is damaged (CRC mismatch).", len);
        try
        {
            int p = offset + Header, end = offset + len - 4;
            void Need(int n) { if (p + n > end) throw new InvalidDataException("block ends early"); }
            string Str() { Need(1); int n = rom[p++]; Need(n); var s = Encoding.ASCII.GetString(rom, p, n); p += n; return s; }
            byte[] Raw(int n) { Need(n); var b = rom[p..(p + n)]; p += n; return b; }
            int R16() { Need(2); int v = Bytes.U16(rom, p); p += 2; return v; }
            uint R32() { Need(4); uint v = Bytes.U32(rom, p); p += 4; return v; }

            var baseId = Str();
            var baseSha = Raw(32);
            var tunedSha = Raw(32);
            long created = (long)R32() << 32 | R32();
            var app = Str();
            var features = new List<(string, int)>();
            for (int n = R16(), i = 0; i < n; i++) features.Add((Str(), R16()));
            var restore = new List<(int, byte[])>();
            for (int n = R16(), i = 0; i < n; i++)
            {
                int address = (int)R32();
                int count = (int)R32();
                restore.Add((address, Raw(count)));
            }
            return new Located(offset, len, new RayTuneBlock
            {
                BaseRomId = baseId, BaseSha256 = baseSha, TunedSha256 = tunedSha, Created = created,
                AppVersion = app, Features = features, Restore = restore, Version = version,
            }, null);
        }
        catch (Exception e)
        {
            return Damaged($"The RayTuned signature can't be read: {e.Message}", len);
        }
    }

    public byte[] Encode()
    {
        var body = new List<byte>();
        void Str(string s)
        {
            if (s.Length > 255) throw new InvalidOperationException($"Text too long for the RayTuned signature: {s}");
            body.Add((byte)s.Length);
            body.AddRange(s.Select(c => (byte)(c & 0x7F)));
        }
        void W16(int v) { body.Add((byte)(v >> 8)); body.Add((byte)v); }
        void W32(uint v) { body.Add((byte)(v >> 24)); body.Add((byte)(v >> 16)); body.Add((byte)(v >> 8)); body.Add((byte)v); }

        Str(BaseRomId);
        body.AddRange(BaseSha256);
        body.AddRange(TunedSha256);
        W32((uint)(Created >> 32));
        W32((uint)Created);
        Str(AppVersion);
        W16(Features.Count);
        foreach (var (id, v) in Features) { Str(id); W16(v); }
        W16(Restore.Count);
        foreach (var (a, orig) in Restore) { W32((uint)a); W32((uint)orig.Length); body.AddRange(orig); }

        int total = Header + body.Count + 4;
        var o = new byte[total];
        Magic.CopyTo(o, 0);
        Bytes.Put16(o, 8, FormatVersion);
        Bytes.Put32(o, 10, (uint)total);
        body.CopyTo(o, Header);
        Bytes.Put32(o, total - 4, Bytes.Crc32(o, 0, total - 4));
        return o;
    }
}
