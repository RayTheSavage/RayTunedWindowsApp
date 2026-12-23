namespace RayTuned.Core;

/// <summary>
/// Writes the code region of a Hitachi turbo ROM (SH72543R, SH72544R, SH7059) to the engine ECU over its own bootloader,
/// in the sequence grounded in FastECU's own source: vendor session 0x43 → SecurityAccess unlock → vendor kernel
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
    /// <summary>The progress note sent as the erase begins — the point of no return.</summary>
    public const string ErasingNote = "Erasing the ECU…";

    /// <summary>The note a test write ends with.</summary>
    public const string TestPassedNote = "The ECU is ready to be written. Stopping before the erase: nothing was changed.";

    /// <summary>FastECU's size check: the next bigger window this ECU must refuse. The 2.5 MB ECU is the biggest.</summary>
    private static int? BiggerWindow(RomLayout layout) =>
        layout == RomLayout.Wrx2Mb ? RomLayout.Wrx2_5Mb.CodeLength : layout == RomLayout.Sh7059 ? 0x1F0000 : null;

    /// <summary>The 4 bytes at the start of the code as the flash holds them (plaintext). An SSM read returns this on real silicon.</summary>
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
    /// Is the ECU sitting in its onboard kernel? A bare RequestDownload for the code window, with no session
    /// first: a healthy ECU refuses it (7F 34), the kernel takes it (74 20), a dead or unpowered ECU says nothing.
    /// It opens a window but never erases or writes. The 2.5 MB ECU is asked for the 2 MB window, which it takes too.
    /// </summary>
    public static Task<UdsFlash.DownloadProbe> ProbeKernelAsync(EcuClient ecu, RomLayout layout, CancellationToken ct = default)
    {
        var w = layout == RomLayout.Wrx2_5Mb ? RomLayout.Wrx2Mb : layout;
        return UdsFlash.ProbeDownloadWindowAsync(ecu, w.CodeStart, w.CodeLength, ct);
    }

    /// <summary>
    /// Confirms the connected ECU is the kind the file is for, from the 4 bytes where its code starts, or throws: a write
    /// needs a yes, not just no evidence against. Read over SSM on a 2013–2018 ECU; a 2019–2021 one doesn't
    /// answer that, so it's read over UDS after the same unlock a ROM backup uses. An ECU already waiting in its kernel
    /// (an interrupted write being tried again) can't answer either read, and being in that kernel is itself the proof.
    /// </summary>
    public static async Task ConfirmEcuTypeAsync(EcuClient ecu, EngineProfile profile, RomLayout layout, CancellationToken ct = default)
    {
        byte[]? bytes = null;
        try { bytes = await Ssm.ReadBlockAsync(ecu, layout.CodeStart, 4, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch { /* no answer over SSM */ }

        if (bytes == null)
        {
            if (await ProbeKernelAsync(ecu, layout, ct).ConfigureAwait(false) == UdsFlash.DownloadProbe.Accepted) return;
            bytes = await ReadTypeOverUdsAsync(ecu, profile, layout, ct).ConfigureAwait(false);
        }
        // Only the 5555 marker is known for certain on the SH7059; the other two hold the same 4 bytes on every ROM.
        bool ok = layout == RomLayout.Sh7059 ? bytes.AsSpan(0, 2).SequenceEqual(Sh72543IdPlaintext.AsSpan(0, 2))
            : bytes.AsSpan().SequenceEqual(Sh72543IdPlaintext) || bytes.AsSpan().SequenceEqual(Sh72543IdEncrypted);
        if (!ok)
            throw new FlashException($"The ECU returned a different signature at 0x{layout.CodeStart:X4}, so it isn't the {layout.Name} this file is for. Won't write. Nothing was changed.");
    }

    private static async Task<byte[]> ReadTypeOverUdsAsync(EcuClient ecu, EngineProfile profile, RomLayout layout, CancellationToken ct)
    {
        try
        {
            await UdsFlash.SessionControlAsync(ecu, 0x03, ct).ConfigureAwait(false);
            await SecurityAccess.UnlockAsync(ecu, 1, profile.Algorithm(1), ct).ConfigureAwait(false);
            return await UdsFlash.ReadMemoryByAddressAsync(ecu, layout.CodeStart, 4, ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            throw new FlashException($"RayTuned couldn't confirm the ECU's type, so it won't write. Nothing was changed. ({e.Message.TrimEnd('.')}.)");
        }
        finally
        {
            try
            {
                using var cts = new CancellationTokenSource(2000);
                await UdsFlash.SessionControlAsync(ecu, 0x01, cts.Token).ConfigureAwait(false);
            }
            catch { /* best effort */ }
        }
    }

    /// <summary>
    /// Writes <paramref name="codeData"/> (exactly <paramref name="layout"/>.CodeLength bytes, the plaintext code
    /// region) to the ECU, encrypting the whole region with <paramref name="cipher"/> first. Unlocks with
    /// <paramref name="profile"/> at <paramref name="level"/>. Returns the number of bytes written.
    /// <paramref name="testOnly"/> does everything up to the erase and stops there, like FastECU's test write.
    /// </summary>
    public static async Task<int> WriteRomCodeAsync(
        EcuSession session, RomLayout layout, byte[] codeData, IFlashBlockCipher cipher,
        EngineProfile profile, int level = 1,
        Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default, bool testOnly = false)
    {
        if (codeData.Length != layout.CodeLength)
            throw new ArgumentException($"The code of the {layout.Name} is {layout.CodeLength} bytes, got {codeData.Length}.");

        var ecu = session.Ecu;
        int baseAddress = layout.CodeStart;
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
            bool kernelAlive = await UdsFlash.ProbeDownloadWindowAsync(ecu, baseAddress, layout.CodeLength, ct).ConfigureAwait(false) == UdsFlash.DownloadProbe.Accepted;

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

            // Wrong-model guard: a bigger window than this ROM needs must be refused (7F 34). An ECU that takes it is a
            // bigger one, and this ROM would only fill part of it: stop before the erase. (A ROM that's too big for the
            // ECU is caught by the window request below.)
            if (BiggerWindow(layout) is int bigger)
            {
                switch (await UdsFlash.ProbeDownloadWindowAsync(ecu, baseAddress, bigger, ct).ConfigureAwait(false))
                {
                    case UdsFlash.DownloadProbe.Accepted:
                        throw new FlashException($"This ECU holds a bigger ROM than this {layout.SizeText} file, so it's the wrong ROM for it. Nothing was erased.");
                    case UdsFlash.DownloadProbe.Refused:
                        break; // the right size
                    default:
                        throw new FlashException("Couldn't confirm the ECU's flash size before writing. Stopping rather than risk a wrong-size flash. Nothing was erased.");
                }
            }

            onNote?.Invoke("Opening the flash for writing…");
            await UdsFlash.RequestDownloadWindowAsync(ecu, baseAddress, layout.CodeLength,
                (0x34, $" — the ECU refused a {layout.SizeText} ROM, so it's most likely a smaller ECU or the wrong ROM. Nothing was erased."), ct).ConfigureAwait(false);

            if (testOnly)
            {
                onNote?.Invoke(TestPassedNote);
                return 0;
            }

            // Last chance to stop. From here on the ECU has no working ROM until the write finishes, so a cancel is ignored:
            // stopping half-way is the one thing guaranteed to leave the car unable to start.
            ct.ThrowIfCancellationRequested();
            ct = CancellationToken.None;
            onNote?.Invoke(ErasingNote);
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
            if (carQuieted || testOnly)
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

    /// <summary>Tells the car's other modules to talk again. Always runs to the end, and never throws.</summary>
    public static Task WakeCarAsync(EcuClient ecu) => BroadcastAsync(ecu, wake: true, CancellationToken.None);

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
    /// moves the ECU to session 03 — key, then 10 02. If the seed request gets no answer, or is refused, the ECU didn't take
    /// the broadcast 10 03, so 7E0 10 03 is sent directly (as the Android app does). True = in; false = 10 02 refused for another reason.
    /// </summary>
    private static async Task<bool> InCarEntryAsync(EcuClient ecu, EngineProfile profile, int level, Action<string>? onNote, CancellationToken ct)
    {
        onNote?.Invoke("Bench way refused — using the in-car way. Quieting the car's other modules…");
        await BroadcastAsync(ecu, wake: false, ct).ConfigureAwait(false);

        onNote?.Invoke("Unlocking the ECU…");
        try { await SecurityAccess.UnlockAsync(ecu, level, profile.Algorithm(level), ct).ConfigureAwait(false); }
        catch (Exception e) when (e is IsoTpException or SecurityAccessException { SeedRefused: true })
        {
            onNote?.Invoke("The ECU didn't take the broadcast session — asking for the extended session (10 03) directly…");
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
            if (i > 0) await Task.Delay(150, ct).ConfigureAwait(false); // or 20 quick refusals use up every try at once
            try { await step().ConfigureAwait(false); return true; }
            catch (OperationCanceledException) { throw; }
            catch (FlashException) { /* try again */ }
            catch (IsoTpException) { /* try again */ }
        }
        return false;
    }

    private static long NowMs() => System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;
}
