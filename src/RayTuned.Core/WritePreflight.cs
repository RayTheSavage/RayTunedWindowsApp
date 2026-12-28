namespace RayTuned.Core;

/// <summary>A ROM file made ready to write: the full plaintext image, what kind of ECU it's for, and its calibration.</summary>
public sealed record WriteImage(RomLayout Layout, byte[] Full, string CalId)
{
    public CalFamily? Family => CalFamily.For(CalId);

    /// <summary>The cars it's for, in words: "the 2019–2021 Ascent".</summary>
    public string Cars => Family is { } f ? "the " + f.Cars : Layout.Car;

    /// <summary>Why this file is never written, or null.</summary>
    public string? NoWrite =>
        Family?.NoWrite ?? (Family?.Loader is int known && Bytes.U16(Full, 0x6010) is var needs && needs != known
            ? $"This ROM needs an ECU with other flashing code (0x{needs:X4}) than the one RayTuned knows how to write in {Cars} (0x{known:X4})." : null);
}

/// <summary>
/// The checks before the ECU's flash is erased. Once the erase starts the ECU holds no working ROM until the
/// write finishes. Writing is built unlocked (no bench-test gate). A stock backup is no longer read from the
/// ECU by this app — tuners get the user's backup file from the RayTuned Android app — so a backup is optional
/// here; when one is supplied it's validated as a restore point. The rest of the gates still apply: wired
/// cable only, a structurally valid factory ROM for a calibration RayTuned has a key for, checksums fixed and
/// verified, and the right ECU silicon confirmed at write time.
/// </summary>
public static class WritePreflight
{
    /// <summary>Below this the write is refused. Engine off, ignition on, a healthy battery reads ~12.4 V+.</summary>
    public const double MinVolts = 12.0;

    /// <summary>
    /// Prepares a ROM file for writing: a full ROM of a calibration RayTuned knows. Null if it isn't one;
    /// <see cref="WhyNotWritable"/> says why.
    /// </summary>
    public static WriteImage? PrepareImage(byte[] bytes) =>
        // The calibration has to belong on this ECU. The first 2 MB of a 2.5 MB ROM, for one, doesn't.
        RomLayout.For(bytes) is { } layout && layout.CalId(bytes) is { } cal && CalFamily.For(cal) is { CanRead: true } f && f.Layout == layout
            ? new WriteImage(layout, (byte[])bytes.Clone(), cal) : null;

    /// <summary>In plain words, why <see cref="PrepareImage"/> turned a file down.</summary>
    public static string WhyNotWritable(byte[] bytes)
    {
        if (RomLayout.For(bytes) is not { } layout) return $"It's {bytes.Length:N0} bytes, which isn't the size of any ROM RayTuned knows.";
        if (layout.Method == EcuMethod.None) return CalFamily.NoWrite2022;
        return layout.CalId(bytes) is not { } cal ? "It has no calibration ID where this kind of ROM keeps it."
            : CalFamily.For(cal) is { } f ? $"Its calibration, {cal}, belongs on a {f.Layout.SizeText} ECU, but the file is {layout.SizeText}."
            : $"RayTuned doesn't know its calibration, {cal}.";
    }

    /// <summary>True if this is another tool's ENCRYPTED ROM file (code starts F1 35 FA 11 instead of 55 55 FF FF).</summary>
    public static bool IsOtherToolsEncryptedFile(byte[] bytes)
    {
        int codeAt = -1;
        foreach (var l in RomLayout.All.Where(l => l.Method == EcuMethod.Hitachi))
            if (bytes.Length == l.Size) codeAt = l.CodeStart;
            else if (bytes.Length == l.CodeLength) codeAt = 0;
        return codeAt >= 0 && codeAt + 4 <= bytes.Length && bytes.AsSpan(codeAt, 4).SequenceEqual(SubaruFlasher.Sh72543IdEncrypted);
    }

