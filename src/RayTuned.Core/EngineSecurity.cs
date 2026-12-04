namespace RayTuned.Core;

/// <summary>Computes the SecurityAccess key for a seed. Per ECU family; the UDS exchange itself never changes.</summary>
public interface ISeedKeyAlgorithm
{
    byte[] ComputeKey(byte[] seed);
}

/// <summary>Which seed/key scheme an ECU family uses.</summary>
public enum EngineCipherKind { Feistel, AesEcb }

/// <summary>
/// Engine-ECU SecurityAccess (UDS 0x27) key material, by calibration family. This is the bootloader unlock
/// needed before any write. Engine ECU only — RayTuned never touches body-control, keyless or immobilizer
/// modules. The FA20DIT key is verified against the bootloader's own seed/key test vectors (see tests).
/// </summary>
public sealed class EngineProfile
{
    public required string Name { get; init; }
    public required IReadOnlyList<string> CalIdPrefixes { get; init; }
    public required EngineCipherKind Cipher { get; init; }
    /// <summary>Key material by SecurityAccess level (1, 3, 5).</summary>
    public required IReadOnlyDictionary<int, byte[]> KeysByLevel { get; init; }

    public ISeedKeyAlgorithm Algorithm(int level) => Cipher switch
    {
        EngineCipherKind.Feistel => new FeistelCipher(KeysByLevel[level], level),
        _ => throw new NotSupportedException($"{Cipher} seed/key isn't built on the desktop yet."),
    };

    /// <summary>2015–2021 WRX (FA20DIT), 16-round Feistel. Levels 3 and 5 share a key.</summary>
    public static readonly EngineProfile WrxFa20_2015_2021 = new()
    {
        Name = "2015–2021 WRX (FA20DIT)",
        CalIdPrefixes = new[] { "LF75", "LF79", "LF9C", "LF9D", "LF9G", "LF9L" },
        Cipher = EngineCipherKind.Feistel,
        KeysByLevel = new Dictionary<int, byte[]>
        {
            [1] = Hex("794B3CAF30198B5752A0A77C38C9B0B565203B66A09D2877479FB685756884D7"),
            [3] = Hex("78B14625201C9EA5AD6B35F4FD215E71B0467F4A4B7593F9189589613ECC862B"),
            [5] = Hex("78B14625201C9EA5AD6B35F4FD215E71B0467F4A4B7593F9189589613ECC862B"),
        },
    };

    public static readonly IReadOnlyList<EngineProfile> All = new[] { WrxFa20_2015_2021 };

    /// <summary>The profile whose calibration-ID prefix matches, or null if RayTuned has no key for this ECU.</summary>
    public static EngineProfile? ForCalId(string? calId) =>
        calId == null ? null : All.FirstOrDefault(p => p.CalIdPrefixes.Any(calId.StartsWith));

    private static byte[] Hex(string h) => Convert.FromHexString(h);
}

/// <summary>
/// 16-round Feistel cipher the Subaru bootloader uses for 2015–2021 engine ECUs. <paramref name="level"/>
/// (1, 3 or 5) picks the seed/output byte permutation; the round function and key schedule are the same for
/// all three. Verified against the bootloader's own seed/key test vectors (seed 11223344 → 58CA0642 /
/// A01E91C4 / 9E8313AC at levels 1 / 3 / 5). Written fresh for the desktop from the documented algorithm.
/// </summary>
public sealed class FeistelCipher : ISeedKeyAlgorithm
{
    private readonly byte[] _masterKey;
    private readonly int _level;

    public FeistelCipher(byte[] masterKey, int level)
    {
        if (masterKey.Length != 32) throw new ArgumentException($"Feistel master key must be 32 bytes, got {masterKey.Length}");
        _masterKey = masterKey;
        _level = level;
    }

    // S-box, 32 nibble entries (shared with the SSM4 flash cipher).
    private static readonly int[] S =
    {
        5, 6, 7, 1, 9, 12, 13, 8, 10, 13, 2, 11, 15, 4, 0, 3,
        11, 4, 6, 0, 15, 2, 13, 9, 5, 12, 1, 10, 3, 13, 14, 8,
    };

    private static readonly int[][] OPerm = { new[] { 0, 1, 2, 3 }, new[] { 2, 0, 1, 3 }, new[] { 2, 1, 3, 0 } };
    private static readonly int[][] WPerm = { new[] { 2, 3, 0, 1 }, new[] { 1, 3, 0, 2 }, new[] { 0, 2, 1, 3 } };

    private static int LevelIndex(int level) => level switch
    {
        1 => 0, 3 => 1, 5 => 2,
        _ => throw new ArgumentException($"level must be 1, 3 or 5, got {level}"),
    };

    public byte[] ComputeKey(byte[] seed)
    {
        if (seed.Length != 4) throw new ArgumentException($"Expected a 4-byte seed, got {seed.Length}");
        int idx = LevelIndex(_level);

        var rk = new int[16];
        for (int i = 0; i < 16; i++) rk[i] = ((_masterKey[i * 2] << 8) | _masterKey[i * 2 + 1]) & 0xFFFF;

        var permutedSeed = Permute(seed, OPerm[idx]);
        int plaintext = BeToInt(permutedSeed);
        int cipherOut = Feistel(rk, plaintext);
        return Permute(BeFromInt(cipherOut), WPerm[idx]);
    }

    /// <summary>Round sub-function: mixes the right half with the round key through the S-box and a 3-bit rotate.</summary>
    private static int K(int s3, int s4)
    {
        int v = (s3 ^ s4) & 0xFFFF;
        int idx0 = v & 0x1F;
        int idx1 = (v >> 4) & 0x1F;
        int idx2 = (v >> 8) & 0x1F;
        int idx3 = ((v >> 12) & 0xF) | ((v & 1) << 4);
        int result = (S[idx0] & 0xF) | ((S[idx1] & 0xF) << 4) | ((S[idx2] & 0xF) << 8) | ((S[idx3] & 0xF) << 12);
        return ((result & 7) << 13) | (int)((uint)result >> 3);
    }

    private static int Feistel(int[] rk, int pt)
    {
        int s2 = (int)((uint)pt >> 16) & 0xFFFF;
        int s3 = pt & 0xFFFF;
        for (int i = 0; i < 16; i++)
        {
            int s4 = rk[15 - i] & 0xFFFF;
            int s6 = (K(s3, s4) ^ s2) & 0xFFFF;
            s2 = s3;
            s3 = s6;
        }
        return (s2 << 16) | s3;
    }

    private static byte[] Permute(byte[] b, int[] p) => new[] { b[p[0]], b[p[1]], b[p[2]], b[p[3]] };
    private static int BeToInt(byte[] b) => (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
    private static byte[] BeFromInt(int n) => new[] { (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n };
}
