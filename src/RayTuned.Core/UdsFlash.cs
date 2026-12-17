namespace RayTuned.Core;

/// <summary>Thrown when a flashing step (session, download, transfer, exit, routine) is refused.</summary>
public sealed class FlashException : Exception
{
    public FlashException(string message, int? nrc = null) : base(message) { Nrc = nrc; }

    /// <summary>The UDS negative response code when the ECU refused (7F xx nrc); null for anything else.</summary>
    public int? Nrc { get; }
}

/// <summary>
/// The UDS services (ISO 14229-1) a Subaru SH72543/SH72544 bootloader reflash needs, once SecurityAccess
/// has unlocked the ECU: switch session, open a download window, erase, write blocks with the vendor
/// SubaruTransferRequest (0xB6), close the transfer, verify the checksum. The sequence that uses these lives
/// in <see cref="SubaruFlasher"/>.
/// </summary>
public static class UdsFlash
{
    private const int SidSessionControl = 0x10;
    private const int SidRoutineControl = 0x31;
    private const int SidRequestDownload = 0x34;
    private const int SidTesterPresent = 0x3E;
    private const int SidSubaruTransferRequest = 0xB6;
    private const int SidReadMemory = 0x23;
    private const int SidTransferExit = 0x37;
    private const int NegativeResponse = 0x7F;

    public const int RoutineStart = 0x01;

    /// <summary>DiagnosticSessionControl (0x10): switches the ECU into <paramref name="session"/>.</summary>
    public static async Task SessionControlAsync(EcuClient ecu, int session, CancellationToken ct = default)
    {
        var resp = await ecu.RequestAsync(new byte[] { SidSessionControl, (byte)session }, 3000, ct: ct).ConfigureAwait(false);
        CheckPositive(resp, SidSessionControl, "switching diagnostic session");
    }

    /// <summary>How a download-window request was answered (used by the fd801dc safety probes).</summary>
    public enum DownloadProbe { Accepted, Refused, Unexpected }

    /// <summary>The RequestDownload (0x34 04 33) bytes for a whole-region window at <paramref name="address"/> of <paramref name="length"/> bytes.</summary>
    public static byte[] DownloadWindowRequest(int address, int length) => new byte[]
    {
        0x34, 0x04, 0x33,
        (byte)(address >> 16), (byte)(address >> 8), (byte)address,
        (byte)(length >> 16), (byte)(length >> 8), (byte)length,
    };