    /// <summary>
    /// The first reason (if any) the write must not proceed, checked without a long ECU read.
    /// <paramref name="backup"/> is optional; when present it must be a valid full-size ROM for this ECU.
    /// </summary>
    public static string? Problem(IEcuLink link, WriteImage image, RomBackup? backup, double? volts)
    {
        if (!link.Wired || !link.CanWriteTunes)
            return "Writing a tune is only allowed over a wired cable, never Bluetooth. Nothing was changed.";

        if (image.NoWrite is { } no) return no + " Nothing was changed.";

        if (backup != null)
        {
            if (backup.StoppedAt is int s)
                return $"The backup file only covers the ROM up to 0x{s:X6}, so it couldn't restore the ECU if the write failed. Use a complete backup, or clear it. Nothing was changed.";
            if (backup.Rom.Length != image.Layout.Size)
                return $"The backup is {backup.Rom.Length / 1024} KB but this ECU's ROM is {image.Layout.Size / 1024} KB. Wrong backup for this ECU. Nothing was changed.";
            if (!image.Layout.Checksum.IsValid(backup.Rom))
                return "The backup file's factory checksums don't add up — it may be corrupt or another tool's ROM, so it can't be trusted to restore the ECU. Nothing was changed.";
        }

        if (volts is double v && v < MinVolts)
            return $"Battery voltage is too low to flash safely ({v:F1} V, needs at least {MinVolts:F1} V). Put a charger or bench supply on it and try again. Nothing was changed.";

        return null;
    }

    /// <summary>Engine speed from OBD-II PID 0x0C, or null if the ECU doesn't answer it.</summary>
    public static async Task<int?> ReadRpmAsync(EcuClient ecu, CancellationToken ct = default)
    {
        try
        {
            var r = await Obd2.ReadPidsAsync(ecu, new[] { 0x0C }, ct).ConfigureAwait(false);
            if (r.TryGetValue(0x0C, out var b) && b.Length >= 2) return ((b[0] << 8) | b[1]) / 4;
        }
        catch (OperationCanceledException) { throw; }
        catch { /* no answer */ }
        return null;
    }
}

/// <summary>
/// Top-level flash: runs every safety gate, confirms the ECU is the right silicon, then writes the code
/// region with FastECU's sequence for that ECU: <see cref="SubaruFlasher"/>, <see cref="DensoFlasher"/> or
/// <see cref="DensoSh7058Flasher"/>. Nothing destructive happens until the gates pass. Writing is unlocked per the owner's decision; the other gates are not.
/// </summary>
public static class EcuFlasher
{
    /// <summary>
    /// Flashes <paramref name="writeBytes"/> to the ECU. <paramref name="backup"/> is an optional verified
    /// backup of the ECU's ROM (the user's RayTuned Android backup file, or a fresh read) kept as a restore
    /// point. Throws <see cref="FlashException"/> with a plain reason if any gate fails — nothing on the ECU
    /// was changed in that case.
    /// </summary>
    public static Task<int> FlashAsync(
        EcuSession session, byte[] writeBytes, RomBackup? backup, double? volts,
        Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default, bool allowDifferentCalId = false)
        => FlashCoreAsync(session, writeBytes, backup, volts, recovering: false, onNote, onProgress, ct, allowDifferentCalId);

    /// <summary>
    /// A test write: every check and every step of <see cref="FlashAsync"/> up to the erase, then it stops. Nothing in the
    /// car's ROM changes. It proves the cable, the unlock, and that the ECU takes a ROM of this size.
    /// </summary>
    public static Task TestAsync(
        EcuSession session, byte[] writeBytes, RomBackup? backup, double? volts,
        Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default, bool allowDifferentCalId = false)
        => FlashCoreAsync(session, writeBytes, backup, volts, recovering: false, onNote, onProgress, ct, allowDifferentCalId, testOnly: true);

    /// <summary>
    /// True if the file is for a different calibration than the connected ECU reports. The same ECU hardware is used
    /// across model years, markets and gearboxes, so the silicon check alone would let another car's ROM through.
    /// </summary>
    public static bool IsDifferentCalId(string? ecuCalId, string fileCalId) =>
        !string.IsNullOrWhiteSpace(ecuCalId) && !CalFamily.SameId(ecuCalId, fileCalId);

