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

    /// <summary>Bytes read per UDS request on the FastECU path (SH72543/SH72544): 1024.</summary>
    public const int UdsBlock = 0x400;

    /// <summary>
    /// Reads the whole ROM the way Jengacat's FastECU does on a 2015–2021 WRX: extended session (0x10 0x03),
    /// SecurityAccess unlock, then UDS ReadMemoryByAddress (0x23) in 1024-byte blocks from 0x000000 to
    /// <paramref name="romSize"/>, then back to the default session. Read-only — nothing on the ECU changes.
    /// </summary>
    public static async Task<byte[]> ReadViaUdsAsync(
        EcuClient ecu, EngineProfile profile, int romSize, int level = 1,
        Action<double>? onProgress = null, CancellationToken ct = default)
    {
        await UdsFlash.SessionControlAsync(ecu, 0x03, ct).ConfigureAwait(false);
        try { await SecurityAccess.UnlockAsync(ecu, level, profile.Algorithm(level), ct).ConfigureAwait(false); }
        catch (SecurityAccessException e) { throw new RomReadException($"Couldn't unlock the ECU to read it: {e.Message}", sidRefused: true); }

        var rom = new byte[romSize];
        int a = 0;
        try
        {
            while (a < romSize)
            {
                ct.ThrowIfCancellationRequested();
                int n = Math.Min(UdsBlock, romSize - a);
                byte[]? block = null;
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    if (attempt > 0) await Task.Delay(50 * attempt, ct).ConfigureAwait(false);
                    try { block = await UdsFlash.ReadMemoryByAddressAsync(ecu, a, n, ct: ct).ConfigureAwait(false); break; }
                    catch (OperationCanceledException) { throw; }
                    catch { block = null; }
                }
                if (block == null)
                    throw new RomReadException($"The ECU stopped answering at address 0x{a:X6}. Check the cable and try again.", address: a, partial: rom[..a]);
                Array.Copy(block, 0, rom, a, block.Length);
                a += n;
                if (a % (UdsBlock * 8) == 0 || a >= romSize) onProgress?.Invoke((double)a / romSize);
            }
        }
        finally
        {
            try { await UdsFlash.SessionControlAsync(ecu, 0x01, ct).ConfigureAwait(false); } catch { /* best effort */ }
        }
        return rom;
    }

    /// <summary>A UDS backup (FastECU path): reads twice and only returns it if both reads are identical.</summary>
    public static async Task<RomBackup> BackupViaUdsAsync(
        EcuClient ecu, EngineProfile profile, int romSize, int level = 1,
        Action<string>? onNote = null, Action<string, double>? onProgress = null, CancellationToken ct = default)
    {
        onNote?.Invoke("Unlocking and reading the ROM over UDS…");
        var first = await ReadViaUdsAsync(ecu, profile, romSize, level, p => onProgress?.Invoke("Reading ROM", p), ct).ConfigureAwait(false);
        var second = await ReadViaUdsAsync(ecu, profile, romSize, level, p => onProgress?.Invoke("Reading again to check", p), ct).ConfigureAwait(false);
        if (!first.AsSpan().SequenceEqual(second))
            throw new RomReadException("The two reads don't match. Check the cable and try again.");
        return new RomBackup(first, null);
    }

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