    /// <summary>
    /// Sends a RequestDownload window and classifies the reply WITHOUT throwing — the fd801dc kernel-alive and
    /// 2 MB/2.5 MB size probes use it. Accepted = 74 20; Refused = a 7F reply (a healthy ECU needing a session
    /// first, or a window too big for the chip); Unexpected = nothing or anything else. A probe only negotiates,
    /// it never erases or writes, so sending one before the session is side-effect-free.
    /// </summary>
    public static async Task<DownloadProbe> ProbeDownloadWindowAsync(EcuClient ecu, int address, int length, CancellationToken ct = default)
    {
        byte[] resp;
        try { resp = await ecu.RequestAsync(DownloadWindowRequest(address, length), 3000, ct: ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch { return DownloadProbe.Unexpected; }
        if (resp.Length >= 2 && resp.U(0) == 0x74 && resp.U(1) == 0x20) return DownloadProbe.Accepted;
        if (resp.Length > 0 && resp.U(0) == NegativeResponse) return DownloadProbe.Refused;
        return DownloadProbe.Unexpected;
    }

    /// <summary>
    /// RequestDownload for the whole ROM/CODE window (0x34 04 33 addr3 len3). FastECU checks only the first
    /// two bytes of the reply (74 20). <paramref name="refusalHint"/> appends a message when the ECU answers
    /// with that specific NRC (the 2.5 MB window refused with 0x34 means a 2 MB chip or the wrong ROM).
    /// </summary>
    public static async Task RequestDownloadWindowAsync(EcuClient ecu, int address, int length, (int Nrc, string Text)? refusalHint = null, CancellationToken ct = default)
    {
        var resp = await ecu.RequestAsync(DownloadWindowRequest(address, length), 3000, ct: ct).ConfigureAwait(false);
        if (resp.Length >= 2 && resp.U(0) == 0x74 && resp.U(1) == 0x20) return;
        if (resp.Length > 0 && resp.U(0) == NegativeResponse)
        {
            int nrc = resp.Length >= 3 ? resp.U(2) : -1;
            string hint = refusalHint is { } h && h.Nrc == nrc ? h.Text : "";
            throw new FlashException($"ECU refused the download-window request: NRC 0x{nrc:X2} ({CanBytes.ToHex(resp)}){hint}");
        }
        throw new FlashException($"Unexpected answer to the download-window request: {(resp.Length == 0 ? "nothing" : CanBytes.ToHex(resp))}");
    }

    /// <summary>
    /// RoutineControl (0x31): starts a routine by id (erase 0x0201, checksum 0x0202). An erase can take
    /// 5–30 s; <see cref="EcuClient"/> keeps the session alive with TesterPresent every
    /// <paramref name="keepAliveMs"/> while it waits.
    /// </summary>
    public static async Task<byte[]> RoutineControlAsync(EcuClient ecu, int subFunction, int routineId, byte[]? parameters = null,
        long timeoutMs = 35000, long keepAliveMs = 2000, CancellationToken ct = default)
    {
        parameters ??= Array.Empty<byte>();
        var req = new byte[4 + parameters.Length];
        req[0] = SidRoutineControl; req[1] = (byte)subFunction; req[2] = (byte)(routineId >> 8); req[3] = (byte)routineId;
        parameters.CopyTo(req, 4);
        var resp = await ecu.RequestAsync(req, timeoutMs, keepAliveMs, ct).ConfigureAwait(false);
        CheckPositive(resp, SidRoutineControl, $"running routine 0x{routineId:X4}");
        return resp;
    }

    /// <summary>
    /// SubaruTransferRequest (0xB6): the bootloader's own block-write command, used instead of standard
    /// TransferData. The low 24 bits of the address go in the request, then the already-encrypted block.
    /// The positive answer is 0xF6.
    /// </summary>
    public static async Task SubaruTransferRequestAsync(EcuClient ecu, int address, byte[] data, long timeoutMs = 5000, CancellationToken ct = default)
    {
        var req = new byte[4 + data.Length];
        req[0] = SidSubaruTransferRequest;
        req[1] = (byte)(address >> 16); req[2] = (byte)(address >> 8); req[3] = (byte)address;
        data.CopyTo(req, 4);
        var resp = await ecu.RequestAsync(req, timeoutMs, ct: ct).ConfigureAwait(false);
        if (resp.Length > 0 && resp.U(0) == NegativeResponse)
        {
            int nrc = resp.Length >= 3 ? resp.U(2) : -1;
            throw new FlashException($"ECU refused a block at 0x{address:X6}: NRC 0x{nrc:X2} ({CanBytes.ToHex(resp)})");
        }
        if (resp.Length == 0 || resp.U(0) != SidSubaruTransferRequest + 0x40)
            throw new FlashException($"Unexpected answer to the block at 0x{address:X6} (expected F6): {(resp.Length == 0 ? "nothing" : CanBytes.ToHex(resp))}");
    }

    /// <summary>RequestTransferExit (0x37): closes the transfer.</summary>
    public static async Task RequestTransferExitAsync(EcuClient ecu, CancellationToken ct = default)
    {
        var resp = await ecu.RequestAsync(new byte[] { SidTransferExit }, 5000, ct: ct).ConfigureAwait(false);
        CheckPositive(resp, SidTransferExit, "closing the transfer");
    }

    /// <summary>
    /// ReadMemoryByAddress (0x23) the way FastECU reads the SH72543/SH72544 ROM: request
    /// <c>23 24 00 aa aa aa ll ll</c> — addressAndLengthFormatIdentifier 0x24 (4 address bytes, 2 length
    /// bytes), a 24-bit address in a leading-zero 4-byte field, a 2-byte length. The positive answer is 0x63
    /// followed by the bytes. Read-only; needs an unlocked extended session first.
    /// </summary>
    public static async Task<byte[]> ReadMemoryByAddressAsync(EcuClient ecu, int address, int length, long timeoutMs = 2000, CancellationToken ct = default)
    {
        var req = new byte[]
        {
            SidReadMemory, 0x24,
            0x00, (byte)(address >> 16), (byte)(address >> 8), (byte)address,
            (byte)(length >> 8), (byte)length,
        };
        var resp = await ecu.RequestAsync(req, timeoutMs, ct: ct).ConfigureAwait(false);
        if (resp.Length > 0 && resp.U(0) == NegativeResponse)
        {
            int nrc = resp.Length >= 3 ? resp.U(2) : -1;
            throw new FlashException($"ECU refused reading memory at 0x{address:X6}: NRC 0x{nrc:X2}");
        }
        if (resp.Length < 1 + length || resp.U(0) != SidReadMemory + 0x40)
            throw new FlashException($"Unexpected answer reading 0x{address:X6}: {CanBytes.ToHex(resp)}");
        return resp[1..(1 + length)];
    }

    /// <summary>TesterPresent (0x3E 0x00), answered.</summary>
    public static async Task TesterPresentAsync(EcuClient ecu, CancellationToken ct = default)
    {
        var resp = await ecu.RequestAsync(new byte[] { SidTesterPresent, 0x00 }, 2000, ct: ct).ConfigureAwait(false);
        CheckPositive(resp, SidTesterPresent, "sending a keep-alive");
    }

    private static void CheckPositive(byte[] resp, int requestSid, string doing)
    {
        if (resp.Length > 0 && resp.U(0) == NegativeResponse)
        {
            int nrc = resp.Length >= 3 ? resp.U(2) : -1;
            throw new FlashException($"ECU refused while {doing}: NRC 0x{nrc:X2} ({CanBytes.ToHex(resp)})", nrc >= 0 ? nrc : null);
        }
        if (resp.Length == 0 || resp.U(0) != requestSid + 0x40)
            throw new FlashException($"Unexpected answer while {doing}: {CanBytes.ToHex(resp)}");
    }
}
