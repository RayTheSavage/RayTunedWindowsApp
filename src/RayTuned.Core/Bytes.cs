using System.Security.Cryptography;

namespace RayTuned.Core;

/// <summary>Small helpers for reading and writing big-endian numbers, hashing and CRC.</summary>
public static class Bytes
{
    public static int U16(byte[] r, int a) => (r[a] << 8) | r[a + 1];

    public static uint U32(byte[] r, int a) =>
        ((uint)r[a] << 24) | ((uint)r[a + 1] << 16) | ((uint)r[a + 2] << 8) | r[a + 3];

    public static void Put16(byte[] r, int a, int v)
    {
        r[a] = (byte)(v >> 8);
        r[a + 1] = (byte)v;
    }

    public static void Put32(byte[] r, int a, uint v)
    {
        r[a] = (byte)(v >> 24);
        r[a + 1] = (byte)(v >> 16);
        r[a + 2] = (byte)(v >> 8);
        r[a + 3] = (byte)v;
    }

    public static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    public static string Addr(long a) => a.ToString("X6");

    /// <summary>SHA-256 of the ROM, with the given inclusive ranges treated as 0xFF.</summary>
    public static byte[] Sha256(byte[] rom, IEnumerable<(int Start, int End)>? excluded = null)
    {
        var data = rom;
        if (excluded != null)
        {
            data = (byte[])rom.Clone();
            foreach (var (s, e) in excluded)
            {
                int from = Math.Max(0, s), to = Math.Min(data.Length - 1, e);
                if (to >= from) Array.Fill(data, (byte)0xFF, from, to - from + 1);
            }
        }
        return SHA256.HashData(data);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    /// <summary>Standard CRC-32 (same as zip) over [start, end).</summary>
    public static uint Crc32(byte[] b, int start, int end)
    {
        uint c = 0xFFFFFFFF;
        for (int i = start; i < end; i++) c = CrcTable[(c ^ b[i]) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }
}
