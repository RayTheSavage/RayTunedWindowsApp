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
    public required EngineCipherKind Cipher { get; init; }
    /// <summary>Key material by SecurityAccess level (1, 3, 5).</summary>
    public required IReadOnlyDictionary<int, byte[]> KeysByLevel { get; init; }

    public ISeedKeyAlgorithm Algorithm(int level) => Cipher switch
    {
        EngineCipherKind.Feistel => new FeistelCipher(KeysByLevel[level], level),
        _ => throw new NotSupportedException($"{Cipher} seed/key isn't built on the desktop yet."),
    };

    /// <summary>
    /// The Hitachi turbo ECUs (SH7059, SH72543R, SH72544R), 16-round Feistel. FastECU uses one key for all three. Levels 3
    /// and 5 share a key.
    /// </summary>
    public static readonly EngineProfile HitachiTurbo = new()
    {
        Name = "Hitachi turbo, 2013–2022",
        Cipher = EngineCipherKind.Feistel,
        KeysByLevel = new Dictionary<int, byte[]>
        {
            [1] = Hex("794B3CAF30198B5752A0A77C38C9B0B565203B66A09D2877479FB685756884D7"),
            [3] = Hex("78B14625201C9EA5AD6B35F4FD215E71B0467F4A4B7593F9189589613ECC862B"),
            [5] = Hex("78B14625201C9EA5AD6B35F4FD215E71B0467F4A4B7593F9189589613ECC862B"),
        },
    };

    /// <summary>The profile for a calibration, or null if its ECU isn't a Hitachi turbo one RayTuned knows.</summary>
    public static EngineProfile? ForCalId(string? calId) => CalFamily.For(calId)?.Layout.Method == EcuMethod.Hitachi ? HitachiTurbo : null;

    private static byte[] Hex(string h) => Convert.FromHexString(h);
}

/// <summary>
/// Works out the key that answers a Hitachi turbo ECU's seed. Level 1 is what reading and writing use. Level 5 is for fast
/// logging; it does the same sums, but the ECU wants the bytes in another order.
///
/// Credit: Jengacat / FastECU (GPL-3.0). The sums are generate_can_seed_key and calculate_seed_key from
/// flash_ecu_subaru_hitachi_sh72543r_can.cpp, changed to C# for RayTuned in December 2026. FastECU only has level 1. The byte
/// orders for levels 3 and 5 aren't from there.
/// </summary>
public sealed class FeistelCipher : ISeedKeyAlgorithm
{
    private readonly ushort[] _keyWords;
    private readonly int[] _seedOrder, _keyOrder;

    public FeistelCipher(byte[] masterKey, int level)
    {
        if (masterKey.Length != 32) throw new ArgumentException($"The key is 32 bytes, got {masterKey.Length}");
        _keyWords = Enumerable.Range(0, 16).Select(i => (ushort)Bytes.U16(masterKey, i * 2)).ToArray();
        (_seedOrder, _keyOrder) = level switch
        {
            1 => (new[] { 0, 1, 2, 3 }, new[] { 0, 1, 2, 3 }),
            3 => (new[] { 2, 0, 1, 3 }, new[] { 3, 1, 2, 0 }),
            5 => (new[] { 2, 1, 3, 0 }, new[] { 2, 0, 3, 1 }),
            _ => throw new ArgumentException($"level must be 1, 3 or 5, got {level}"),
        };
    }

    public byte[] ComputeKey(byte[] seed)
    {
        if (seed.Length != 4) throw new ArgumentException($"Expected a 4-byte seed, got {seed.Length}");
        return Reorder(DensoSh72531.SeedKey(Reorder(seed, _seedOrder), _keyWords), _keyOrder);
    }

    private static byte[] Reorder(byte[] b, int[] order) => new[] { b[order[0]], b[order[1]], b[order[2]], b[order[3]] };
}
