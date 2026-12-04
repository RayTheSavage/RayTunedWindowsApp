namespace RayTuned.Core;

/// <summary>Encrypts one flash block before it goes out to the bootloader, which decrypts it on the way in.</summary>
public interface IFlashBlockCipher
{
    byte[] Encrypt(byte[] block);
}

/// <summary>No encryption: sends flash bytes as-is. Only the simulator's fake bootloader accepts this — a real Subaru bootloader never does.</summary>
public sealed class NoFlashEncryption : IFlashBlockCipher
{
    public byte[] Encrypt(byte[] block) => block;
}

/// <summary>
/// SSM4 — the cipher the SH72543/SH72544 bootloader uses on ROM/CODE blocks. The same 4-round Feistel
/// network and S-box as the SecurityAccess seed/key algorithm (<see cref="FeistelCipher"/>), run on 4-byte
/// flash words with a 4-short key. ENCRYPT ONLY, on purpose: the ECU requires every block written to be
/// encrypted, so RayTuned encrypts its own outgoing ROM; it never decrypts, so it can't open other tools'
/// encrypted ROM files. Verified against the one real data point: erased flash (FF FF FF FF) encrypts to
/// 94 14 78 D7 (see tests). Written fresh for the desktop.
/// </summary>
public sealed class Ssm4Cipher : IFlashBlockCipher
{
    private readonly int[] _key;

    /// <summary>The real SUBARU_DI_ECU_KEY_SUPERH_A encrypt schedule (SH72543/SH72544).</summary>
    public static readonly int[] SuperhAEncryptKey = { 0xB740, 0x42DA, 0xA7CA, 0x5FB1 };

    public Ssm4Cipher(int[]? key = null)
    {
        key ??= SuperhAEncryptKey;
        if (key.Length != 4) throw new ArgumentException($"SSM4 key schedule must be 4 shorts, got {key.Length}");
        _key = key;
    }

    public byte[] Encrypt(byte[] block)
    {
        if (block.Length % 4 != 0) throw new ArgumentException($"SSM4 encrypts 4 bytes at a time; block size was {block.Length}");
        var outBytes = new byte[block.Length];
        for (int i = 0; i < block.Length; i += 4) EncryptQuad(block, i).CopyTo(outBytes, i);
        return outBytes;
    }

    private static readonly int[] S =
    {
        5, 6, 7, 1, 9, 12, 13, 8, 10, 13, 2, 11, 15, 4, 0, 3,
        11, 4, 6, 0, 15, 2, 13, 9, 5, 12, 1, 10, 3, 13, 14, 8,
    };

    private byte[] EncryptQuad(byte[] input, int offset)
    {
        int v = (input[offset] << 24) | (input[offset + 1] << 16) | (input[offset + 2] << 8) | input[offset + 3];
        int l = (int)((uint)v >> 16) & 0xFFFF; // initial half-swap: state starts as (high, low)
        int h = v & 0xFFFF;
        for (int round = 0; round < 4; round++)
        {
            int newH = Round(h, _key[round] & 0xFFFF) ^ l;
            l = h;
            h = newH & 0xFFFF;
        }
        int outVal = (h << 16) | l;
        return new[] { (byte)(outVal >> 24), (byte)(outVal >> 16), (byte)(outVal >> 8), (byte)outVal };
    }

    private static int Round(int half, int roundKey)
    {
        int v = (half ^ roundKey) & 0xFFFF;
        int idx0 = v & 0x1F;
        int idx1 = (v >> 4) & 0x1F;
        int idx2 = (v >> 8) & 0x1F;
        int idx3 = ((v >> 12) & 0xF) | ((v & 1) << 4);
        int result = (S[idx0] & 0xF) | ((S[idx1] & 0xF) << 4) | ((S[idx2] & 0xF) << 8) | ((S[idx3] & 0xF) << 12);
        return ((result & 7) << 13) | (int)((uint)result >> 3);
    }
}
