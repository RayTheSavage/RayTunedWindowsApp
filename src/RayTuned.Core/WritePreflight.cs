namespace RayTuned.Core;

/// <summary>A ROM file made ready to write: the full plaintext image, its layout, and which region it is.</summary>
public sealed record WriteImage(RomLayout Layout, FlashRegion Region, byte[] Full, bool CodeOnly, string CalId);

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

    /// <summary>Prepares a ROM file for writing (2 MB or 2.5 MB FA20DIT). Null if it's not one RayTuned can write.</summary>
    public static WriteImage? PrepareImage(byte[] bytes)
    {
        foreach (var (region, layout) in new[] { (FlashRegion.RomCode2Mb, RomLayout.Wrx2Mb), (FlashRegion.RomCode2_5Mb, RomLayout.Wrx2_5Mb) })
        {
            byte[] full;
            bool codeOnly;
            if (bytes.Length == region.FullSize) { full = (byte[])bytes.Clone(); codeOnly = false; }
            else if (bytes.Length == region.Size)
            {
                full = new byte[region.FullSize];
                Array.Fill(full, (byte)0xFF, 0, SubaruFlasher.CodeStart);
                bytes.CopyTo(full, SubaruFlasher.CodeStart);
                codeOnly = true;
            }
            else continue;

            var calId = layout.CalId(full);
            if (calId == null) return null;
            return new WriteImage(layout, region, full, codeOnly, calId);
        }
        return null;
    }

    /// <summary>True if this is another tool's ENCRYPTED ROM file (code starts F1 35 FA 11 instead of 55 55 FF FF).</summary>
    public static bool IsOtherToolsEncryptedFile(byte[] bytes)
    {
        int codeAt = bytes.Length switch
        {
            0x200000 or 0x280000 => SubaruFlasher.CodeStart,
            0x1FA000 or 0x27A000 => 0,
            _ => -1,
        };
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

        if (backup != null)
        {
            if (backup.StoppedAt is int s)
                return $"The backup file only covers the ROM up to 0x{s:X6}, so it couldn't restore the ECU if the write failed. Use a complete backup, or clear it. Nothing was changed.";
            if (backup.Rom.Length != image.Region.FullSize)
                return $"The backup is {backup.Rom.Length / 1024} KB but this ECU's ROM is {image.Region.FullSize / 1024} KB. Wrong backup for this ECU. Nothing was changed.";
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
/// region using Jengacat's FastECU SH72543R/SH72544R technique. Nothing destructive happens until the gates
/// pass. Writing is unlocked per the owner's decision; the other gates are not.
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
        Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default)
        => FlashCoreAsync(session, writeBytes, backup, volts, recovering: false, onNote, onProgress, ct);

    /// <summary>
    /// Boot-loop recovery: an ECU left in its onboard kernel by an interrupted write answers nothing normal — no
    /// OBD-II, no SSM, no UDS identity — so it can't be connected the usual way. Open the cable with
    /// <see cref="EcuSession.OpenForRecoveryAsync"/>, then this probes a bare RequestDownload (74 20 = the kernel is
    /// alive) and writes the saved <paramref name="backup"/> straight back. It refuses — nothing written — unless the
    /// kernel answers, and the backup must be a complete ROM whose factory checksums are valid.
    /// </summary>
    public static async Task<int> RecoverAsync(
        EcuSession session, RomBackup backup,
        Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default)
    {
        if (backup.StoppedAt != null || backup.Rom.Length == 0)
            throw new FlashException("This backup is incomplete, so it can't bring the ECU back. Nothing was changed.");
        if (!RomReader.SelfVerifies(backup.Rom))
            throw new FlashException("This backup isn't a 2 MB / 2.5 MB WRX ROM with valid factory checksums, so it can't be trusted to bring the ECU back. Use your saved stock backup. Nothing was changed.");
        if (!session.Link.Wired || !session.Link.CanWriteTunes)
            throw new FlashException("Recovery is only allowed over a wired cable, never Bluetooth. Nothing was changed.");

        onNote?.Invoke("Looking for the ECU's onboard kernel…");
        switch (await SubaruFlasher.ProbeKernelAsync(session.Ecu, ct).ConfigureAwait(false))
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
        Action<string>? onNote, Action<double>? onProgress, CancellationToken ct)
    {
        if (WritePreflight.IsOtherToolsEncryptedFile(writeBytes))
            throw new FlashException("This file is encrypted the way other tuning tools save their ROMs. RayTuned only writes plaintext ROMs it read or the RayTuned editor saved. Nothing was changed.");

        var image = WritePreflight.PrepareImage(writeBytes)
            ?? throw new FlashException("This isn't a 2 MB or 2.5 MB FA20DIT ROM RayTuned can write (2015–2021 WRX). Nothing was changed.");

        // Fix and verify the factory checksums on exactly the bytes about to be written. A valid result also
        // proves the ROM's structural markers (0x5555 / 0xAAAA / 0x5AA5) are in place — a foreign tool's ROM
        // with its own checksum scheme fails this.
        image.Layout.Checksum.Fix(image.Full);
        if (!image.Layout.Checksum.IsValid(image.Full))
            throw new FlashException("This ROM's factory checksums couldn't be made valid — it may be corrupt or another tool's tune. Won't write. Nothing was changed.");

        var problem = WritePreflight.Problem(session.Link, image, backup, volts);
        if (problem != null) throw new FlashException(problem);

        if (!recovering)
        {
            // Engine off: a write with the engine turning would erase the ECU out from under it. A healthy ECU always
            // answers PID 0x0C; no answer means it isn't running normal code (e.g. stuck in its kernel), so it can't be
            // running the engine either and the flasher's own kernel probe takes over.
            onNote?.Invoke("Checking the engine is off…");
            if (await WritePreflight.ReadRpmAsync(session.Ecu, ct).ConfigureAwait(false) is int rpm && rpm > 0)
                throw new FlashException($"The engine is running ({rpm} rpm). Switch it off — ignition on, engine off — and try again. Nothing was changed.");

            onNote?.Invoke("Checking the ECU is the right type…");
            if (await SubaruFlasher.ConfirmEcuIdentityAsync(session.Ecu, ct).ConfigureAwait(false) == false)
                throw new FlashException("The ECU returned a different signature at 0x6000 — it isn't the SH72543/SH72544 this key is for. Won't write. Nothing was changed.");
        }

        var profile = EngineProfile.ForCalId(image.CalId)
            ?? throw new FlashException($"RayTuned has no SecurityAccess key for calibration {image.CalId}. Won't write. Nothing was changed.");

        var code = image.Full[SubaruFlasher.CodeStart..];
        return await SubaruFlasher.WriteRomCodeAsync(session, image.Region, code, new Ssm4Cipher(), profile, 1, onNote, onProgress, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a saved backup back to the ECU — the recovery path after a failed or bad write. It's just
    /// <see cref="FlashAsync"/> with the backup as the ROM to write (a full stock image with valid factory
    /// checksums), so the same gates apply and it restores the car to exactly what the backup holds.
    /// </summary>
    public static Task<int> RestoreAsync(
        EcuSession session, RomBackup backup, double? volts,
        Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default)
    {
        if (backup.StoppedAt != null || backup.Rom.Length == 0)
            throw new FlashException("This backup is incomplete, so it can't be written back to the ECU. Nothing was changed.");
        return FlashAsync(session, backup.Rom, backup, volts, onNote, onProgress, ct);
    }
}
