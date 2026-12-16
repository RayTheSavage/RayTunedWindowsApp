namespace RayTuned.Core;

/// <summary>
/// Reads and (behind the write guardrails) writes the FA20D Denso SH72531 engine ECU of the FR-S / BRZ / 86
/// over its CAN on-board kernel (OBK), in the sequence ported from Jengacat's FastECU
/// (flash_ecu_subaru_denso_sh72531_can.cpp): connect → SecurityAccess (<see cref="DensoSh72531.SeedKey"/>) →
/// jump to the OBK → set the dump/flash window (0x34/0x35) → per-256-byte transfer (0xB7 read / 0xB6 write)
/// of <see cref="DensoSh72531"/>-ciphered data → stop (0x37) → the ECU's own checksum routine. The crypto is
/// unit-tested; the CAN handshake is transcribed from FastECU and is NOT yet verified against a running BRZ,
/// which is why a write refuses unless the image is exactly a 1.25 MB Denso ROM with a valid subarudbw
/// checksum, never touches the boot area below <see cref="CodeStart"/>, and (like the WRX path) is meant to
/// run only after a known-good stock backup.
///
/// Credit: Jengacat / FastECU (GPL-3.0).
/// </summary>
public static class DensoSh72531Flasher
{
    /// <summary>The full FA20D Denso image: 1.25 MB.</summary>
    public const int RomSize = 0x140000;

    /// <summary>
    /// True for the 8-character Denso calibration id of an FR-S / BRZ / 86 FA20 (SH72531) — e.g. "ZA1JD00C";
    /// WRX FA20DIT cals are "LF…"/"LV…". These read and flash over the on-board kernel, not over plain SSM.
    /// </summary>
    public static bool IsFa20Sh72531(string? calId) =>
        calId is { Length: 8 } && calId.StartsWith("ZA1", StringComparison.OrdinalIgnoreCase);

    /// <summary>First writable/readable address. The boot area 0x0000–0x8000 is never read or written.</summary>
    public const int CodeStart = 0x8000;

    /// <summary>Bytes of the dump/flash window: 0x8000 up to 0x13FF00. The last 0x100 is not transferred either.</summary>
    public const int WindowLength = 0x137F00;

    private const int Page = 0x100;
    private const int EngineReq = 0x7E0;
    private const int EngineResp = 0x7E8;

    // The dump/flash window as the 0x34/0x35 request carries it: format 0x04, ALFID 0x44, addr 0x00008000, size 0x00137F00.
    private static readonly byte[] WindowArgs = { 0x04, 0x44, 0x00, 0x00, 0x80, 0x00, 0x00, 0x13, 0x7F, 0x00 };

