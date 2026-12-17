namespace RayTuned.Core;

/// <summary>
/// A writable flash region of the SH72543/SH72544 (FA20DIT) ECU: the code region, addressed by the ROM
/// file's own 0-based offset (starting at <see cref="SubaruFlasher.CodeStart"/>). The protected boot area
/// (0x0000–0x6000) is never written.
/// </summary>
public sealed record FlashRegion(string Name, int Size, int FullSize)
{
    /// <summary>2015–2018 WRX (SH72543), 2 MB: 0x1FA000 code bytes after the 0x6000 boot area.</summary>
    public static readonly FlashRegion RomCode2Mb = new("2 MB (2015–2018)", 0x1FA000, 0x200000);

    /// <summary>2019–2021 WRX (SH72544), 2.5 MB.</summary>
    public static readonly FlashRegion RomCode2_5Mb = new("2.5 MB (2019–2021)", 0x27A000, 0x280000);

    public static readonly IReadOnlyList<FlashRegion> All = new[] { RomCode2Mb, RomCode2_5Mb };
}

/// <summary>
/// Writes the code region of an FA20DIT ROM to the engine ECU over the SH72543/SH72544 bootloader, in the
/// sequence grounded in FastECU's own source: vendor session 0x43 → SecurityAccess unlock → vendor kernel
/// session 0x42 → one RequestDownload for the whole region → erase (routine 0x0201) → per-256-byte
/// SubaruTransferRequest (0xB6) of SSM4-encrypted blocks → RequestTransferExit → checksum verify (routine
/// 0x0202). Every block's reply is checked and retried (idempotent: the same block to the same address),
/// and a keep-alive goes out if the link stalls between blocks.
///
/// This sequence is confirmed from the real bootloader's source but NOT yet verified on a running ECU, which
/// is exactly why a known-good stock backup is mandatory before any write (see <see cref="WritePreflight"/>).
/// </summary>
public static class SubaruFlasher
{
    /// <summary>Where the code region starts in a full image (after the 3 protected boot blocks).</summary>
    public const int CodeStart = 0x6000;

    /// <summary>The 4 bytes at 0x6000 as the flash holds them (plaintext). An SSM read returns this on real silicon.</summary>
    public static readonly byte[] Sh72543IdPlaintext = { 0x55, 0x55, 0xFF, 0xFF };

    /// <summary>The same 4 bytes in their SSM4-encrypted form, accepted in case an adapter returns the raw flash.</summary>
    public static readonly byte[] Sh72543IdEncrypted = { 0xF1, 0x35, 0xFA, 0x11 };

    private const int WriteSession = 0x43;
    private const int KernelSession = 0x42;
    private const int EraseRoutine = 0x0201;
    private static readonly byte[] EraseParams = { 0x0F, 0xFF, 0xFF, 0xFF };
    private const int ChecksumRoutine = 0x0202;
    private static readonly byte[] ChecksumParams = { 0x01 };
    private const int Block = 0x100;

    /// <summary>
    /// Is the ECU sitting in its onboard kernel? A bare RequestDownload for the 2 MB code window, with no session
    /// first: a healthy ECU refuses it (7F 34), the kernel takes it (74 20), a dead or unpowered ECU says nothing.
    /// It opens a window but never erases or writes.
    /// </summary>
    public static Task<UdsFlash.DownloadProbe> ProbeKernelAsync(EcuClient ecu, CancellationToken ct = default)
        => UdsFlash.ProbeDownloadWindowAsync(ecu, CodeStart, FlashRegion.RomCode2Mb.Size, ct);

    /// <summary>
    /// Best-effort confirm that the connected ECU is the SH72543/SH72544 the FA20DIT key applies to, by
    /// reading 4 bytes at 0x6000 over SSM: true = the expected signature, false = a different one (don't
    /// write), null = couldn't read it (SSM isn't the FastECU read path, so a failure here isn't proof of a
    /// wrong ECU — the calibration-ID → key match is the real guarantee).
    /// </summary>
    public static async Task<bool?> ConfirmEcuIdentityAsync(EcuClient ecu, CancellationToken ct = default)
    {
        byte[]? bytes;
        try { bytes = await Ssm.ReadBlockAsync(ecu, 0x6000, 4, ct).ConfigureAwait(false); }
        catch { return null; }
        if (bytes == null) return null;
        return bytes.AsSpan().SequenceEqual(Sh72543IdPlaintext) || bytes.AsSpan().SequenceEqual(Sh72543IdEncrypted);
    }

