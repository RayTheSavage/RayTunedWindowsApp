namespace RayTuned.Core;

/// <summary>What the ECU says when it's asked whether its on-board kernel is running.</summary>
public enum DensoKernel
{
    /// <summary>The kernel is running and waiting (50 5F): after a read, or after a write that was cut off.</summary>
    Active,
    /// <summary>The ECU answered, and isn't in its kernel.</summary>
    NotActive,
    /// <summary>Nothing answered.</summary>
    Silent,
}

/// <summary>
/// Reads and writes the Denso engine ECUs that have FastECU's on-board kernel: the SH72531 (2013–2020 FR-S / BRZ / 86 and
/// other non-turbo cars) and the MPC574xR, which FastECU calls 1N83M (2017–2021 non-turbo cars, 2022+ BRZ / GR86). The
/// sequence is FastECU's (flash_ecu_subaru_denso_sh72531_can.cpp and the two _1n83m_ ones): unlock with
/// <see cref="DensoSh72531.SeedKey"/>, jump to the kernel, open the window (0x34, plus 0x35 to read), move
/// <see cref="DensoSh72531"/>-ciphered 256-byte pages (0xB7 read / 0xB6 write), stop (0x37), and after a write ask the
/// ECU to check what landed (31 01 02 02 01). Between the ECUs only the addresses and one quiet frame differ.
///
/// The boot area and the last 256 bytes are never transferred. Every checksum entry has to cover only what is, or the
/// ECU's own check would depend on bytes that weren't sent; a ROM where one doesn't is refused.
///
/// Credit: Jengacat / FastECU (GPL-3.0).
/// </summary>
public static class DensoFlasher
{
    private const int Page = 0x100;
    private const int EngineReq = 0x7E0;