    /// <summary>
    /// Brings the ECU to the point where its on-board kernel answers read/flash commands: returns at once if
    /// the OBK is already active, otherwise identifies the ECU, unlocks it (bench or in-car), and jumps to the
    /// kernel. Read-only up to the jump.
    /// </summary>
    public static async Task ConnectAsync(EcuClient ecu, Action<string>? onNote = null, CancellationToken ct = default)
    {
        onNote?.Invoke("Checking the on-board kernel…");
        var r = await ecu.RequestAsync(new byte[] { 0x10, 0x5F }, 1000, ct: ct).ConfigureAwait(false);
        if (r.Length >= 2 && r[0] == 0x50 && r[1] == 0x5F) { onNote?.Invoke("On-board kernel already active."); return; }

        // Identify the ECU (ECU id is informational; a wrong/absent answer is not fatal here).
        try { await ecu.RequestAsync(new byte[] { 0xAA }, 1000, ct: ct).ConfigureAwait(false); } catch { /* informational */ }

        // In-car vs bench: read data-identifier 0x101D; byte 4 of the value (r[3]) is 0xFF on a bare bench ECU.
        r = await ecu.RequestAsync(new byte[] { 0x22, 0x10, 0x1D }, 1000, ct: ct).ConfigureAwait(false);
        if (r.Length < 4 || r[0] != 0x62 || r[1] != 0x10)
            throw new FlashException("The ECU didn't answer the identification request (0x22 0x10 0x1D); can't tell whether it's in a car or on a bench.");
        bool inCar = r[3] != 0xFF;

        if (inCar)
        {
            onNote?.Invoke("In-car programming: unlocking the gateway…");
            await Poke(ecu, EngineReq, new byte[] { 0x10, 0x5F }, ct);
            await Poke(ecu, 0x7A2, new byte[] { 0x10, 0xC0 }, ct);
            await Poke(ecu, EngineReq, new byte[] { 0x10, 0x63 }, ct);
            await Poke(ecu, 0x7DF, new byte[] { 0x10, 0x03 }, ct);
            await Poke(ecu, 0x7E1, new byte[] { 0x10, 0x03 }, ct);
            await Poke(ecu, 0x7B0, new byte[] { 0x10, 0x03 }, ct);
            await Poke(ecu, 0x7B0, new byte[] { 0x85, 0x02 }, ct);
            await Poke(ecu, 0x7DF, new byte[] { 0x85, 0x02 }, ct);
            await Poke(ecu, 0x7B0, new byte[] { 0x85, 0x02 }, ct);
            await Poke(ecu, 0x7DF, new byte[] { 0x85, 0x02 }, ct);
            await Poke(ecu, 0x7DF, new byte[] { 0x28, 0x03, 0x01 }, ct);

            await UnlockAsync(ecu, onNote, ct);

            r = await ecu.RequestAsync(new byte[] { 0x10, 0x5F }, 1000, ct: ct).ConfigureAwait(false);
            if (r.Length < 2 || r[0] != 0x50 || r[1] != 0x63)
                throw new FlashException("The ECU didn't confirm programming mode after unlocking (expected 50 63).");
            await ecu.RequestAsync(new byte[] { 0x22, 0x10, 0x1D }, 1000, ct: ct).ConfigureAwait(false);

            onNote?.Invoke("Jumping to the on-board kernel…");
            await JumpAsync(ecu, 0x62, ct);
        }
        else
        {
            onNote?.Invoke("Bench programming: opening a programming session…");
            r = await ecu.RequestAsync(new byte[] { 0x10, 0x43 }, 1000, ct: ct).ConfigureAwait(false);
            if (r.Length < 2 || r[0] != 0x50 || r[1] != 0x43)
                throw new FlashException("The ECU refused the programming session (expected 50 43).");

            await UnlockAsync(ecu, onNote, ct);

            onNote?.Invoke("Jumping to the on-board kernel…");
            await JumpAsync(ecu, 0x42, ct);
        }
    }

    /// <summary>Reads the whole ROM via the OBK and returns a 1.25 MB image (boot area and tail filled with 0xFF, exactly as read).</summary>
    public static async Task<byte[]> ReadRomAsync(
        EcuClient ecu, Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default)
    {
        await ConnectAsync(ecu, onNote, ct).ConfigureAwait(false);

        onNote?.Invoke("Setting the dump window…");
        await ExpectAsync(ecu, Concat(0x34, WindowArgs), new byte[] { 0x74, 0x20, 0x01, 0x05 }, "set the dump window (0x34)", ct);
        await ExpectAsync(ecu, Concat(0x35, WindowArgs), new byte[] { 0x75, 0x20, 0x01, 0x01 }, "open the dump (0x35)", ct);

        onNote?.Invoke("Reading the ROM…");
        var cipher = new byte[WindowLength];
        for (int off = 0; off < WindowLength; off += Page)
        {
            ct.ThrowIfCancellationRequested();
            int addr = CodeStart + off;
            var req = new byte[] { 0xB7, 0x00, (byte)(addr >> 16), (byte)(addr >> 8), (byte)addr };
            var r = await ecu.RequestAsync(req, 2000, ct: ct).ConfigureAwait(false);
            if (r.Length < 1 + Page || r[0] != 0xF7)
                throw new RomReadException($"The ECU stopped answering the dump at 0x{addr:X6}.", address: addr);
            Array.Copy(r, 1, cipher, off, Page);
            if (off % (Page * 64) == 0 || off + Page >= WindowLength) onProgress?.Invoke((double)(off + Page) / WindowLength);
        }

        onNote?.Invoke("Stopping the dump…");
        await StopAsync(ecu, ct);

        var plain = DensoSh72531.DecryptPayload(cipher);
        var rom = new byte[RomSize];
        Array.Fill(rom, (byte)0xFF);
        Array.Copy(plain, 0, rom, CodeStart, Math.Min(plain.Length, WindowLength));
        return rom;
    }

