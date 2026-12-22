namespace RayTuned.Core;

/// <summary>
/// The security and payload cryptography of the FA20D Denso SH72531 (FR-S / BRZ / 86) CAN bootloader,
/// ported byte-for-byte from Jengacat's FastECU (flash_ecu_subaru_denso_sh72531_can.cpp): the
/// SecurityAccess seed→key response, and the Feistel cipher the on-board kernel uses to scramble every
/// 4-byte word it dumps (read) or accepts (write). Pure, deterministic, side-effect free — the live
/// CAN handshake that uses these lives in <see cref="DensoFlasher"/>.
///
/// FastECU does the same sums with other keys for the Hitachi turbo ECUs, so <see cref="Ssm4Cipher"/> and
/// <see cref="FeistelCipher"/> use the ones here.
///
/// Credit: Jengacat / FastECU (GPL-3.0). These constants and the round function are FastECU's.
/// </summary>
public static class DensoSh72531
{
    // SecurityAccess (0x27) key derivation: 16 rounds, keyed by these 16 words.
    private static readonly ushort[] SeedKeyIndex =
    {
        0x78B1, 0x4625, 0x201C, 0x9EA5,
        0xAD6B, 0x35F4, 0xFD21, 0x5E71,
        0xB046, 0x7F4A, 0x4B75, 0x93F9,
        0x1895, 0x8961, 0x3ECC, 0x862B,
    };

    // The payload cipher: 4 rounds. Decrypt is the same network with the round keys reversed, so
    // DecryptPayload(EncryptPayload(x)) == x (for x a whole number of 4-byte words).
    private static readonly ushort[] EncryptIndex = { 0xC85B, 0x32C0, 0xE282, 0x92A0 };
    private static readonly ushort[] DecryptIndex = { 0x92A0, 0xE282, 0x32C0, 0xC85B };

    // The nibble substitution table shared by every operation (32 entries, indexed by 5 bits).
    private static readonly byte[] IndexTransform =
    {
        0x5, 0x6, 0x7, 0x1, 0x9, 0xC, 0xD, 0x8,
        0xA, 0xD, 0x2, 0xB, 0xF, 0x4, 0x0, 0x3,
        0xB, 0x4, 0x6, 0x0, 0xF, 0x2, 0xD, 0x9,
        0x5, 0xC, 0x1, 0xA, 0x3, 0xD, 0xE, 0x8,
    };

    /// <summary>
    /// One Feistel round, faithful to FastECU's inner loop including its 16-bit wrap-around. The 32-bit word
    /// is split into a low half that generates the round key and a high half that gets mixed with it.
    /// </summary>
    private static uint Round(uint value, ushort roundKey)
    {
        ushort low = (ushort)value;             // wordtogenerateindex
        ushort high = (ushort)(value >> 16);    // wordtobeencrypted
        uint index = (uint)(low ^ roundKey);
        index += index << 16;
        ushort key = 0;
        for (int n = 0; n < 4; n++)
            key = (ushort)(key + (IndexTransform[(index >> (n * 4)) & 0x1F] << (n * 4)));
        key = (ushort)((key >> 3) + (key << 13));
        return (uint)((key ^ high) + ((uint)low << 16));
    }

    /// <summary>Runs the network over a 32-bit word with the given ordered round keys, then swaps halves.</summary>
    private static uint Transform(uint value, ushort[] roundKeys)
    {
        foreach (var k in roundKeys) value = Round(value, k);
        return (value >> 16) + (value << 16);
    }

    /// <summary>
    /// The 4-byte key that answers the ECU's 4-byte SecurityAccess seed (big-endian in and out). 16 rounds,
    /// keyed in reverse (index 15 → 0) exactly as FastECU's calculate_seed_key does.
    /// </summary>
    public static byte[] SeedKey(ReadOnlySpan<byte> seed) => SeedKey(seed, SeedKeyIndex);

    /// <summary>The same with another ECU's 16 key words (FastECU's calculate_seed_key).</summary>
    internal static byte[] SeedKey(ReadOnlySpan<byte> seed, ushort[] keyWords)
    {
        if (seed.Length != 4) throw new ArgumentException("The seed is 4 bytes.", nameof(seed));
        uint v = ((uint)seed[0] << 24) | ((uint)seed[1] << 16) | ((uint)seed[2] << 8) | seed[3];
        for (int ki = 15; ki >= 0; ki--) v = Round(v, keyWords[ki]);
        v = (v >> 16) + (v << 16);
        return new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
    }

    /// <summary>Encrypts a whole number of 4-byte words for upload to the kernel (trailing 1–3 bytes are dropped, as FastECU does).</summary>
    public static byte[] EncryptPayload(ReadOnlySpan<byte> data) => Crypt(data, EncryptIndex);

    /// <summary>Decrypts the kernel's dump back to plaintext ROM bytes.</summary>
    public static byte[] DecryptPayload(ReadOnlySpan<byte> data) => Crypt(data, DecryptIndex);

    /// <summary>FastECU's calculate_payload: every 4-byte word through the network.</summary>
    internal static byte[] Crypt(ReadOnlySpan<byte> data, ushort[] roundKeys)
    {
        int len = data.Length & ~3;
        var outp = new byte[len];
        for (int i = 0; i < len; i += 4)
        {
            uint w = ((uint)data[i] << 24) | ((uint)data[i + 1] << 16) | ((uint)data[i + 2] << 8) | data[i + 3];
            w = Transform(w, roundKeys);
            outp[i] = (byte)(w >> 24);
            outp[i + 1] = (byte)(w >> 16);
            outp[i + 2] = (byte)(w >> 8);
            outp[i + 3] = (byte)w;
        }
        return outp;
    }
}