    /// <summary>
    /// Writes <paramref name="codeData"/> (exactly <paramref name="region"/>.Size bytes — the plaintext code
    /// region) to the ECU, encrypting the whole region with <paramref name="cipher"/> first. Unlocks with
    /// <paramref name="profile"/> at <paramref name="level"/>. Returns the number of bytes written.
    /// </summary>
    public static async Task<int> WriteRomCodeAsync(
        EcuSession session, FlashRegion region, byte[] codeData, IFlashBlockCipher cipher,
        EngineProfile profile, int level = 1,
        Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default)
    {
        if (codeData.Length != region.Size)
            throw new ArgumentException($"{region.Name} is {region.Size} bytes, got {codeData.Length}.");

        var ecu = session.Ecu;
        int baseAddress = CodeStart;
        // The image-size guard (data must be exactly the region size, so the kernel's single erase-the-whole-
        // window step can't leave flash half-written) is enforced by the length check above.
        var toSend = cipher.Encrypt(codeData);
        bool carQuieted = false;

        try
        {
            // fd801dc boot-loop recovery: an interrupted write leaves the ECU stuck in its onboard kernel. A
            // healthy ECU refuses a bare RequestDownload before a session (7F 34); one already in the kernel
            // accepts it (74 20). When it's already live, skip the session/security/jump handshake it won't take
            // again and go straight to re-opening the window and rewriting.
            bool kernelAlive = await UdsFlash.ProbeDownloadWindowAsync(ecu, baseAddress, region.Size, ct).ConfigureAwait(false) == UdsFlash.DownloadProbe.Accepted;

            if (!kernelAlive)
            {
                // Bench way first (10 43 / key / 10 42); if the ECU refuses it, the in-car way (quiet the car,
                // 10 03 / key / 10 02). Marked before the first quiet frame so the finally below always wakes the car.
                if (!await BenchEntryAsync(ecu, profile, level, onNote, ct).ConfigureAwait(false))
                {
                    carQuieted = true;
                    if (!await InCarEntryAsync(ecu, profile, level, onNote, ct).ConfigureAwait(false))
                        throw new FlashException("The ECU refused both ways into its programming session (10 43 and 10 02). Nothing was erased.");
                    await Task.Delay(900, ct).ConfigureAwait(false); // the captured dealer tool's pause between 50 02 and the window request
                }
            }
            else
            {
                onNote?.Invoke("ECU is already in its kernel (recovering an interrupted write)…");
            }

            // fd801dc wrong-model guard (2 MB image only): a real 2 MB chip refuses the 2.5 MB window (7F 34);
            // a 2.5 MB chip accepts it. If accepted, this is a 2.5 MB ECU and a 2 MB ROM would under-flash it —
            // stop before the erase. (A 2.5 MB image on a 2 MB chip is caught by the window request below.)
            if (region == FlashRegion.RomCode2Mb)
            {
                switch (await UdsFlash.ProbeDownloadWindowAsync(ecu, baseAddress, FlashRegion.RomCode2_5Mb.Size, ct).ConfigureAwait(false))
                {
                    case UdsFlash.DownloadProbe.Accepted:
                        throw new FlashException("This ECU accepted a 2.5 MB flash window but the ROM is 2 MB — it's a 2.5 MB ECU and this is the wrong ROM. Nothing was erased.");
                    case UdsFlash.DownloadProbe.Refused:
                        break; // genuinely a 2 MB chip — proceed
                    default:
                        throw new FlashException("Couldn't confirm the ECU's flash size before writing. Stopping rather than risk a wrong-size flash. Nothing was erased.");
                }
            }

            onNote?.Invoke("Opening the flash for writing…");
            var refusalHint = region == FlashRegion.RomCode2_5Mb
                ? (0x34, " — the ECU rejected the full 2.5 MB window, so it's most likely a 2 MB SH72543R or the wrong ROM. Nothing was erased.")
                : ((int, string)?)null;
            await UdsFlash.RequestDownloadWindowAsync(ecu, baseAddress, region.Size, refusalHint, ct).ConfigureAwait(false);

            onNote?.Invoke("Erasing the ROM…");
            await UdsFlash.RoutineControlAsync(ecu, UdsFlash.RoutineStart, EraseRoutine, EraseParams, ct: ct).ConfigureAwait(false);

            onNote?.Invoke("Writing…");
            int offset = 0;
            long lastKeepAlive = NowMs();
            while (offset < toSend.Length)
            {
                ct.ThrowIfCancellationRequested();
                long now = NowMs();
                if (now - lastKeepAlive > 2000)
                {
                    try { await UdsFlash.TesterPresentAsync(ecu, ct).ConfigureAwait(false); } catch (OperationCanceledException) { throw; } catch { /* a missed keep-alive isn't fatal */ }
                    lastKeepAlive = now;
                }
                int n = Math.Min(Block, toSend.Length - offset);
                int address = baseAddress + offset;
                var chunk = toSend[offset..(offset + n)];

                Exception? lastError = null;
                bool sent = false;
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    if (attempt > 0) await Task.Delay(50 * attempt, ct).ConfigureAwait(false);
                    try { await UdsFlash.SubaruTransferRequestAsync(ecu, address, chunk, ct: ct).ConfigureAwait(false); sent = true; break; }
                    catch (OperationCanceledException) { throw; }
                    catch (FlashException e) { lastError = e; }
                    catch (IsoTpException e) { lastError = e; }
                }
                if (!sent)
                    throw new FlashException($"The ECU stopped answering writing the block at 0x{address:X6}: {lastError?.Message}. Stopping rather than risk a half-written ROM.");

                offset += n;
                lastKeepAlive = NowMs();
                onProgress?.Invoke((double)offset / toSend.Length);
            }

            if (!await RetryingAsync(20, () => UdsFlash.RequestTransferExitAsync(ecu, ct), ct).ConfigureAwait(false))
                throw new FlashException("The ECU never confirmed closing the transfer after the write.");

            await Task.Delay(100, ct).ConfigureAwait(false); // FastECU waits here before asking for the checksum
            onNote?.Invoke("Verifying the ECU's checksum…");
            await VerifyChecksumAsync(ecu, ct).ConfigureAwait(false);
        }
        catch (SecurityAccessException e)
        {
            throw new FlashException($"Couldn't unlock the ECU: {e.Message}");
        }
        finally
        {
            if (carQuieted)
            {
                // Always — on success, error or cancel — or the car's other modules stay silent after the flash.
                onNote?.Invoke("Waking the car's other modules…");
                await BroadcastAsync(ecu, wake: true, CancellationToken.None).ConfigureAwait(false);
            }
        }
        return codeData.Length;
    }

    // In-car entry, exactly as FastECU's FlashEcuSubaruHitachiSH72543rCan::broadcast_frames(): CAN id, payload
    // (sent as one ISO-TP single frame) and the wait after it.
    public static readonly (int Id, byte[] Payload, int WaitMs)[] QuietFrames =
    {
        (0x7A2, new byte[] { 0x10, 0xC0 }, 500),
        (0x7DF, new byte[] { 0x10, 0x03 }, 1000),       // functional 10 03 — also puts the ECU in session 03
        (0x7E1, new byte[] { 0x04 }, 50),
        (0x7B0, new byte[] { 0x10, 0x03 }, 50),
        (0x7B0, new byte[] { 0x85, 0x02 }, 50),         // ControlDTCSetting off
        (0x7DF, new byte[] { 0x85, 0x02 }, 200),
        (0x7B0, new byte[] { 0x85, 0x02 }, 50),
        (0x7DF, new byte[] { 0x85, 0x02 }, 200),
        (0x7DF, new byte[] { 0x28, 0x03, 0x01 }, 200),  // CommunicationControl: disable normal Rx/Tx
    };

    public static readonly (int Id, byte[] Payload, int WaitMs)[] AwakeFrames =
    {
        (0x7DF, new byte[] { 0x28, 0x00, 0x01 }, 50),  // CommunicationControl: enable again
        (0x7DF, new byte[] { 0x85, 0x01 }, 50),        // ControlDTCSetting on
        (0x7DF, new byte[] { 0x10, 0x01 }, 50),        // everyone back to the default session
    };

    private static async Task BroadcastAsync(EcuClient ecu, bool wake, CancellationToken ct)
    {
        foreach (var (id, payload, wait) in wake ? AwakeFrames : QuietFrames)
        {
            try { await ecu.Link.SendUnacknowledgedAsync(id, id + 8, payload, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!wake) { throw; }
            catch { /* best effort, like FastECU */ }
            try { await Task.Delay(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (wake) { }
        }
    }

    private static bool Positive(byte[] r, int sid, int sub) => r.Length >= 2 && r.U(0) == sid + 0x40 && r.U(1) == sub;
    private static bool SessionRefused(byte[] r) => r.Length >= 3 && r.U(0) == 0x7F && r.U(1) == 0x10;

    /// <summary>Bench way in: 10 43, key, 10 42. True = in; false = refused (try in-car); throws on anything else.</summary>
    private static async Task<bool> BenchEntryAsync(EcuClient ecu, EngineProfile profile, int level, Action<string>? onNote, CancellationToken ct)
    {
        onNote?.Invoke("Entering programming mode (bench way: 10 43 / 10 42)…");
        var r = await ecu.RequestAsync(new byte[] { 0x10, WriteSession }, 3000, ct: ct).ConfigureAwait(false);
        if (SessionRefused(r)) return false;
        if (!Positive(r, 0x10, WriteSession))
            throw new FlashException($"Unexpected answer to the bench session request (10 43): {CanBytes.ToHex(r)}. Nothing was erased.");
        onNote?.Invoke("Unlocking the ECU…");
        await SecurityAccess.UnlockAsync(ecu, level, profile.Algorithm(level), ct).ConfigureAwait(false);
        r = await ecu.RequestAsync(new byte[] { 0x10, KernelSession }, 3000, ct: ct).ConfigureAwait(false);
        if (Positive(r, 0x10, KernelSession)) return true;
        if (SessionRefused(r)) return false;
        throw new FlashException($"Unexpected answer to the programming session request (10 42): {CanBytes.ToHex(r)}. Nothing was erased.");
    }

    /// <summary>
    /// In-car way in (FastECU's enter_kernel_session in_car): quiet the other modules — their functional 10 03 also
    /// moves the ECU to session 03 — key, then 10 02. If the seed request gets no answer the ECU didn't take the
    /// broadcast 10 03, so 7E0 10 03 is sent directly. True = in; false = 10 02 refused for another reason.
    /// </summary>
    private static async Task<bool> InCarEntryAsync(EcuClient ecu, EngineProfile profile, int level, Action<string>? onNote, CancellationToken ct)
    {
        onNote?.Invoke("Bench way refused — using the in-car way. Quieting the car's other modules…");
        await BroadcastAsync(ecu, wake: false, ct).ConfigureAwait(false);

        onNote?.Invoke("Unlocking the ECU…");
        try { await SecurityAccess.UnlockAsync(ecu, level, profile.Algorithm(level), ct).ConfigureAwait(false); }
        catch (IsoTpException)
        {
            onNote?.Invoke("No answer to the seed request — asking for the extended session (10 03) directly…");
            var s = await ecu.RequestAsync(new byte[] { 0x10, 0x03 }, 3000, ct: ct).ConfigureAwait(false);
            if (!Positive(s, 0x10, 0x03))
                throw new FlashException($"Unexpected answer to the extended session request (10 03): {CanBytes.ToHex(s)}. Nothing was erased.");
            await SecurityAccess.UnlockAsync(ecu, level, profile.Algorithm(level), ct).ConfigureAwait(false);
        }

        onNote?.Invoke("Entering programming mode (in-car way: 10 02)…");
        var r = await ecu.RequestAsync(new byte[] { 0x10, 0x02 }, 3000, ct: ct).ConfigureAwait(false);
        if (Positive(r, 0x10, 0x02)) return true;
        if (SessionRefused(r) && r.U(2) == 0x22)
            throw new FlashException("The ECU refused the programming session (10 02, conditions not correct): the battery voltage is out of range, or the engine is running or the car is moving. Nothing was erased.");
        if (SessionRefused(r)) return false;
        throw new FlashException($"Unexpected answer to the programming session request (10 02): {CanBytes.ToHex(r)}. Nothing was erased.");
    }

    /// <summary>
    /// The kernel's own check of what landed (31 01 02 02 01 → 71 01 02 02), retried up to 20 times for a flaky
    /// link — except NRC 0x22: that is the kernel saying the written flash doesn't add up, and asking again
    /// can't change it, so it stops at once instead of spending 20 tries (as the Android flasher does).
    /// </summary>
    private static async Task VerifyChecksumAsync(EcuClient ecu, CancellationToken ct)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (attempt > 0) await Task.Delay(150, ct).ConfigureAwait(false);
            try
            {
                await UdsFlash.RoutineControlAsync(ecu, UdsFlash.RoutineStart, ChecksumRoutine, ChecksumParams, ct: ct).ConfigureAwait(false);
                return;
            }
            catch (FlashException e) when (e.Nrc == ChecksumMismatchNrc)
            {
                throw new FlashException(
                    "ROM checksum error: the ECU reports the written flash does not add up (NRC 0x22). " +
                    "Keep the ignition on and write your backup back with Restore; if the car won't connect, use Recover a stuck ECU.",
                    ChecksumMismatchNrc);
            }
            catch (FlashException e) { last = e; }
            catch (IsoTpException e) { last = e; }
        }
        throw new FlashException($"The ECU's checksum never verified after the write: {last?.Message}");
    }

    private const int ChecksumMismatchNrc = 0x22;

    private static async Task<bool> RetryingAsync(int attempts, Func<Task> step, CancellationToken ct)
    {
        for (int i = 0; i < attempts; i++)
        {
            ct.ThrowIfCancellationRequested();
            try { await step().ConfigureAwait(false); return true; }
            catch (OperationCanceledException) { throw; }
            catch (FlashException) { /* try again */ }
            catch (IsoTpException) { /* try again */ }
        }
        return false;
    }

    private static long NowMs() => System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;
}