    /// <summary>A backup over the on-board kernel: reads the ROM twice and only returns it if both reads match.</summary>
    public static async Task<RomBackup> BackupAsync(
        EcuClient ecu, Action<string>? onNote = null, Action<string, double>? onProgress = null, CancellationToken ct = default)
    {
        onNote?.Invoke("Reading the ROM over the on-board kernel…");
        var first = await ReadRomAsync(ecu, onNote, p => onProgress?.Invoke("Reading ROM", p), ct).ConfigureAwait(false);
        var second = await ReadRomAsync(ecu, onNote, p => onProgress?.Invoke("Reading again to check", p), ct).ConfigureAwait(false);
        if (!first.AsSpan().SequenceEqual(second))
            throw new RomReadException("The two reads don't match. Check the cable and try again.");
        return new RomBackup(first, null);
    }

    /// <summary>
    /// Writes <paramref name="fullRom"/> (exactly 1.25 MB, with a valid subarudbw checksum) to the ECU: erases
    /// the window, writes 0x8000→0x13FF00 as ciphered 256-byte pages, then runs the ECU's own checksum routine.
    /// The boot area below <see cref="CodeStart"/> and the 0x100-byte tail are never written. Refuses a link
    /// that isn't a cable that may write tunes.
    /// </summary>
    public static async Task WriteRomAsync(
        EcuClient ecu, byte[] fullRom, Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default)
    {
        if (fullRom.Length != RomSize)
            throw new FlashException($"The FR-S / BRZ / 86 ROM is {RomSize} bytes; this image is {fullRom.Length}. Nothing was written.");
        if (!ecu.Link.Wired || !ecu.Link.CanWriteTunes)
            throw new FlashException("Writing a tune is only allowed over a cable. Nothing was written.");
        if (!new SubaruDbwChecksum(0x13F500, 0x13F5E8).IsValid(fullRom))
            throw new FlashException("This ROM's checksum isn't valid — fix the checksum before writing. Nothing was written.");

        await ConnectAsync(ecu, onNote, ct).ConfigureAwait(false);

        // Encrypt the whole image; the window bytes are taken from 0x8000 up. (The cipher is per-4-byte-word,
        // and 0x8000 is word-aligned, so these are the same bytes FastECU writes.)
        var cipher = DensoSh72531.EncryptPayload(fullRom);

        onNote?.Invoke("Erasing the ROM…");
        await ExpectAsync(ecu, Concat(0x34, WindowArgs), new byte[] { 0x74, 0x20, 0x01, 0x05 }, "set the flash window (0x34)", ct);
        await EraseAsync(ecu, ct);

        onNote?.Invoke("Writing…");
        for (int off = 0; off < WindowLength; off += Page)
        {
            ct.ThrowIfCancellationRequested();
            int addr = CodeStart + off; // never below CodeStart — the boot area is never written
            var req = new byte[5 + Page];
            req[0] = 0xB6; req[1] = 0x00;
            req[2] = (byte)(addr >> 16); req[3] = (byte)(addr >> 8); req[4] = (byte)addr;
            Array.Copy(cipher, addr, req, 5, Page);

            bool wrote = false;
            for (int attempt = 0; attempt < 3 && !wrote; attempt++)
            {
                if (attempt > 0) await Task.Delay(50 * attempt, ct).ConfigureAwait(false);
                try
                {
                    var r = await ecu.RequestAsync(req, 2000, ct: ct).ConfigureAwait(false);
                    if (r.Length >= 1 && r[0] != 0x7F) wrote = true;
                }
                catch (OperationCanceledException) { throw; }
                catch (IsoTpException) { /* retry */ }
            }
            if (!wrote)
                throw new FlashException($"The ECU stopped accepting the write at 0x{addr:X6}. Stopping rather than risk a half-written ROM.");
            if (off % (Page * 32) == 0 || off + Page >= WindowLength) onProgress?.Invoke((double)(off + Page) / WindowLength);
        }

        onNote?.Invoke("Finishing the write…");
        await StopAsync(ecu, ct);
        await Task.Delay(100, ct).ConfigureAwait(false);

        onNote?.Invoke("Verifying the ECU's checksum…");
        var cs = await ecu.RequestAsync(new byte[] { 0x31, 0x01, 0x02, 0x02, 0x01 }, 5000, ct: ct).ConfigureAwait(false);
        if (!(cs.Length >= 3 && cs[0] == 0x71 && cs[1] == 0x01 && cs[2] == 0x02))
            throw new FlashException("The ECU's checksum didn't verify after the write.");
    }

