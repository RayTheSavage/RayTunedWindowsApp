namespace RayTuned.Core;

/// <summary>
/// Reads and writes the Denso SH7058 engine ECU of the 2011–2016 non-turbo Impreza, XV / Crosstrek and Forester, in FastECU's
/// sequence (flash_ecu_subaru_denso_sh7058_can.cpp). This ECU has no program of its own for it, so a small one (the
/// "kernel": npkern by fenugrec, changed for Subaru by rimwall, GPL-3) is sent to its RAM first. It's gone when the ignition is
/// switched off. The kernel reads the whole ROM, compares each flash block by CRC, and only the blocks that differ are
/// erased and written.
///
/// The first 32 KB hold the ECU's own loader, which is the way back in after a write that was cut off. FastECU would write
/// them if the file differs there. RayTuned refuses the file instead.
/// </summary>
public static class DensoSh7058Flasher
{
    /// <summary>Where the kernel runs in the ECU's RAM.</summary>
    public const uint KernelAddress = 0xFFFF3000;
    private const int UploadBlock = 128, ReadBlock = 0x400, BufferBlock = 0x200, CommitBlock = 0x1000;

    private static readonly RomLayout Rom = RomLayout.Sh7058;

    /// <summary>The flash blocks that can be erased one at a time: eight of 4 KB, one of 96 KB, seven of 128 KB.</summary>
    public static readonly (int Start, int Length)[] Blocks =
        Enumerable.Range(0, 8).Select(i => (i * 0x1000, 0x1000)).Append((0x8000, 0x18000)).Concat(Enumerable.Range(1, 7).Select(i => (i * 0x20000, 0x20000))).ToArray();

    private static class Cmd
    {
        public const byte Id = 0x01, Crc = 0x02, Read = 0x03, Voltage = 0x04, MaxMessage = 0x05, MaxBlock = 0x06,
            FlashOn = 0x20, FlashOff = 0x21, Buffer = 0x22, Commit = 0x24, Erase = 0x25;
    }

    // ---- the kernel's messages: BE EF, length of what follows (2 bytes), command, data. A yes repeats the command + 0x40. ----

    private static async Task<byte[]> CommandAsync(EcuClient ecu, byte command, byte[] data, int timeoutMs, CancellationToken ct = default)
    {
        int n = data.Length + 1;
        var r = await ecu.RequestAsync(new byte[] { 0xBE, 0xEF, (byte)(n >> 8), (byte)n, command }.Concat(data).ToArray(), timeoutMs, ct: ct).ConfigureAwait(false);
        if (r.Length >= 5 && r[0] == 0xBE && r[1] == 0xEF && r[4] == (command | 0x40)) return r[5..];
        throw new FlashException($"The program in the ECU refused a step ({command:X2}: {CanBytes.ToHex(r)}).");
    }

    /// <summary>The same, tried again when the answer doesn't come through. Only for steps that can safely be asked twice.</summary>
    private static async Task<byte[]> RepeatableAsync(EcuClient ecu, byte command, byte[] data, int timeoutMs, int answerLength, CancellationToken ct = default)
    {
        for (int attempt = 0; ; attempt++)
        {
            if (attempt > 0) await Task.Delay(100 * attempt, ct).ConfigureAwait(false);
            try
            {
                var r = await CommandAsync(ecu, command, data, timeoutMs, ct).ConfigureAwait(false);
                if (r.Length >= answerLength) return r;
                if (attempt == 3) throw new FlashException($"The program in the ECU sent a short answer ({command:X2}, {r.Length} bytes).");
            }
            catch (IsoTpException) when (attempt < 3) { }
            catch (IsoTpException e) { throw new FlashException($"The ECU stopped answering ({command:X2}: {e.Message})."); }
            catch (FlashException) when (attempt < 3) { }
        }
    }

