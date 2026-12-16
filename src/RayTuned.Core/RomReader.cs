namespace RayTuned.Core;

/// <summary>
/// A ROM read stopped. If the ECU stopped answering partway, <see cref="Partial"/> holds everything up to
/// <see cref="Address"/>. <see cref="SidRefused"/> is set only when the ECU refused the live SSM read
/// outright before any data came back (some 2019+ ECUs need the bootloader path instead).
/// </summary>
public sealed class RomReadException : Exception
{
    public int? Address { get; }
    public byte[]? Partial { get; }
    public bool SidRefused { get; }

    public RomReadException(string message, int? address = null, byte[]? partial = null, bool sidRefused = false)
        : base(message)
    {
        Address = address;
        Partial = partial;
        SidRefused = sidRefused;
    }
}

/// <summary>A finished backup: read twice and identical. <see cref="StoppedAt"/> is set when the ECU wouldn't answer past that address.</summary>
public sealed record RomBackup(byte[] Rom, int? StoppedAt);

/// <summary>
/// Reads the ECU's ROM with SSM block reads (0xA0). Read-only: nothing on the ECU changes. Cancelling the
/// token stops it between blocks.
/// </summary>
public static class RomReader
{
    /// <summary>Possible ROM sizes, smallest first. 2 MB = 2015–2018 WRX, 2.5 MB = 2019–2021 WRX.</summary>
    public static readonly int[] RomSizes = { 0x80000, 0x100000, 0x140000, 0x180000, 0x200000, 0x280000, 0x300000, 0x400000 };
    public const int Block = 256;

    /// <summary>Fallback block size: 64-byte blocks (10 frames) are slower but survive adapters that drop part of a big burst.</summary>
    public const int SmallBlock = 64;

    /// <summary>A partial read is only kept if it reached at least this far (enough to hold a calibration).</summary>
    public const int MinPartial = 0x100000;

    /// <summary>One pass over the ROM. Works out the size first (the ROM ends where reads stop working).</summary>
    public static async Task<byte[]> ReadAsync(
        EcuClient ecu,
        int maxLength = int.MaxValue,
        Action? onSmallerBlocks = null,
        Action<double>? onProgress = null,
        CancellationToken ct = default)
    {
        async Task<bool> OkAsync(int a)
        {
            try { return await Ssm.ReadBlockAsync(ecu, a, 4, ct).ConfigureAwait(false) != null; }
            catch { return false; }
        }

        if (!await OkAsync(0).ConfigureAwait(false))
            throw new RomReadException("This ECU didn't allow reading its memory over plain SSM.", sidRefused: true);

        int? size = null;
        foreach (var s in RomSizes)
            if (await OkAsync(s - 4).ConfigureAwait(false) && !await OkAsync(s).ConfigureAwait(false)) size = s;
        if (size == null) throw new RomReadException("Couldn't work out the ROM size, so the read was stopped.");
        size = Math.Min(size.Value, maxLength);

        var rom = new byte[size.Value];
        int blockSize = Block;
        int a = 0;
        while (a < size)
        {
            ct.ThrowIfCancellationRequested();
            int n = Math.Min(blockSize, size.Value - a);
            byte[]? block = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt > 0) await Task.Delay(50 * attempt, ct).ConfigureAwait(false);
                try { block = await Ssm.ReadBlockAsync(ecu, a, n, ct).ConfigureAwait(false); }
                catch { block = null; }
                if (block != null) break;
                ct.ThrowIfCancellationRequested();
                if (attempt == 1 && blockSize > SmallBlock)
                {
                    blockSize = SmallBlock;
                    n = Math.Min(blockSize, size.Value - a);
                    onSmallerBlocks?.Invoke();
                }
            }
            if (block == null)
                throw new RomReadException(
                    $"The ECU stopped answering at address 0x{a:X6}. Check the cable and try again.",
                    address: a, partial: rom[..a]);

