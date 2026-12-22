namespace RayTuned.Core;

/// <summary>Thrown when the ECU rejects a SecurityAccess attempt (wrong key, locked out, wrong state).</summary>
public sealed class SecurityAccessException : Exception
{
    public SecurityAccessException(string message, bool seedRefused = false) : base(message) { SeedRefused = seedRefused; }

    /// <summary>
    /// The ECU wouldn't give a seed because of the session it's in, so another session is worth trying. False for a wrong
    /// key or a lock-out, where trying again makes it worse.
    /// </summary>
    public bool SeedRefused { get; }
}

/// <summary>
/// UDS SecurityAccess (service 0x27), used to unlock the ECU bootloader before a write. Odd sub-function
/// requests the seed, even sends the key (ISO 14229-1). This runs only the handshake; which level and
/// seed/key algorithm to use lives in <see cref="EngineProfile"/>.
/// </summary>
public static class SecurityAccess
{
    private const int SidRequest = 0x27;
    private const int SidPositive = 0x67;
    private const int NegativeResponse = 0x7F;

    private const int NrcInvalidKey = 0x35;
    private const int NrcExceededAttempts = 0x36;
    private const int NrcRequiredTimeDelay = 0x37;

    /// <summary>
    /// Runs one full seed/key exchange at <paramref name="level"/> (odd: 1, 3, 5…). Returns once the ECU
    /// accepts the key; throws <see cref="SecurityAccessException"/> otherwise. An already-unlocked ECU
    /// answers with an all-zero seed and no key is sent.
    /// </summary>
    public static async Task UnlockAsync(EcuClient ecu, int level, ISeedKeyAlgorithm algorithm, CancellationToken ct = default)
    {
        if (level % 2 != 1) throw new ArgumentException($"SecurityAccess level must be odd, got {level}");
        int requestSub = level, keySub = level + 1;

        var seedResp = await ecu.RequestAsync(new byte[] { SidRequest, (byte)requestSub }, 2000, ct: ct).ConfigureAwait(false);
        CheckNotNegative(seedResp, "requesting the seed");
        if (seedResp.Length < 2 || seedResp.U(0) != SidPositive || seedResp.U(1) != requestSub)
            throw new SecurityAccessException($"Unexpected answer to seed request: {CanBytes.ToHex(seedResp)}");

        var seed = seedResp[2..];
        if (seed.Length == 0) throw new SecurityAccessException("The ECU answered the seed request without a seed.");
        if (seed.All(b => b == 0)) return; // already unlocked at this level

        var key = algorithm.ComputeKey(seed);
        var keyReq = new byte[2 + key.Length];
        keyReq[0] = SidRequest; keyReq[1] = (byte)keySub;
        key.CopyTo(keyReq, 2);
        var keyResp = await ecu.RequestAsync(keyReq, 2000, ct: ct).ConfigureAwait(false);
        CheckNotNegative(keyResp, "sending the key");
        if (keyResp.Length < 2 || keyResp.U(0) != SidPositive || keyResp.U(1) != keySub)
            throw new SecurityAccessException($"Unexpected answer to key: {CanBytes.ToHex(keyResp)}");
    }

    private static void CheckNotNegative(byte[] resp, string doing)
    {
        if (resp.Length < 3 || resp.U(0) != NegativeResponse) return;
        int nrc = resp.U(2);
        string reason = nrc switch
        {
            NrcInvalidKey => "the ECU rejected the key (wrong algorithm or keyset for this ECU)",
            NrcExceededAttempts => "too many wrong attempts; the ECU is temporarily locked out",
            NrcRequiredTimeDelay => "the ECU wants a delay before trying again",
            _ => $"NRC 0x{nrc:X2}",
        };
        throw new SecurityAccessException($"SecurityAccess failed while {doing}: {reason}",
            seedRefused: resp.U(1) == SidRequest && doing == "requesting the seed" && nrc is not (NrcInvalidKey or NrcExceededAttempts or NrcRequiredTimeDelay));
    }
}