    /// <summary>
    /// True when the ECU's calibration shows it's another kind of ECU than the file is for: a WRX file for a BRZ, say, or a
    /// 2018 WRX file for a 2020 one. An Ascent has the same chip as the 2020 WRX but other flashing code, and wouldn't start with
    /// its ROM, so that counts too. Unlike another calibration of the same kind of car, this is never allowed.
    /// </summary>
    public static bool IsOtherKindOfEcu(string? ecuCalId, WriteImage image) =>
        CalFamily.For(ecuCalId) is { } f && (f.Layout != image.Layout || f.Loader != image.Family?.Loader);

    /// <summary>
    /// Boot-loop recovery: an ECU left in its onboard kernel by an interrupted write answers nothing normal — no
    /// OBD-II, no SSM, no UDS identity — so it can't be connected the usual way. Open the cable with
    /// <see cref="EcuSession.OpenForRecoveryAsync"/>, then this asks whether the kernel is alive (WRX: a bare
    /// RequestDownload gets 74 20; Denso: 10 5F gets 50 5F) and writes the saved <paramref name="backup"/> straight back. It refuses — nothing written — unless the
    /// kernel answers, and the backup must be a complete ROM whose factory checksums are valid.
    /// </summary>
    public static async Task<int> RecoverAsync(
        EcuSession session, RomBackup backup,
        Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default)
    {
        if (backup.StoppedAt != null || backup.Rom.Length == 0)
            throw new FlashException("This backup is incomplete, so it can't bring the ECU back. Nothing was changed.");
        if (!RomReader.SelfVerifies(backup.Rom))
            throw new FlashException("This backup isn't a full ROM with valid factory checksums, so it can't be trusted to bring the ECU back. Use your saved stock backup. Nothing was changed.");
        if (WritePreflight.PrepareImage(backup.Rom)?.NoWrite is { } no) throw new FlashException(no + " Nothing was changed.");
        if (!session.Link.Wired || !session.Link.CanWriteTunes)
            throw new FlashException("Recovery is only allowed over a wired cable, never Bluetooth. Nothing was changed.");

        onNote?.Invoke("Looking for the ECU's onboard kernel…");
        var probe = WritePreflight.PrepareImage(backup.Rom)?.Layout switch
        {
            { Method: EcuMethod.DensoKernel } l => await DensoFlasher.ProbeKernelAsync(session.Ecu, ct).ConfigureAwait(false) switch
            {
                DensoKernel.Active => UdsFlash.DownloadProbe.Accepted,
                DensoKernel.NotActive => UdsFlash.DownloadProbe.Refused,
                _ => UdsFlash.DownloadProbe.Unexpected,
            },
            { Method: EcuMethod.DensoUpload } => await DensoSh7058Flasher.ProbeStuckAsync(session.Ecu, ct).ConfigureAwait(false),
            { Method: EcuMethod.Hitachi } l => await SubaruFlasher.ProbeKernelAsync(session.Ecu, l, ct).ConfigureAwait(false),
            _ => throw new FlashException("RayTuned can't write this backup's kind of ROM. Nothing was changed."),
        };
        switch (probe)
        {
            case UdsFlash.DownloadProbe.Accepted:
                break;
            case UdsFlash.DownloadProbe.Refused:
                throw new FlashException("The ECU is running normally — it isn't stuck in its kernel. Connect from the top bar and use Restore instead. Nothing was changed.");
            default:
                throw new FlashException("The ECU didn't answer at all. Check the cable is in, the ignition is ON, and a charger is on the battery, then try again. Nothing was changed.");
        }
        onNote?.Invoke("Kernel found — writing your backup back…");
        return await FlashCoreAsync(session, backup.Rom, backup, null, recovering: true, onNote, onProgress, ct).ConfigureAwait(false);
    }

