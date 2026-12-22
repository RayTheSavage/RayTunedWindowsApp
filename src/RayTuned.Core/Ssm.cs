namespace RayTuned.Core;

/// <summary>
/// Subaru Select Monitor (SSM): Subaru's own diagnostic protocol over CAN on 2008+ cars. It identifies
/// the ROM (ROM ID), which tune editing depends on, and can read ECU/flash memory — the basis of ROM backup.
/// </summary>
public static class Ssm
{
    public sealed record InitInfo(string RomId, string RawHex);

    /// <summary>"ECU init" (0xBF). The answer contains the 5-byte ROM ID, e.g. "4A10C0D007".</summary>
    public static async Task<InitInfo?> InitAsync(EcuClient ecu, CancellationToken ct = default)
    {
        byte[]? resp;
        try { resp = await ecu.RequestAsync(CanBytes.Of(0xBF), 1500, ct: ct).ConfigureAwait(false); }
        catch { return null; }
        if (resp.Length < 9 || resp.U(0) != 0xFF) return null;
        return new InitInfo(CanBytes.ToHex(resp[4..9], ""), CanBytes.ToHex(resp));
    }

    /// <summary>
    /// Read a block of ECU memory (0xA0): up to 256 bytes starting at <paramref name="address"/>.
    /// Read-only. Returns null if the ECU refuses (e.g. the address is outside its memory).
    /// </summary>
    public static async Task<byte[]?> ReadBlockAsync(EcuClient ecu, int address, int length, CancellationToken ct = default)
    {
        if (length is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(length));
        var req = CanBytes.Of(
            0xA0, 0x00,
            (address >> 16) & 0xFF, (address >> 8) & 0xFF, address & 0xFF,
            length - 1);
        var resp = await ecu.RequestAsync(req, 1500, ct: ct).ConfigureAwait(false);
        if (resp.Length < 1 + length || resp.U(0) != 0xE0) return null;
        return resp[1..(1 + length)];
    }

    /// <summary>
    /// Read single bytes from several ECU memory addresses in one request (0xA8). This is the fast path
    /// for live logging: extended Subaru values (knock correction, DAM, wastegate duty…) live at RAM
    /// addresses that OBD-II can't reach. One response byte comes back per address, in order. Returns null
    /// if the ECU refuses. Addresses are 24-bit (the low 3 bytes of the RAM address).
    /// </summary>
    public static async Task<byte[]?> ReadAddressesAsync(EcuClient ecu, IReadOnlyList<int> addresses, long timeoutMs = 1000, CancellationToken ct = default)
    {
        if (addresses.Count is < 1 or > 84) throw new ArgumentOutOfRangeException(nameof(addresses), "1..84 addresses per request");
        var req = new byte[2 + addresses.Count * 3];
        req[0] = 0xA8;
        req[1] = 0x00;
        for (int i = 0; i < addresses.Count; i++)
        {
            int a = addresses[i];
            req[2 + i * 3] = (byte)(a >> 16);
            req[3 + i * 3] = (byte)(a >> 8);
            req[4 + i * 3] = (byte)a;
        }
        var resp = await ecu.RequestAsync(req, timeoutMs, ct: ct).ConfigureAwait(false);
        if (resp.Length < 1 + addresses.Count || resp.U(0) != 0xE8) return null;
        return resp[1..(1 + addresses.Count)];
    }
}