            Array.Copy(block, 0, rom, a, block.Length);
            a += n;
            if (a % (Block * 32) == 0 || a >= size) onProgress?.Invoke((double)a / size.Value);
        }
        return rom;
    }

    /// <summary>The old fixed UDS block (1 KB) — now the middle step of <see cref="UdsBlockSizes"/>.</summary>
    public const int UdsBlock = 0x400;

    /// <summary>
    /// UDS read sizes, largest first. 4,080 bytes (0x0FF0) is the most one ISO-TP answer can carry (0x63 + 4,080 =
    /// 4,081 ≤ 4,095), so a 2.5 MB ROM takes 643 requests instead of 2,560 at 1 KB. If a big answer doesn't come
    /// through (a cable or ECU that drops part of a long burst), the read steps down and carries on.
    /// </summary>
    public static readonly int[] UdsBlockSizes = { 0x0FF0, 0x400, 0x80 };

    /// <summary>
    /// Reads the whole ROM the way Jengacat's FastECU does on a 2015–2021 WRX: extended session (0x10 0x03),
    /// SecurityAccess unlock, then UDS ReadMemoryByAddress (0x23) from 0x000000 to <paramref name="romSize"/>, then
    /// back to the default session. The first block (at 0x0000) doubles as the size probe: 4,080 bytes if the link
    /// takes it, stepping down 4,080 → 1,024 → 128 whenever a size fails twice. Read-only — nothing on the ECU changes.
    /// </summary>
    public static async Task<byte[]> ReadViaUdsAsync(
        EcuClient ecu, EngineProfile profile, int romSize, int level = 1,
        Action<double>? onProgress = null, CancellationToken ct = default, Action<string>? onNote = null)
    {
        await UdsFlash.SessionControlAsync(ecu, 0x03, ct).ConfigureAwait(false);
        try { await SecurityAccess.UnlockAsync(ecu, level, profile.Algorithm(level), ct).ConfigureAwait(false); }
        catch (SecurityAccessException e) { throw new RomReadException($"Couldn't unlock the ECU to read it: {e.Message}", sidRefused: true); }

        var rom = new byte[romSize];
        int a = 0, sizeIndex = 0;
        long lastProgress = 0;
        try
        {
            while (a < romSize)
            {
                ct.ThrowIfCancellationRequested();
                int n = Math.Min(UdsBlockSizes[sizeIndex], romSize - a);
                byte[]? block = null;
                bool smallest = sizeIndex == UdsBlockSizes.Length - 1;
                int attempts = smallest ? 4 : 2;
                for (int attempt = 0; attempt < attempts; attempt++)
                {
                    if (attempt > 0) await Task.Delay(50 * attempt, ct).ConfigureAwait(false);
                    try { block = await UdsFlash.ReadMemoryByAddressAsync(ecu, a, n, ct: ct).ConfigureAwait(false); break; }
                    catch (OperationCanceledException) { throw; }
                    catch { block = null; }
                }
                if (block == null && !smallest)
                {
                    sizeIndex++;
                    onNote?.Invoke($"Reading in {UdsBlockSizes[sizeIndex]}-byte blocks (the {n}-byte ones didn't come through cleanly).");
                    await Task.Delay(100, ct).ConfigureAwait(false); // let a broken long answer's stray frames drain
                    continue; // same address, smaller block
                }
                if (block == null)
                    throw new RomReadException($"The ECU stopped answering at address 0x{a:X6}. Check the cable and try again.", address: a, partial: rom[..a]);
                Array.Copy(block, 0, rom, a, block.Length);
                a += n;
                if (a - lastProgress >= 0x8000 || a >= romSize) { lastProgress = a; onProgress?.Invoke((double)a / romSize); }
            }
        }
        finally
        {
            // Let any frames still in flight from the last answer drain before leaving the session (a cancel can land
            // mid-answer), so the next thing on the bus — usually logging — starts clean.
            try { await Task.Delay(150, CancellationToken.None).ConfigureAwait(false); } catch { }
            try
            {
                using var cts = new CancellationTokenSource(2000);
                await UdsFlash.SessionControlAsync(ecu, 0x01, cts.Token).ConfigureAwait(false);
            }
            catch { /* best effort */ }
        }
        return rom;
    }

    /// <summary>
    /// A UDS backup (FastECU path). Reads once, then checks the image against its own factory checksum and markers:
    /// a read that went wrong anywhere would break them. Only when that check can't vouch for it (an unknown layout,
    /// or a checksum that doesn't add up — e.g. a ROM some other tool left unfixed) is it read a second time and
    /// compared byte for byte.
    /// </summary>
    public static async Task<RomBackup> BackupViaUdsAsync(
        EcuClient ecu, EngineProfile profile, int romSize, int level = 1,
        Action<string>? onNote = null, Action<string, double>? onProgress = null, CancellationToken ct = default)
    {
        onNote?.Invoke("Unlocking and reading the ROM over UDS…");
        var first = await ReadViaUdsAsync(ecu, profile, romSize, level, p => onProgress?.Invoke("Reading ROM", p), ct, onNote).ConfigureAwait(false);
        if (SelfVerifies(first)) return new RomBackup(first, null);

        onNote?.Invoke("The ROM's own checksum didn't confirm the read, so it's being read again to compare…");
        var second = await ReadViaUdsAsync(ecu, profile, romSize, level, p => onProgress?.Invoke("Reading again to check", p), ct, onNote).ConfigureAwait(false);
        if (!first.AsSpan().SequenceEqual(second))
            throw new RomReadException("The two reads don't match. Check the cable and try again.");
        return new RomBackup(first, null);
    }

    /// <summary>True when <paramref name="rom"/> is a known layout whose built-in checksum and markers are valid.</summary>
    public static bool SelfVerifies(byte[] rom) => RomLayout.For(rom) is { } layout && layout.Checksum.IsValid(rom);

    /// <summary>A backup: reads the ROM twice and only returns it if both reads are identical.</summary>
    public static async Task<RomBackup> BackupAsync(
        EcuClient ecu,
        Action<string>? onNote = null,
        Action<string, double>? onProgress = null,
        CancellationToken ct = default)
    {
        void Smaller() => onNote?.Invoke("Some big blocks didn't come through cleanly; reading in smaller blocks (slower).");
        int? stoppedAt = null;
        byte[] first;
        try
        {
            first = await ReadAsync(ecu, onSmallerBlocks: Smaller, onProgress: p => onProgress?.Invoke("Reading ROM", p), ct: ct).ConfigureAwait(false);
        }
        catch (RomReadException e)
        {
            if (e.Partial == null || e.Address == null || e.Address < MinPartial) throw;
            stoppedAt = e.Address;
            first = e.Partial;
        }

        var second = await ReadAsync(ecu, first.Length, Smaller, p => onProgress?.Invoke("Reading again to check", p), ct).ConfigureAwait(false);
        if (!first.AsSpan().SequenceEqual(second))
            throw new RomReadException("The two reads don't match. Check the cable and try again.");
        return new RomBackup(first, stoppedAt);
    }
}