    private static async Task<int> FlashCoreAsync(
        EcuSession session, byte[] writeBytes, RomBackup? backup, double? volts, bool recovering,
        Action<string>? onNote, Action<double>? onProgress, CancellationToken ct, bool allowDifferentCalId = false, bool testOnly = false)
    {
        if (WritePreflight.IsOtherToolsEncryptedFile(writeBytes))
            throw new FlashException("This file is encrypted the way other tuning tools save their ROMs. RayTuned only writes plaintext ROMs it read or the RayTuned editor saved. Nothing was changed.");

        var image = WritePreflight.PrepareImage(writeBytes)
            ?? throw new FlashException($"This isn't a ROM RayTuned can write. {WritePreflight.WhyNotWritable(writeBytes)} Nothing was changed.");

        // Fix and verify the factory checksums on exactly the bytes about to be written. A valid result also
        // proves the ROM's structural markers (0x5555 / 0xAAAA / 0x5AA5) are in place — a foreign tool's ROM
        // with its own checksum scheme fails this.
        image.Layout.Checksum.Fix(image.Full);
        if (!image.Layout.Checksum.IsValid(image.Full))
            throw new FlashException("This ROM's factory checksums couldn't be made valid — it may be corrupt or another tool's tune. Won't write. Nothing was changed.");

        var problem = WritePreflight.Problem(session.Link, image, backup, volts);
        if (problem != null) throw new FlashException(problem);

        if (!recovering && session.Info?.NoWrite is { } no) throw new FlashException(no + " Nothing was changed.");

        if (!recovering && IsOtherKindOfEcu(session.Info?.CalId, image))
            throw new FlashException($"This file is for {image.Cars}, but the connected ECU is {session.Info!.CalId}, a different kind of ECU. Nothing was changed.");

        if (!recovering && !allowDifferentCalId && IsDifferentCalId(session.Info?.CalId, image.CalId))
            throw new FlashException($"This file is for calibration {image.CalId}, but the connected ECU is {session.Info!.CalId}. Nothing was changed.");

        if (!recovering)
        {
            // Engine off: a write with the engine turning would erase the ECU out from under it. A healthy ECU always
            // answers PID 0x0C; no answer means it isn't running normal code (e.g. stuck in its kernel), so it can't be
            // running the engine either and the flasher's own kernel probe takes over.
            onNote?.Invoke("Checking the engine is off…");
            if (await WritePreflight.ReadRpmAsync(session.Ecu, ct).ConfigureAwait(false) is int rpm && rpm > 0)
                throw new FlashException($"The engine is running ({rpm} rpm). Switch it off — ignition on, engine off — and try again. Nothing was changed.");

            // The Denso ECUs prove their type on the way in, before anything is erased.
            if (image.Layout.Method == EcuMethod.Hitachi)
            {
                onNote?.Invoke("Checking the ECU is the right type…");
                await SubaruFlasher.ConfirmEcuTypeAsync(session.Ecu, EngineProfile.HitachiTurbo, image.Layout, ct).ConfigureAwait(false);
            }
        }

        switch (image.Layout.Method)
        {
            case EcuMethod.DensoKernel:
                return await DensoFlasher.WriteRomAsync(session.Ecu, image.Layout, image.Full, recovering, onNote, onProgress, ct, testOnly).ConfigureAwait(false);
            case EcuMethod.DensoUpload:
                return await DensoSh7058Flasher.WriteRomAsync(session.Ecu, image.Full, recovering, onNote, onProgress, ct, testOnly).ConfigureAwait(false);
            default:
                var code = image.Full.AsSpan(image.Layout.CodeStart, image.Layout.CodeLength).ToArray();
                return await SubaruFlasher.WriteRomCodeAsync(session, image.Layout, code, new Ssm4Cipher(), EngineProfile.HitachiTurbo, 1, onNote, onProgress, ct, testOnly).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes a saved backup back to the ECU — the recovery path after a failed or bad write. It's just
    /// <see cref="FlashAsync"/> with the backup as the ROM to write (a full stock image with valid factory
    /// checksums), so the same gates apply and it restores the car to exactly what the backup holds.
    /// </summary>
    public static Task<int> RestoreAsync(
        EcuSession session, RomBackup backup, double? volts,
        Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default, bool allowDifferentCalId = false)
    {
        if (backup.StoppedAt != null || backup.Rom.Length == 0)
            throw new FlashException("This backup is incomplete, so it can't be written back to the ECU. Nothing was changed.");
        return FlashAsync(session, backup.Rom, backup, volts, onNote, onProgress, ct, allowDifferentCalId);
    }
}