    // ---- building blocks, faithful to FastECU ----

    private static async Task UnlockAsync(EcuClient ecu, Action<string>? onNote, CancellationToken ct)
    {
        onNote?.Invoke("Unlocking the ECU…");
        var r = await ecu.RequestAsync(new byte[] { 0x27, 0x61 }, 1000, ct: ct).ConfigureAwait(false);
        if (r.Length < 6 || r[0] != 0x67 || r[1] != 0x61)
            throw new FlashException("The ECU refused the seed request (expected 67 61).");
        var key = DensoSh72531.SeedKey(new[] { r[2], r[3], r[4], r[5] });
        r = await ecu.RequestAsync(new byte[] { 0x27, 0x62, key[0], key[1], key[2], key[3] }, 1000, ct: ct).ConfigureAwait(false);
        if (r.Length < 2 || r[0] != 0x67 || r[1] != 0x62)
            throw new SecurityAccessException("The ECU rejected the security key (expected 67 62).");
    }

    private static async Task JumpAsync(EcuClient ecu, byte mode, CancellationToken ct)
    {
        await ecu.RequestAsync(new byte[] { 0x10, mode }, 1000, ct: ct).ConfigureAwait(false);
        for (int i = 0; i < 20; i++)
        {
            var r = await ecu.RequestAsync(new byte[] { 0x10, mode }, 1000, ct: ct).ConfigureAwait(false);
            if (r.Length >= 2 && r[0] == 0x50 && r[1] == mode) return;
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        throw new FlashException($"The ECU never confirmed the jump to its kernel (expected 50 {mode:X2}).");
    }

    private static async Task EraseAsync(EcuClient ecu, CancellationToken ct)
    {
        await ecu.RequestAsync(new byte[] { 0x31, 0x01, 0x02, 0x01, 0xFF, 0xFF, 0xFF, 0xFF }, 2000, keepAliveMs: 1500, ct: ct).ConfigureAwait(false);
        for (int i = 0; i < 20; i++)
        {
            var r = await ecu.RequestAsync(new byte[] { 0x3E, 0x00 }, 2000, ct: ct).ConfigureAwait(false);
            if (r.Length >= 3 && r[0] == 0x71 && r[1] == 0x01 && r[2] == 0x02) return;
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
        throw new FlashException("The ECU never confirmed the erase finished.");
    }

    private static async Task StopAsync(EcuClient ecu, CancellationToken ct)
    {
        for (int i = 0; i < 6; i++)
        {
            var r = await ecu.RequestAsync(new byte[] { 0x37 }, 1000, ct: ct).ConfigureAwait(false);
            if (r.Length >= 1 && r[0] == 0x77) return;
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
        throw new FlashException("The ECU never confirmed the transfer stop (0x37).");
    }

    private static async Task ExpectAsync(EcuClient ecu, byte[] payload, byte[] prefix, string what, CancellationToken ct)
    {
        var r = await ecu.RequestAsync(payload, 2000, ct: ct).ConfigureAwait(false);
        for (int i = 0; i < prefix.Length; i++)
            if (r.Length <= i || r[i] != prefix[i])
                throw new FlashException($"The ECU gave an unexpected answer trying to {what}.");
    }

    private static async Task Poke(EcuClient ecu, int txId, byte[] payload, CancellationToken ct)
    {
        try { await ecu.Link.SendUnacknowledgedAsync(txId, txId + 8, payload, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch { /* gateway pokes are fire-and-forget, exactly as FastECU treats them */ }
        await Task.Delay(50, ct).ConfigureAwait(false);
    }

    private static byte[] Concat(byte sid, byte[] rest)
    {
        var b = new byte[1 + rest.Length];
        b[0] = sid;
        Array.Copy(rest, 0, b, 1, rest.Length);
        return b;
    }
}