    /// <summary>0x34 / 0x35 arguments: format 0x04, 4-byte address, 4-byte length, both the ECU's own.</summary>
    public static byte[] WindowArgs(RomLayout e)
    {
        uint at = e.CpuBase + (uint)e.CodeStart, n = (uint)e.CodeLength;
        return new byte[] { 0x04, 0x44, (byte)(at >> 24), (byte)(at >> 16), (byte)(at >> 8), (byte)at, (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n };
    }

    /// <summary>What FastECU sends to quiet the car before the key, in its order. Nothing waits on the answers.</summary>
    public static (int Id, byte[] Payload)[] QuietFrames(RomLayout e) => new (int, byte[])[]
    {
        (EngineReq, new byte[] { 0x10, 0x5F }),
        (0x7A2, new byte[] { 0x10, 0xC0 }),
        (EngineReq, new byte[] { 0x10, 0x63 }),
        (0x7DF, new byte[] { 0x10, 0x03 }),
        (0x7E1, new byte[] { 0x10, (byte)(e.CpuBase == 0 ? 0x03 : 0x63) }),
        (0x7B0, new byte[] { 0x10, 0x03 }),
        (0x7B0, new byte[] { 0x85, 0x02 }),
        (0x7DF, new byte[] { 0x85, 0x02 }),
        (0x7B0, new byte[] { 0x85, 0x02 }),
        (0x7DF, new byte[] { 0x85, 0x02 }),
        (0x7DF, new byte[] { 0x28, 0x03, 0x01 }),
    };

    /// <summary>FastECU waits 50 ms after each quiet frame, then up to 200 ms for an answer.</summary>
    private const int QuietFrameWaitMs = 250;

    /// <summary>Asks whether the on-board kernel is running (10 5F → 50 5F). A running ECU just answers something else.</summary>
    public static async Task<DensoKernel> ProbeKernelAsync(EcuClient ecu, CancellationToken ct = default)
    {
        try
        {
            var r = await ecu.RequestAsync(new byte[] { 0x10, 0x5F }, 1500, ct: ct).ConfigureAwait(false);
            return Starts(r, 0x50, 0x5F) ? DensoKernel.Active : DensoKernel.NotActive;
        }
        catch (IsoTpException) { return DensoKernel.Silent; }
    }

    /// <summary>
    /// Gets the on-board kernel running. Changes nothing in the flash. <paramref name="onQuieted"/> is called just before
    /// the car's other modules are told to be quiet, so the caller can always wake them again.
    /// </summary>
    private static async Task EnterKernelAsync(EcuClient ecu, RomLayout e, Action<string>? onNote, Action onQuieted, CancellationToken ct)
    {
        onNote?.Invoke("Checking the ECU's on-board kernel…");
        var state = await ProbeKernelAsync(ecu, ct).ConfigureAwait(false);
        if (state == DensoKernel.Silent) state = await ProbeKernelAsync(ecu, ct).ConfigureAwait(false);
        switch (state)
        {
            case DensoKernel.Active: onNote?.Invoke("The on-board kernel is already running."); return;
            case DensoKernel.Silent: throw new FlashException("The ECU didn't answer. Check the cable and that the ignition is on. Nothing was changed.");
        }

        // 22 10 1D tells a car from a bare ECU on a bench: the 4th byte is FF on the bench.
        var r = await AskAsync(ecu, new byte[] { 0x22, 0x10, 0x1D }, 1500, "how it's connected", ct).ConfigureAwait(false);
        if (r.Length < 4 || !Starts(r, 0x62, 0x10))
            throw new FlashException($"This ECU doesn't answer like a Denso one ({CanBytes.ToHex(r)}). Nothing was changed.");
        bool inCar = r[3] != 0xFF;
        await Task.Delay(500, ct).ConfigureAwait(false);

        byte jump;
        if (inCar)
        {
            onNote?.Invoke("Quieting the car's other modules…");
            onQuieted();
            foreach (var (id, payload) in QuietFrames(e))
            {
                try { await ecu.Link.SendUnacknowledgedAsync(id, id + 8, payload, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch { /* best effort, like FastECU */ }
                await Task.Delay(QuietFrameWaitMs, ct).ConfigureAwait(false);
            }

            await UnlockAsync(ecu, onNote, ct).ConfigureAwait(false);

            r = await AskAsync(ecu, new byte[] { 0x10, 0x5F }, 2000, "for programming mode", ct).ConfigureAwait(false);
            if (!Starts(r, 0x50, 0x63)) throw Refused("programming mode (10 5F)", r);
            r = await AskAsync(ecu, new byte[] { 0x22, 0x10, 0x1D }, 2000, "whether it's ready", ct).ConfigureAwait(false);
            if (!Starts(r, 0x62, 0x10)) throw Refused("the ready check (22 10 1D)", r);
            jump = 0x62;
        }
        else
        {
            onNote?.Invoke("This ECU is on a bench. Opening its programming session…");
            r = await AskAsync(ecu, new byte[] { 0x10, 0x43 }, 2000, "for a programming session", ct).ConfigureAwait(false);
            if (!Starts(r, 0x50, 0x43)) throw Refused("the programming session (10 43)", r);
            await UnlockAsync(ecu, onNote, ct).ConfigureAwait(false);
            jump = 0x42;
        }

        // Sent once, like FastECU: the answer can take a while, and the kernel shouldn't get the request a second time.
        onNote?.Invoke("Starting the on-board kernel…");
        r = await AskAsync(ecu, new byte[] { 0x10, jump }, 5000, "to start its kernel", ct).ConfigureAwait(false);
        if (!Starts(r, 0x50, jump)) throw Refused($"the kernel start (10 {jump:X2})", r);
    }

    /// <summary>
    /// Reads the whole ROM through the on-board kernel: a full image with 0xFF in the boot area and the last 256 bytes,
    /// the same file FastECU makes. Afterwards the car's modules are woken and the ECU is sent back to normal, also
    /// when the read is stopped or fails.
    /// </summary>
    public static async Task<byte[]> ReadRomAsync(
        EcuClient ecu, RomLayout e, Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default)
    {
        bool quieted = false, inKernel = false, stopped = false;
        try
        {
            try { await EnterKernelAsync(ecu, e, onNote, () => quieted = true, ct).ConfigureAwait(false); }
            catch (FlashException x) { throw new RomReadException(x.Message.Replace(" Nothing was changed.", "")); }
            catch (SecurityAccessException x) { throw new RomReadException(x.Message); }
            inKernel = true;

            try
            {
                // FastECU reads on from the 4 MB ECU whatever numbers come with its yes, so only the yes counts there.
                bool strict = e != RomLayout.Mpc5746;
                await OpenWindowAsync(ecu, e, 0x34, strict ? new byte[] { 0x74, 0x20, 0x01, 0x05 } : new byte[] { 0x74 }, ct).ConfigureAwait(false);
                await OpenWindowAsync(ecu, e, 0x35, strict ? new byte[] { 0x75, 0x20, 0x01, 0x01 } : new byte[] { 0x75 }, ct).ConfigureAwait(false);
            }
            catch (FlashException x) { throw new RomReadException(x.Message.Replace(" Nothing was changed.", "")); }

            onNote?.Invoke("Reading the ROM…");
            var cipher = new byte[e.CodeLength];
            for (int off = 0; off < e.CodeLength; off += Page)
            {
                ct.ThrowIfCancellationRequested();
                int addr = e.CodeStart + off;
                var page = await ReadPageAsync(ecu, e.CpuBase + (uint)addr, ct).ConfigureAwait(false)
                    ?? throw new RomReadException($"The ECU stopped answering at 0x{addr:X6}. Check the cable and try again.", address: addr);
                page.CopyTo(cipher, off);
                if (off % (Page * 32) == 0 || off + Page >= e.CodeLength) onProgress?.Invoke((double)(off + Page) / e.CodeLength);
            }
            stopped = await StopAsync(ecu, ct).ConfigureAwait(false);   // the data is already here, so a missing answer doesn't spoil it

            var rom = new byte[e.Size];
            Array.Fill(rom, (byte)0xFF);
            DensoSh72531.DecryptPayload(cipher).CopyTo(rom, e.CodeStart);
            return rom;
        }
        finally
        {
            if (inKernel && !stopped) try { await StopAsync(ecu, CancellationToken.None).ConfigureAwait(false); } catch { }
            if (quieted) await SubaruFlasher.WakeCarAsync(ecu).ConfigureAwait(false);
            if (inKernel) try { await ecu.RequestAsync(new byte[] { 0x10, 0x01 }, 500).ConfigureAwait(false); } catch { /* it may need the ignition switched off and on */ }
        }
    }

    /// <summary>One 256-byte page, tried 4 times. A short or long answer would shift everything after it, so the length must be exact.</summary>
    private static async Task<byte[]?> ReadPageAsync(EcuClient ecu, uint addr, CancellationToken ct)
    {
        var req = new byte[] { 0xB7, (byte)(addr >> 24), (byte)(addr >> 16), (byte)(addr >> 8), (byte)addr };
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0) await Task.Delay(50 * attempt, ct).ConfigureAwait(false);
            try
            {
                var r = await ecu.RequestAsync(req, 2000, ct: ct).ConfigureAwait(false);
                if (r.Length == 1 + Page && r[0] == 0xF7) return r[1..];
            }
            catch (IsoTpException) { /* ask again */ }
        }
        return null;
    }

    /// <summary>
    /// A backup. One read whose own checksums add up is proof enough, as on the WRX; otherwise it's read again and compared.
    /// </summary>
    public static async Task<RomBackup> BackupAsync(
        EcuClient ecu, RomLayout e, Action<string>? onNote = null, Action<string, double>? onProgress = null, CancellationToken ct = default)
    {
        var first = await ReadRomAsync(ecu, e, onNote, p => onProgress?.Invoke("Reading ROM", p), ct).ConfigureAwait(false);
        if (RomReader.SelfVerifies(first)) return new RomBackup(first, null);

        onNote?.Invoke("The ROM's own checksum didn't confirm the read, so it's being read again to compare…");
        var second = await ReadRomAsync(ecu, e, onNote, p => onProgress?.Invoke("Reading again to check", p), ct).ConfigureAwait(false);
        if (!first.AsSpan().SequenceEqual(second))
            throw new RomReadException("The two reads don't match. Check the cable and try again.");
        return new RomBackup(first, null);
    }

    /// <summary>
    /// Writes <paramref name="fullRom"/> (a full image, checksums already right) to the ECU and has the ECU check it. Returns
    /// the bytes written. <paramref name="testOnly"/>: stop before the erase and put the car back to normal. Can be cancelled up to the erase, never after it. <paramref name="recovering"/>: only go on if
    /// the ECU is already waiting in its kernel. <see cref="EcuFlasher"/> runs the other safety checks before calling this.
    /// </summary>
    public static async Task<int> WriteRomAsync(
        EcuClient ecu, RomLayout e, byte[] fullRom, bool recovering = false,
        Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default, bool testOnly = false)
    {
        if (fullRom.Length != e.Size)
            throw new FlashException($"A {e.Name} ROM is {e.Size:N0} bytes and this one is {fullRom.Length:N0}. Nothing was changed.");
        if (!ecu.Link.Wired || !ecu.Link.CanWriteTunes)
            throw new FlashException("Writing a tune is only allowed over a wired cable, never Bluetooth. Nothing was changed.");
        if (!e.Checksum.IsValid(fullRom))
            throw new FlashException("This ROM's checksums aren't right. Nothing was changed.");
        if (((SubaruDbwChecksum)e.Checksum).Entries(fullRom).Any(x => x.Start < e.CodeStart || x.End >= e.CodeStart + e.CodeLength))
            throw new FlashException("One of this ROM's checksums covers an area RayTuned doesn't write, so the ECU's check couldn't be trusted. Nothing was changed.");

        // The cipher works on 4-byte words and the window is word-aligned, so this is what FastECU sends.
        var cipher = DensoSh72531.EncryptPayload(fullRom.AsSpan(e.CodeStart, e.CodeLength));
        bool quieted = false, erased = false, done = false;
        try
        {
            if (recovering)
            {
                if (await ProbeKernelAsync(ecu, ct).ConfigureAwait(false) != DensoKernel.Active)
                    throw new FlashException("The ECU isn't waiting in its on-board kernel. Nothing was changed.");
            }
            else await EnterKernelAsync(ecu, e, onNote, () => quieted = true, ct).ConfigureAwait(false);

            onNote?.Invoke("Opening the flash for writing…");
            await OpenWindowAsync(ecu, e, 0x34, new byte[] { 0x74, 0x20, 0x01, 0x05 }, ct).ConfigureAwait(false);

            if (testOnly)
            {
                // Out again the way a read ends.
                await StopAsync(ecu, ct).ConfigureAwait(false);
                onNote?.Invoke(SubaruFlasher.TestPassedNote);
                return 0;
            }

            // Last chance to stop: from here the ECU has no working program until the write finishes.
            ct.ThrowIfCancellationRequested();
            ct = CancellationToken.None;
            erased = true;
            onNote?.Invoke(SubaruFlasher.ErasingNote);
            await RoutineAsync(ecu, new byte[] { 0x31, 0x01, 0x02, 0x01, 0xFF, 0xFF, 0xFF, 0xFF }, 30_000, "erase").ConfigureAwait(false);

            onNote?.Invoke("Writing…");
            for (int off = 0; off < e.CodeLength; off += Page)
            {
                await WritePageAsync(ecu, e, e.CodeStart + off, cipher.AsMemory(off, Page)).ConfigureAwait(false);
                if (off % (Page * 32) == 0 || off + Page >= e.CodeLength) onProgress?.Invoke((double)(off + Page) / e.CodeLength);
            }

            if (!await StopAsync(ecu, ct).ConfigureAwait(false))
                throw new FlashException("The ECU never confirmed the end of the write (0x37). " + AfterErase);
            await Task.Delay(100, ct).ConfigureAwait(false);

            onNote?.Invoke("Verifying the ECU's checksum…");
            await RoutineAsync(ecu, new byte[] { 0x31, 0x01, 0x02, 0x02, 0x01 }, 15_000, "checksum check").ConfigureAwait(false);
            done = true;
            return e.CodeLength;
        }
        catch (SecurityAccessException x) { throw new FlashException($"Couldn't unlock the ECU: {x.Message} Nothing was changed."); }
        finally
        {
            // Waking the car sends every module, the engine ECU too, back to its normal session. After a write that failed
            // the ECU has to stay in its kernel for the next try, so the car stays quiet until a write succeeds.
            if (done || (quieted && !erased))
            {
                onNote?.Invoke("Waking the car's other modules…");
                await SubaruFlasher.WakeCarAsync(ecu).ConfigureAwait(false);
            }
            if (testOnly) try { await ecu.RequestAsync(new byte[] { 0x10, 0x01 }, 500).ConfigureAwait(false); } catch { /* it may need the ignition switched off and on */ }
        }
    }

    // ---- building blocks ----

    private const string AfterErase = "Leave the ignition on and write again. If it won't connect, load your backup and use Recover a stuck ECU.";

    /// <summary>Sends one page until the kernel acknowledges it (F6). Sending the same bytes to the same address again is harmless.</summary>
    private static async Task WritePageAsync(EcuClient ecu, RomLayout layout, int offset, ReadOnlyMemory<byte> data)
    {
        uint addr = layout.CpuBase + (uint)offset;
        var req = new byte[5 + Page];
        req[0] = 0xB6;
        req[1] = (byte)(addr >> 24); req[2] = (byte)(addr >> 16); req[3] = (byte)(addr >> 8); req[4] = (byte)addr;
        data.CopyTo(req.AsMemory(5));
        string last = "no answer";
        for (int attempt = 0; attempt < 4; attempt++)
        {
            // A late answer to this try must not be taken for the next one's: wait, and the next request clears what came.
            if (attempt > 0) await Task.Delay(100 * attempt).ConfigureAwait(false);
            try
            {
                var r = await ecu.RequestAsync(req, 3000).ConfigureAwait(false);
                if (r.Length >= 1 && r[0] == 0xF6) return;
                last = CanBytes.ToHex(r);
            }
            catch (IsoTpException e) { last = e.Message; }
        }
        throw new FlashException($"The ECU stopped taking the write at 0x{offset:X6} ({last}). {AfterErase}");
    }

    /// <summary>
    /// Runs a kernel routine once and waits for 71 01 02. "Busy" answers (7F 31 78) are waited through. It isn't repeated:
    /// a second erase would throw away the first one's answer, and asking again can't change a checksum.
    /// </summary>
    private static async Task RoutineAsync(EcuClient ecu, byte[] request, int timeoutMs, string what)
    {
        byte[] r;
        try { r = await ecu.RequestAsync(request, timeoutMs).ConfigureAwait(false); }
        catch (IsoTpException e) { throw new FlashException($"The ECU didn't answer the {what}: {e.Message}. {AfterErase}"); }
        if (r.Length >= 3 && r[0] == 0x71 && r[1] == 0x01 && r[2] == 0x02) return;
        int? nrc = r.Length >= 3 && r[0] == 0x7F ? r[2] : null;
        throw new FlashException(nrc == 0x22 && what == "checksum check"
            ? $"ROM checksum error: the ECU reports that what was written doesn't add up (NRC 0x22). {AfterErase}"
            : $"The ECU refused the {what} ({CanBytes.ToHex(r)}). {AfterErase}", nrc);
    }

    private static async Task UnlockAsync(EcuClient ecu, Action<string>? onNote, CancellationToken ct)
    {
        onNote?.Invoke("Unlocking the ECU…");
        try { await SecurityAccess.UnlockAsync(ecu, 0x61, DensoSeedKey.Instance, ct).ConfigureAwait(false); }
        catch (IsoTpException) { throw new FlashException("The ECU stopped answering while it was being unlocked. Nothing was changed."); }
    }

    private sealed class DensoSeedKey : ISeedKeyAlgorithm
    {
        public static readonly DensoSeedKey Instance = new();
        public byte[] ComputeKey(byte[] seed) => seed.Length == 4 ? DensoSh72531.SeedKey(seed)
            : throw new SecurityAccessException($"The ECU sent a {seed.Length}-byte seed; this ECU's is 4 bytes.");
    }

    /// <summary>End of transfer (0x37 → 0x77), asked up to 6 times.</summary>
    private static async Task<bool> StopAsync(EcuClient ecu, CancellationToken ct)
    {
        for (int i = 0; i < 6; i++)
        {
            if (i > 0) await Task.Delay(200, ct).ConfigureAwait(false);
            try
            {
                var r = await ecu.RequestAsync(new byte[] { 0x37 }, 1000, ct: ct).ConfigureAwait(false);
                if (r.Length >= 1 && r[0] == 0x77) return true;
            }
            catch (IsoTpException) { /* ask again */ }
        }
        return false;
    }

    private static async Task OpenWindowAsync(EcuClient ecu, RomLayout e, byte service, byte[] want, CancellationToken ct)
    {
        var r = await AskAsync(ecu, WindowArgs(e).Prepend(service).ToArray(), 3000, "to open its flash", ct).ConfigureAwait(false);
        if (!Starts(r, want)) throw Refused($"the flash window (0x{service:X2})", r);
    }

    private static async Task<byte[]> AskAsync(EcuClient ecu, byte[] request, int timeoutMs, string what, CancellationToken ct)
    {
        try { return await ecu.RequestAsync(request, timeoutMs, ct: ct).ConfigureAwait(false); }
        catch (IsoTpException) { throw new FlashException($"The ECU stopped answering when asked {what}. Nothing was changed."); }
    }

    private static FlashException Refused(string what, byte[] answer) =>
        new($"The ECU refused {what}: {CanBytes.ToHex(answer)}. Nothing was changed.", answer.Length >= 3 && answer[0] == 0x7F ? answer[2] : null);

    private static bool Starts(byte[] r, params byte[] want) => r.Length >= want.Length && r.AsSpan(0, want.Length).SequenceEqual(want);
}
