using System.Text;

namespace RayTuned.Core;

/// <summary>
/// A made-up ECU ROM for practising backup (and later flashing) in the simulator. It is NOT a real Subaru
/// ROM: deterministic filler plus a cal ID at a fixed address, always the same bytes, so a practice backup
/// can be checked byte-for-byte. 2.5 MB-ish (0x140000) like a late WRX.
/// </summary>
public static class SimulatedRom
{
    public const string CalId = "RTSIM001";
    public const int Size = 0x140000;
    public const int CalIdAddress = 0x8000;

    /// <summary>The factory ROM of the pretend car. Always the same bytes.</summary>
    public static byte[] Stock()
    {
        var r = new byte[Size];
        Array.Fill(r, (byte)0xFF);
        // Deterministic pseudo-random "code and calibration" up to 0xC0000 (a simple xorshift, seed fixed).
        uint x = 0x2020_0415;
        for (int i = 0; i < 0xC0000; i++)
        {
            x ^= x << 13; x ^= x >> 17; x ^= x << 5;
            r[i] = (byte)x;
        }
        Encoding.ASCII.GetBytes(CalId).CopyTo(r, CalIdAddress);
        return r;
    }
}