    private static byte[] Four(long v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    /// <summary>The kernel's name if it's running, or null. An ECU that isn't running it refuses the question or ignores it.</summary>
    private static async Task<string?> KernelIdAsync(EcuClient ecu, CancellationToken ct)
    {
        try
        {
            // FastECU sends three spare bytes after this one command.
            var r = await ecu.RequestAsync(new byte[] { 0xBE, 0xEF, 0x00, 0x01, Cmd.Id, 0x00, 0x00, 0x00 }, 1000, ct: ct).ConfigureAwait(false);
            return r.Length > 5 && r[0] == 0xBE && r[1] == 0xEF && r[4] == (Cmd.Id | 0x40) ? System.Text.Encoding.Latin1.GetString(r, 5, r.Length - 5).TrimEnd('\0') : null;
        }
        catch (IsoTpException) { return null; }
    }

    // ---- getting the kernel running ----

    /// <summary>The kernel as it's sent: padded to whole 128-byte blocks, its checksum in the last 4 bytes, then ciphered like every other payload.</summary>
    public static byte[] KernelPayload()
    {
        using var s = typeof(DensoSh7058Flasher).Assembly.GetManifestResourceStream("ssmk_can_tp_sh7058.bin") ?? throw new FlashException("RayTuned's SH7058 program is missing from this build.");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        var k = ms.ToArray();
        Array.Resize(ref k, (k.Length + UploadBlock - 1) / UploadBlock * UploadBlock);
        uint sum = 0;
        for (int i = 0; i < k.Length - 4; i += 4) sum += Bytes.U32(k, i);
        Bytes.Put32(k, k.Length - 4, 0x5AA5A55A - sum);
        return DensoSh72531.EncryptPayload(k);
    }

    private sealed class SeedKey : ISeedKeyAlgorithm
    {
        public byte[] ComputeKey(byte[] seed) => seed.Length == 4 ? DensoSh72531.SeedKey(seed)
            : throw new SecurityAccessException($"The ECU sent a {seed.Length}-byte seed; this ECU's is 4 bytes.");
    }

    /// <summary>Unlocks the ECU, sends the kernel to its RAM and starts it, unless it's running already. Nothing in the flash changes.</summary>
    private static async Task StartKernelAsync(EcuClient ecu, Action<string>? onNote, CancellationToken ct)
    {
        onNote?.Invoke("Checking the ECU…");
        if (await KernelIdAsync(ecu, ct).ConfigureAwait(false) != null) { onNote?.Invoke("RayTuned's program is already running in the ECU."); return; }

        async Task<byte[]?> TryAsync(params byte[] q) { try { return await ecu.RequestAsync(q, 2000, ct: ct).ConfigureAwait(false); } catch (IsoTpException) { return null; } }
        async Task<byte[]> MustAsync(string what, byte[] q, params byte[] want)
        {
            var r = await TryAsync(q).ConfigureAwait(false) ?? throw new FlashException($"The ECU stopped answering at {what}. Nothing was changed.");
            return r.Length >= want.Length && r.AsSpan(0, want.Length).SequenceEqual(want) ? r : throw new FlashException($"The ECU refused {what}: {CanBytes.ToHex(r)}. Nothing was changed.");
        }

        // Whichever session the ECU takes decides how it's asked for the programming session: 03 goes to 02, 43 to 42.
        bool s03 = await TryAsync(0x10, 0x03).ConfigureAwait(false) is [0x50, 0x03, ..];
        bool s43 = await TryAsync(0x10, 0x43).ConfigureAwait(false) is [0x50, 0x43, ..];
        if (!s03 && !s43) throw new FlashException("The ECU didn't open a diagnostic session. Check the cable and that the ignition is on. Nothing was changed.");

        onNote?.Invoke("Unlocking the ECU…");
        try { await SecurityAccess.UnlockAsync(ecu, 1, new SeedKey(), ct).ConfigureAwait(false); }
        catch (IsoTpException) { throw new FlashException("The ECU stopped answering while it was being unlocked. Nothing was changed."); }

        var jump = new List<byte> { 0x10 };
        if (s03) jump.Add(0x02);
        if (s43) jump.Add(0x42);
        var p = await MustAsync("the programming session", jump.ToArray(), 0x50).ConfigureAwait(false);
        if (p.Length < 2 || p[1] is not (0x02 or 0x42)) throw new FlashException($"The ECU refused the programming session: {CanBytes.ToHex(p)}. Nothing was changed.");

        onNote?.Invoke("Sending RayTuned's program to the ECU's memory…");
        var kernel = KernelPayload();
        uint at = KernelAddress;
        int n = kernel.Length;
        await MustAsync("the program", new byte[] { 0x34, 0x04, 0x33, (byte)(at >> 16), (byte)(at >> 8), (byte)at, (byte)(n >> 16), (byte)(n >> 8), (byte)n }, 0x74, 0x20).ConfigureAwait(false);
        for (int off = 0; off < n; off += UploadBlock, at += UploadBlock)
        {
            var block = new byte[] { 0xB6, (byte)(at >> 16), (byte)(at >> 8), (byte)at }.Concat(kernel.AsSpan(off, UploadBlock).ToArray()).ToArray();
            // Into RAM, and the ECU checks the whole program before it starts it: sending a block again is harmless.
            var r = await TryAsync(block).ConfigureAwait(false) ?? await TryAsync(block).ConfigureAwait(false);
            if (r is not [0xF6, ..]) throw new FlashException($"The ECU didn't take the program ({(r == null ? "no answer" : CanBytes.ToHex(r))}). Nothing was changed.");
        }
        await MustAsync("the end of the program", new byte[] { 0x37 }, 0x77).ConfigureAwait(false);
        await Task.Delay(100, ct).ConfigureAwait(false);
        await MustAsync("the start of the program", new byte[] { 0x31, 0x01, 0x02, 0x02, 0x02 }, 0x71).ConfigureAwait(false);

        for (int i = 0; i < 3; i++)
            if (await KernelIdAsync(ecu, ct).ConfigureAwait(false) is { } id) { onNote?.Invoke($"Running: {id}"); return; }
        throw new FlashException("The program was sent but doesn't answer. Turn the ignition off for ten seconds and try again. Nothing was changed.");
    }

    // ---- reading ----

    /// <summary>Reads the whole ROM, the boot area too. The ECU stays in the kernel afterwards, until the ignition is switched off.</summary>
    public static async Task<byte[]> ReadRomAsync(EcuClient ecu, Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default)
    {
        try
        {
            await StartKernelAsync(ecu, onNote, ct).ConfigureAwait(false);
            onNote?.Invoke("Reading the ROM…");
            var rom = new byte[Rom.Size];
            for (int a = 0; a < rom.Length; a += ReadBlock)
            {
                ct.ThrowIfCancellationRequested();
                var r = await RepeatableAsync(ecu, Cmd.Read, new byte[] { 0, (byte)(a >> 16), (byte)(a >> 8), (byte)a, ReadBlock >> 8, ReadBlock & 0xFF }, 2000, ReadBlock, ct).ConfigureAwait(false);
                if (r.Length != ReadBlock) throw new RomReadException($"The ECU sent {r.Length} bytes instead of {ReadBlock} at 0x{a:X6}.", address: a);
                r.CopyTo(rom, a);
                if (a % (ReadBlock * 8) == 0 || a + ReadBlock == rom.Length) onProgress?.Invoke((double)(a + ReadBlock) / rom.Length);
            }
            return rom;
        }
        catch (FlashException e) { throw new RomReadException(e.Message.Replace(" Nothing was changed.", "")); }
        catch (SecurityAccessException e) { throw new RomReadException(e.Message); }
    }

    /// <summary>A backup. The kernel works out the CRC of what's in the flash, so one read that matches it everywhere is proof enough.</summary>
    public static async Task<RomBackup> BackupAsync(EcuClient ecu, Action<string>? onNote = null, Action<string, double>? onProgress = null, CancellationToken ct = default)
    {
        var rom = await ReadRomAsync(ecu, onNote, p => onProgress?.Invoke("Reading ROM", p), ct).ConfigureAwait(false);
        onNote?.Invoke("Comparing the read with the ECU…");
        List<int> different;
        try { different = await DifferentBlocksAsync(ecu, rom, ct).ConfigureAwait(false); }
        catch (FlashException e) { throw new RomReadException(e.Message); }
        if (different.Count > 0) throw new RomReadException("What was read doesn't match what's in the ECU. Check the cable and try again.");
        return new RomBackup(rom, null);
    }

    /// <summary>The kernel's CRC-32: the usual one, turned round, but with 0x5AA5A55A as its polynomial.</summary>
    public static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        uint c = (uint)i;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0x5AA5A55A : c >> 1;
        return c;
    }).ToArray();

    private static async Task<uint> EcuCrcAsync(EcuClient ecu, int start, int length, CancellationToken ct = default)
    {
        var r = await RepeatableAsync(ecu, Cmd.Crc, Four(start).Concat(Four(length)).ToArray(), 3000, 4, ct).ConfigureAwait(false);
        return Bytes.U32(r, 0);
    }

    /// <summary>Which flash blocks don't hold what <paramref name="rom"/> has there.</summary>
    private static async Task<List<int>> DifferentBlocksAsync(EcuClient ecu, byte[] rom, CancellationToken ct)
    {
        var list = new List<int>();
        for (int i = 0; i < Blocks.Length; i++)
            if (await EcuCrcAsync(ecu, Blocks[i].Start, Blocks[i].Length, ct).ConfigureAwait(false) != Crc(rom.AsSpan(Blocks[i].Start, Blocks[i].Length))) list.Add(i);
        return list;
    }

    // ---- writing ----

    private const string AfterErase = "RayTuned's program is still running in the ECU. Leave the ignition on and write again.";

    /// <summary>
    /// Writes the blocks of <paramref name="rom"/> (1 MB, checksums already right) that differ from the ECU's, and compares
    /// every block afterwards. Returns the bytes written. Can be cancelled up to the first erase, never after it.
    /// <paramref name="testOnly"/>: stop before the first erase, with the kernel's own write protection left on.
    /// </summary>
    public static async Task<int> WriteRomAsync(
        EcuClient ecu, byte[] rom, bool recovering = false,
        Action<string>? onNote = null, Action<double>? onProgress = null, CancellationToken ct = default, bool testOnly = false)
    {
        _ = recovering;   // the same way in: the kernel if it's still running, the ECU's own loader if it isn't
        if (rom.Length != Rom.Size) throw new FlashException($"A {Rom.Name} ROM is {Rom.Size:N0} bytes and this one is {rom.Length:N0}. Nothing was changed.");
        if (!ecu.Link.Wired || !ecu.Link.CanWriteTunes) throw new FlashException("Writing a tune is only allowed over a wired cable, never Bluetooth. Nothing was changed.");
        if (!Rom.Checksum.IsValid(rom)) throw new FlashException("This ROM's checksums aren't right. Nothing was changed.");

        List<int> todo;
        try
        {
            await StartKernelAsync(ecu, onNote, ct).ConfigureAwait(false);
            onNote?.Invoke("Comparing the file with the ECU…");
            todo = await DifferentBlocksAsync(ecu, rom, ct).ConfigureAwait(false);
            if (todo.Any(i => Blocks[i].Start < Rom.CodeStart))
                throw new FlashException("The first 32 KB of this file isn't what this ECU has. That part lets the ECU be written at all, so RayTuned won't replace it. Use a tune made from this car's own ROM.");
            if (!testOnly && todo.Count == 0) { onNote?.Invoke("The ECU already has exactly this ROM, so there's nothing to write."); return 0; }

            await RepeatableAsync(ecu, Cmd.MaxMessage, Array.Empty<byte>(), 1000, 0, ct).ConfigureAwait(false);
            await RepeatableAsync(ecu, Cmd.MaxBlock, Array.Empty<byte>(), 1000, 0, ct).ConfigureAwait(false);
            await RepeatableAsync(ecu, testOnly ? Cmd.FlashOff : Cmd.FlashOn, Array.Empty<byte>(), 1000, 0, ct).ConfigureAwait(false);
            var v = await RepeatableAsync(ecu, Cmd.Voltage, Array.Empty<byte>(), 1000, 2, ct).ConfigureAwait(false);
            onNote?.Invoke($"The flash's own voltage is {Bytes.U16(v, 0) / 50.0:0.0} V. {todo.Count} of {Blocks.Length} blocks are different.");
        }
        catch (SecurityAccessException e) { throw new FlashException($"Couldn't unlock the ECU: {e.Message} Nothing was changed."); }
        catch (FlashException e) when (!e.Message.Contains("Nothing was changed")) { throw new FlashException(e.Message + " Nothing was changed.", e.Nrc); }

        if (testOnly) { onNote?.Invoke(SubaruFlasher.TestPassedNote); return 0; }

        // Last chance to stop: from here the ECU has no working program until the write finishes.
        ct.ThrowIfCancellationRequested();
        onNote?.Invoke(SubaruFlasher.ErasingNote);
        int total = todo.Sum(i => Blocks[i].Length), done = 0;
        foreach (var i in todo)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { await WriteBlockAsync(ecu, rom, Blocks[i].Start, Blocks[i].Length, n => onProgress?.Invoke((double)(done + n) / total)).ConfigureAwait(false); break; }
                catch (FlashException) when (attempt < 2) { onNote?.Invoke($"The block at 0x{Blocks[i].Start:X6} didn't take. Erasing and writing it again…"); }
                catch (FlashException e) { throw new FlashException($"The block at 0x{Blocks[i].Start:X6} couldn't be written: {e.Message} {AfterErase}"); }
            }
            done += Blocks[i].Length;
        }

        onNote?.Invoke("Comparing the ECU with the file…");
        try
        {
            if (await DifferentBlocksAsync(ecu, rom, CancellationToken.None).ConfigureAwait(false) is { Count: > 0 } bad)
                throw new FlashException($"What's in the ECU isn't what was sent, at 0x{Blocks[bad[0]].Start:X6}.");
        }
        catch (FlashException e) { throw new FlashException($"{e.Message} {AfterErase}"); }
        return total;
    }

    /// <summary>
    /// Erases one block and writes it, 4 KB at a time through the kernel's buffer. An erase or a commit isn't sent twice:
    /// when its answer is lost, the CRC of the flash says whether it happened.
    /// </summary>
    private static async Task WriteBlockAsync(EcuClient ecu, byte[] rom, int start, int length, Action<int> onBytes)
    {
        try { await CommandAsync(ecu, Cmd.Erase, Four(start), 5000).ConfigureAwait(false); }
        catch (IsoTpException)
        {
            var blank = new byte[length];
            Array.Fill(blank, (byte)0xFF);
            if (await EcuCrcAsync(ecu, start, length).ConfigureAwait(false) != Crc(blank)) throw new FlashException("The erase wasn't confirmed.");
        }

        for (int at = start; at < start + length; at += CommitBlock)
        {
            for (int a = at; a < at + CommitBlock; a += BufferBlock)
                await RepeatableAsync(ecu, Cmd.Buffer, Four(a).Concat(rom.AsSpan(a, BufferBlock).ToArray()).ToArray(), 1000, 0).ConfigureAwait(false);
            uint crc = Crc(rom.AsSpan(at, CommitBlock));
            try { await CommandAsync(ecu, Cmd.Commit, Four(at).Concat(new byte[] { CommitBlock >> 8, CommitBlock & 0xFF }).Concat(Four(crc)).ToArray(), 3000).ConfigureAwait(false); }
            catch (IsoTpException)
            {
                if (await EcuCrcAsync(ecu, at, CommitBlock).ConfigureAwait(false) != crc) throw new FlashException($"The write at 0x{at:X6} wasn't confirmed.");
            }
            onBytes(at + CommitBlock - start);
        }
    }

    // ---- recovery ----

    /// <summary>
    /// Is this an ECU whose write was cut off? Yes if the kernel is still running, or if the ECU's own loader answers but
    /// nothing answers normal requests. An ECU that reports engine speed is running its program and isn't stuck.
    /// </summary>
    public static async Task<UdsFlash.DownloadProbe> ProbeStuckAsync(EcuClient ecu, CancellationToken ct = default)
    {
        if (await KernelIdAsync(ecu, ct).ConfigureAwait(false) != null) return UdsFlash.DownloadProbe.Accepted;
        if (await WritePreflight.ReadRpmAsync(ecu, ct).ConfigureAwait(false) != null) return UdsFlash.DownloadProbe.Refused;
        foreach (byte session in new byte[] { 0x03, 0x43 })
            try { if (await ecu.RequestAsync(new byte[] { 0x10, session }, 2000, ct: ct).ConfigureAwait(false) is [0x50, ..]) return UdsFlash.DownloadProbe.Accepted; }
            catch (IsoTpException) { }
        return UdsFlash.DownloadProbe.Unexpected;
    }
}
