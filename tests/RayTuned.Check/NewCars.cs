using RayTuned.Core;

/// <summary>
/// The Subarus added from Jengacat's definitions, read and written against strict pretend ECUs. There's no real ROM of any of
/// them here, so the ROMs are made up: random bytes with the calibration ID, markers and checksum table where the definitions
/// and FastECU say they are. This proves the sequence RayTuned sends, not that a real car takes it.
/// </summary>
static class NewCars
{
    public static byte[] Rom(string cal)
    {
        var l = CalFamily.For(cal)!.Layout;
        var rom = new byte[l.Size];
        new Random(cal.GetHashCode(StringComparison.Ordinal) & 0 | l.Size).NextBytes(rom);
        void Text(int at) { System.Text.Encoding.ASCII.GetBytes(cal).CopyTo(rom, at); rom[at + cal.Length] = 0; rom[at - 1] = 0; }
        switch (l.Id)
        {
            case "sh7059" or "wrx2mb" or "wrx25mb":
                Array.Fill(rom, (byte)0xFF);
                for (int i = 0x90000; i < 0x90000 + 5000; i++) rom[i] = (byte)(i * 7);
                Bytes.Put16(rom, l.CodeStart, 0x5555);
                Bytes.Put16(rom, l.Size - 0x0E, 0xAAAA);
                if (l.Id != "sh7059") { int loader = CalFamily.For(cal)!.Loader ?? 0xABCD; Bytes.Put16(rom, 0x6010, loader); Bytes.Put16(rom, 0x006C, loader); Bytes.Put16(rom, l.Size - 0x20, 0x5AA5); Bytes.Put16(rom, l.Size - 0x1E, 0x5AA5); }
                Text(l.Id == "sh7059" ? 0x28000 : 0x39CF5);
                break;
            case "rh850": Text(0x1611); break;
            default:
                var (id, table, outer, cpu) = l.Id switch
                {
                    "fa20d" => (0x8000, 0x13F500, 0x13F5E8, 0u),
                    "sh7058" => (0x2004, 0xFFB80, 0, 0u),
                    "mpc5743" => (0x16040, 0x183E00, 0x183EE0, 0x08F9C000u),
                    _ => (0x1C040, 0x3E3E00, 0x3E3EE0, 0x08F9C000u),
                };
                Text(id);
                int split = (table / 2) & ~3;
                void Entry(int at, int s, int e) { Bytes.Put32(rom, at, (uint)s + cpu); Bytes.Put32(rom, at + 4, (uint)e + cpu); Bytes.Put32(rom, at + 8, 0); }
                Array.Fill(rom, (byte)0xFF, table, l.Size - table);
                Entry(table, l.CodeStart, split - 1);
                Entry(table + 12, split, table - 1);
                Bytes.Put32(rom, table + 24, 0); Bytes.Put32(rom, table + 28, 0); Bytes.Put32(rom, table + 32, 0x5AA5A55A);
                if (outer > 0) Entry(outer, table, outer - 1);
                break;
        }
        l.Checksum.Fix(rom);
        return rom;
    }

    private static string? Why(Func<Task> act)
    {
        try { act().GetAwaiter().GetResult(); return null; }
        catch (Exception e) when (e is FlashException or RomReadException or IsoTpException) { return e.Message; }
    }

    private static (SimulatedEcu Ecu, EcuSession S) Car(byte[] rom, bool connect = true, bool wired = true)
    {
        var ecu = new SimulatedEcu(() => rom) { EngineRpm = 0 };
        var s = new EcuSession(new CanLink(new SimulatedTransport(ecu), wired));
        if (connect) s.ConnectAsync().GetAwaiter().GetResult(); else s.OpenForRecoveryAsync().GetAwaiter().GetResult();
        return (ecu, s);
    }

    /// <summary>The same ROM with a few hundred bytes changed at <paramref name="at"/>, checksums not fixed, and what it should become.</summary>
    private static (byte[] Tune, byte[] Fixed) Tune(byte[] rom, int at)
    {
        var t = (byte[])rom.Clone();
        for (int i = 0; i < 300; i++) t[at + i * 3] ^= 0x21;
        var f = (byte[])t.Clone();
        RomLayout.For(f)!.Checksum.Fix(f);
        return (t, f);
    }

    // ---- which car, which ECU, and what's allowed ----

    public static void Families(Action<bool, string> check)
    {
        foreach (var (cal, layout, read, write) in new[]
        {
            ("LT8D001A", RomLayout.Wrx2_5Mb, true, true), ("LT8F001C00G", RomLayout.Wrx2_5Mb, true, true), ("LG7F001A", RomLayout.Wrx2_5Mb, true, false), ("LG7F001F00G", RomLayout.Wrx2_5Mb, true, false), ("LT8J001A", RomLayout.Wrx2_5Mb, true, false), ("LG7G001A", RomLayout.Wrx2_5Mb, true, false),
            ("AF56001A", RomLayout.Sh7059, true, true), ("EA1M210A", RomLayout.Sh72531, true, true), ("EB4M210A", RomLayout.Sh72531, true, true), ("EP5A210A", RomLayout.Sh7058, true, true),
            ("EH3J280k", RomLayout.Mpc5743, true, true), ("XS1J280k", RomLayout.Mpc5743, true, true), ("XE1L710e", RomLayout.Mpc5746, true, true), ("XF2L710e00G", RomLayout.Mpc5746, true, false),
            ("ZF2L710e00G", RomLayout.Mpc5746, true, false), ("LHBHB10B", RomLayout.Rh850, false, false), ("LHBHB10B00G", RomLayout.Rh850, false, false), ("LHBT110aA0G", RomLayout.Rh850, false, false),
        })
        {
            var rom = Rom(cal);
            var f = CalFamily.For(cal)!;
            bool ok = f.Layout == layout && f.CanRead == read && f.CanWrite == write && RomLayout.For(rom) == layout && layout.CalId(rom) == cal && layout.Checksum.IsValid(rom);
            var (_, fixedTune) = Tune(rom, layout.CodeStart + 0x20000);
            check(ok && layout.Checksum.IsValid(fixedTune) && !fixedTune.AsSpan().SequenceEqual(rom), $"{cal}: {layout.Name}, {(read ? "read" : "not read")}, {(write ? "written" : "not written")}; its ID and checksums are found and an edit can be fixed");
            check((WritePreflight.PrepareImage(rom) != null) == read, $"{cal}: {(read ? "a file RayTuned knows how to write" : "never made ready to write")}");
            check(RomCheck.Classify(rom).Kind == RomKind.Unverified && !layout.TouchesProtected(layout.CodeStart + 0x20000, 4) && (layout.CodeStart == 0 || layout.TouchesProtected(layout.CodeStart - 1, 1)), $"{cal}: opens as an unlisted ROM with its boot area protected");
        }
        check(CalFamily.SameId("XF2L710e", "XF2L710e00G") && !CalFamily.SameId("XF2L710e", "XF2L710g00G") && !CalFamily.SameId("XE1L710e", "XE1L710E"), "an ID cut to 8 characters is the same calibration, a different letter or capital isn't");
        check(RomCheck.Classify(Rom("LT8D001A")[..0x180000]).Kind == RomKind.Partial, "the first 1.5 MB of a bigger ROM is an incomplete file, not a Forester's ROM");
        check(!RomLayout.Rh850.Checksum.IsValid(Rom("LHBHB10B").Reverse().ToArray()), "the RH850's checksum is worked out little-endian");
    }

    // ---- the Hitachi ones ----

    public static void Hitachi(Action<bool, string> check)
    {
        foreach (var cal in new[] { "AF56001A", "LT8D001A", "LT8F001C00G" })
        {
            var rom = Rom(cal);
            var l = RomLayout.For(rom)!;
            var (tune, done) = Tune(rom, 0x91000);
            var (ecu, s) = Car(rom);
            check(s.Info is { CanRead: true, NoWrite: null, IsSubaruEcu: true } && s.Info.CalId == cal && s.Info.Vehicle.Platform == Platform.OtherSubaru, $"{cal}: connects as {s.Info?.Vehicle.Name}");
            var b = s.BackupRomAsync().GetAwaiter().GetResult();
            check(b.StoppedAt == null && b.Rom.AsSpan().SequenceEqual(rom), $"{cal}: the backup is the whole {l.SizeText} ROM");
            var notes = new List<string>();
            check(Why(() => EcuFlasher.TestAsync(s, tune, b, 13.0, notes.Add)) == null && ecu.WrittenCode().Length == 0 && notes.Contains(SubaruFlasher.TestPassedNote) && !notes.Contains(SubaruFlasher.ErasingNote), $"{cal}: a test write stops before the erase");
            s.CloseAsync().GetAwaiter().GetResult();
            var (ecu2, s2) = Car(rom);
            var why = Why(() => EcuFlasher.FlashAsync(s2, tune, b, 13.0));
            check(why == null && ecu2.WrittenCode().AsSpan().SequenceEqual(new Ssm4Cipher().Encrypt(done.AsSpan(l.CodeStart, l.CodeLength).ToArray())), $"{cal}: a tune is written byte for byte from 0x{l.CodeStart:X} {why}");
            s2.CloseAsync().GetAwaiter().GetResult();
        }
        // The same family of ECU in a car from 2022 on.
        var late = Rom("LT8J001A");
        var (lateEcu, ls) = Car(late);
        check(ls.Info is { CanRead: true, NoWrite: not null } && Why(() => EcuFlasher.FlashAsync(ls, late, null, 13.0))?.Contains(CalFamily.NoWrite2022) == true && lateEcu.WrittenCode().Length == 0 && lateEcu.SecurityAccessSeen == 0, "a 2022 Ascent can be read but is never written");
        check(Why(() => EcuFlasher.TestAsync(ls, late, null, 13.0))?.Contains(CalFamily.NoWrite2022) == true, "and doesn't get a test write either");
        ls.CloseAsync().GetAwaiter().GetResult();
        Loaders(check);
        var (_, rs) = Car(Rom("LHBHB10B"));
        check(rs.Info is { CanRead: false, NoWrite: not null } && Why(() => rs.BackupRomAsync()) != null, "a 2022+ WRX is neither read nor written");
        rs.CloseAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Cars with the 2020 WRX's chip but other flashing code in the ECU: the Ascent takes the same write, the Legacy XT and
    /// Outback XT don't. Found with their real ROMs in the emulator (RayTuned-Notes, ecu-protocol/2015-2021-sh7254x.md).
    /// </summary>
    private static void Loaders(Action<bool, string> check)
    {
        // The calibration, as each of the real ROMs has it.
        string? Id(string text)
        {
            var rom = Rom("LT8D001A");
            Array.Fill(rom, (byte)0xFF, 0x39CF0, 40);
            System.Text.Encoding.ASCII.GetBytes("\0\0U@\x10" + text).CopyTo(rom, 0x39CF0);
            return RomLayout.Wrx2_5Mb.CalId(rom);
        }
        check(Id("LT8DA00A2.4 TURBO     ") == "LT8DA00A" && Id("LT8F101C00G\0\0\0\0\0") == "LT8F101C00G" && Id("LG7D900B00G\0\0\0\0\x002.4 TU") == "LG7D900B00G" && Id("LG7D900B\0") == "LG7D900B", "the Ascent's and Legacy XT's calibration is found with more behind it");
        check(Id("LT8F101C00G9\0") == null && Id("LT8F101CXYZ\0") == null && Id("LT8DA00A2.5 TURBO") == null && Id("XLT8DA00A2.4 TURBO") == null, "but not in something that only starts like one");

        // An Ascent and a WRX: the same size and chip, never the same ROM.
        var (ascent, wrx) = (Rom("LT8F001C00G"), Rom("LF9G001A"));
        foreach (var (car, file, what) in new[] { (ascent, wrx, "a WRX file isn't written to an Ascent"), (wrx, ascent, "an Ascent file isn't written to a WRX") })
        {
            var (ecu, s) = Car(car);
            foreach (var test in new[] { false, true })
            {
                var why = Why(() => test ? EcuFlasher.TestAsync(s, file, null, 13.0, allowDifferentCalId: true) : EcuFlasher.FlashAsync(s, file, null, 13.0, allowDifferentCalId: true));
                check(why?.Contains("different kind of ECU") == true && why.Contains("Nothing was changed") && ecu.SecurityAccessSeen == 0 && ecu.WrittenCode().Length == 0, $"{what}, {(test ? "nor test-written" : "even if you say it's right")}: {why}");
            }
            s.CloseAsync().GetAwaiter().GetResult();
        }

        // The Legacy XT and Outback XT.
        var legacy = Rom("LG7D001B00G");
        var (lEcu, ls) = Car(legacy);
        check(ls.Info is { CanRead: true, NoWrite: CalFamily.NoWriteLegacyXt, Vehicle.Name: "2020 Subaru Legacy" }, "a Legacy XT connects, and says why it isn't written");
        var backup = ls.BackupRomAsync().GetAwaiter().GetResult();
        check(backup.StoppedAt == null && backup.Rom.AsSpan().SequenceEqual(legacy), "a Legacy XT can still be read");
        int unlocks = lEcu.SecurityAccessSeen;
        check(new[] { Why(() => EcuFlasher.FlashAsync(ls, legacy, backup, 13.0)), Why(() => EcuFlasher.TestAsync(ls, legacy, backup, 13.0)), Why(() => EcuFlasher.RestoreAsync(ls, backup, 13.0)), Why(() => EcuFlasher.FlashAsync(ls, ascent, null, 13.0, allowDifferentCalId: true)) }
            .All(w => w?.Contains(CalFamily.NoWriteLegacyXt) == true) && lEcu.SecurityAccessSeen == unlocks && lEcu.WrittenCode().Length == 0, "but not written, test-written or restored, and an Ascent's file doesn't get around that");
        // If something ever got past all that: the ECU says nothing to 34, and the erase comes after it.
        var past = Why(() => SubaruFlasher.WriteRomCodeAsync(ls, RomLayout.Wrx2_5Mb, legacy[0x6000..], new Ssm4Cipher(), EngineProfile.HitachiTurbo));
        check(past != null && lEcu.WrittenCode().Length == 0 && !lEcu.WasErased, $"and the write itself would stop before the erase: {past}");
        ls.CloseAsync().GetAwaiter().GetResult();
        var (rEcu, rs) = Car(legacy, connect: false);
        rEcu.SetInKernel(true);
        check(Why(() => EcuFlasher.RecoverAsync(rs, backup))?.Contains(CalFamily.NoWriteLegacyXt) == true, "recovering one says the same, not that the cable is out");
        rs.CloseAsync().GetAwaiter().GetResult();

        // An Ascent whose ROM wants flashing code nobody has looked at.
        var odd = (byte[])ascent.Clone();
        Bytes.Put16(odd, 0x6010, 0x0607); Bytes.Put16(odd, 0x006C, 0x0607);
        RomLayout.Wrx2_5Mb.Checksum.Fix(odd);
        var (oEcu, os) = Car(odd);
        check(RomLayout.Wrx2_5Mb.Checksum.IsValid(odd) && Why(() => EcuFlasher.FlashAsync(os, odd, null, 13.0)) is { } no && no.Contains("0x0607") && no.Contains("the 2019–2021 Ascent") && no.Contains("Nothing was changed") && oEcu.SecurityAccessSeen == 0, "an Ascent ROM for other flashing code isn't written");
        os.CloseAsync().GetAwaiter().GetResult();

        // An Ascent left without a program takes its own ROM back.
        var (aEcu, aSession) = Car(ascent, connect: false);
        aEcu.SetInKernel(true);
        var again = Why(() => EcuFlasher.RecoverAsync(aSession, new RomBackup(ascent, null)));
        check(again == null && aEcu.WrittenCode().AsSpan().SequenceEqual(new Ssm4Cipher().Encrypt(ascent[0x6000..])), $"an Ascent left without a program takes its backup back {again}");
        aSession.CloseAsync().GetAwaiter().GetResult();
    }

    // ---- the Denso ones with a program of their own ----

    /// <summary>Reading a 2022+ BRZ as the factory made it, with no outer checksum. One read is enough, and it opens ready to edit.</summary>
    public static void BlankOuter(Action<bool, string> check)
    {
        var rom = Rom("ZF2P100X00G");
        rom.AsSpan(0x3E3EE0, 24).Fill(0xFF);
        var (_, s) = Car(rom);
        var notes = new List<string>();
        var b = s.BackupRomAsync(notes.Add).GetAwaiter().GetResult();
        var l = RomLayout.Mpc5746;
        check(b.Rom.AsSpan(l.CodeStart, l.CodeLength).SequenceEqual(rom.AsSpan(l.CodeStart, l.CodeLength)) && !notes.Any(n => n.Contains("read again")) && RomCheck.Classify(b.Rom).Kind == RomKind.Unverified,
            "ZF2P100X00G: with no outer checksum, as on the real ones, it's read once and isn't taken for a damaged ROM");
        s.CloseAsync().GetAwaiter().GetResult();
    }

    public static void Denso(Action<bool, string> check, string cal)
    {
        var rom = Rom(cal);
        var l = RomLayout.For(rom)!;
        int lo = l.CodeStart, len = l.CodeLength;
        bool Same(byte[] a, byte[] b) => a.AsSpan(lo, len).SequenceEqual(b.AsSpan(lo, len));
        var (tune, done) = Tune(rom, lo + 0x40000);
        bool write = CalFamily.For(cal)!.CanWrite;

        var jobs = new List<Action> { () =>
        {
            var (ecu, s) = Car(rom);
            check(s.Info?.CalId == cal && s.Info.CanRead && (s.Info.NoWrite == null) == write, $"{cal}: connects as {s.Info?.Vehicle.Name}");
            var b = s.BackupRomAsync().GetAwaiter().GetResult();
            check(Same(b.Rom, rom) && RomReader.SelfVerifies(b.Rom) && !ecu.Denso!.InKernel && ecu.Denso.EraseRequests == 0, $"{cal}: the backup is right, it checks itself, and the ECU is back to normal");
            s.CloseAsync().GetAwaiter().GetResult();
        } };
        if (!write)
            jobs.Add(() =>
            {
                var (ecu, s) = Car(rom);
                check(Why(() => EcuFlasher.FlashAsync(s, tune, null, 13.0, allowDifferentCalId: true))?.Contains(CalFamily.NoWrite2022) == true && ecu.Denso is { EraseRequests: 0, JumpRequests: 0 } && Same(ecu.Denso.Flash, rom), $"{cal}: a 2022+ car is never written");
                s.CloseAsync().GetAwaiter().GetResult();
            });
        else
        {
            jobs.Add(() =>
            {
                var (ecu, s) = Car(rom);
                var notes = new List<string>();
                check(Why(() => EcuFlasher.TestAsync(s, tune, null, 13.0, notes.Add)) == null && ecu.Denso is { EraseRequests: 0, NoProgram: false } && Same(ecu.Denso.Flash, rom) && notes.Contains(SubaruFlasher.TestPassedNote) && !notes.Contains(SubaruFlasher.ErasingNote),
                    $"{cal}: a test write stops before the erase");
                var why = Why(() => EcuFlasher.FlashAsync(s, tune, null, 13.0));
                check(why == null && Same(ecu.Denso!.Flash, done) && ecu.Denso is { NoProgram: false, EraseRequests: 1 } && ecu.Denso.Flash.AsSpan(0, lo).SequenceEqual(rom.AsSpan(0, lo)) && ecu.Denso.Flash.AsSpan(lo + len).SequenceEqual(rom.AsSpan(lo + len)),
                    $"{cal}: a tune is written byte for byte right after it, and nothing outside it is touched {why}");
                s.CloseAsync().GetAwaiter().GetResult();
            });
            jobs.Add(() =>
            {
                var (ecu, s) = Car(rom, connect: false);
                ecu.Denso!.CutOff();
                check(EcuFlasher.RecoverAsync(s, new RomBackup(rom, null)).GetAwaiter().GetResult() == len && Same(ecu.Denso.Flash, rom) && !ecu.Denso.NoProgram, $"{cal}: an ECU left without a program is recovered from the backup");
                s.CloseAsync().GetAwaiter().GetResult();
            });
        }
        jobs.Add(() =>
        {
            // A checksum over bytes that aren't sent couldn't come out right in the ECU, whatever the file says.
            var odd = (byte[])rom.Clone();
            int table = l.DoNotTouch[1].Start;
            Bytes.Put32(odd, table, (uint)(lo - 0x100) + l.CpuBase);
            l.Checksum.Fix(odd);
            var (ecu, s) = Car(rom);
            check(Why(() => DensoFlasher.WriteRomAsync(s.Ecu, l, odd))?.Contains("Nothing was changed") == true && ecu.Denso!.EraseRequests == 0, $"{cal}: a file whose checksums cover more than what's written is refused");
            s.CloseAsync().GetAwaiter().GetResult();
        });
        Parallel.Invoke(jobs.ToArray());
    }

    // ---- the Denso one that needs a program sent to it ----

    public static void Sh7058(Action<bool, string> check)
    {
        var rom = Rom("EP5A210A");
        var (tune, done) = Tune(rom, 0x48000);
        const int last = 0xE0000;   // the checksum table is in the last block, so that one always changes with a tune
        check(DensoSh7058Flasher.Blocks.Sum(b => b.Length) == 0x100000 && DensoSh7058Flasher.Blocks.Length == 16, "SH7058: the flash blocks cover the whole 1 MB");
        // The program sent to the ECU has to be the one the notices link the source of: this is its hash in FastECU-kernels at 40cb8a2.
        using (var k = typeof(DensoSh7058Flasher).Assembly.GetManifestResourceStream("ssmk_can_tp_sh7058.bin")!)
        {
            var bin = new byte[k.Length]; k.ReadExactly(bin);
            var hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.ASCII.GetBytes($"blob {bin.Length}\0").Concat(bin).ToArray());
            check(Convert.ToHexString(hash) == "EFDDD32039E262230DBEE942727BB7296F9D53FC", "SH7058: the program sent to the ECU is the one the notices link to");
        }
        check(DensoSh7058Flasher.Crc("123456789"u8) != 0xCBF43926 && DensoSh7058Flasher.KernelPayload().Length % 128 == 0, "SH7058: the kernel's own CRC, and a program in whole blocks");

        foreach (var both in new[] { false, true })
        {
            var (ecu, s) = Car(rom);
            var sim = ecu.Sh7058!;
            sim.BothSessions = both;
            var b = s.BackupRomAsync().GetAwaiter().GetResult();
            check(b.StoppedAt == null && b.Rom.AsSpan().SequenceEqual(rom) && sim is { InKernel: true, FlashOn: false } && sim.Erased.Count == 0, $"SH7058: the backup is the whole 1 MB, boot area too ({(both ? "both sessions" : "one session")})");
            var notes = new List<string>();
            check(Why(() => EcuFlasher.TestAsync(s, tune, b, 13.0, notes.Add)) == null && sim is { FlashOn: false, CommitRequests: 0 } && sim.Erased.Count == 0 && notes.Contains(SubaruFlasher.TestPassedNote), "SH7058: a test write stops before the erase, with the flash still protected");
            double p = 0;
            var why = Why(() => EcuFlasher.FlashAsync(s, tune, b, 13.0, onProgress: x => p = x));
            check(why == null && sim.Flash.AsSpan().SequenceEqual(done) && sim.Erased.SequenceEqual(new[] { 0x40000, last }) && p == 1, $"SH7058: only the two blocks that differ are erased, and the ECU ends up with exactly the tune {why}");
            int commits = sim.CommitRequests;
            check(EcuFlasher.FlashAsync(s, tune, b, 13.0).GetAwaiter().GetResult() == 0 && sim.Erased.Count == 2 && sim.CommitRequests == commits, "SH7058: writing the same file again changes nothing");
            s.CloseAsync().GetAwaiter().GetResult();
        }
        {
            var (ecu, s) = Car(rom);
            var sim = ecu.Sh7058!;
            sim.LoseAnswerAt = 0x40000;
            check(Why(() => EcuFlasher.FlashAsync(s, tune, null, 13.0)) == null && sim.Flash.AsSpan().SequenceEqual(done) && sim.Erased.Count(a => a == 0x40000) == 1, "SH7058: a lost answer to an erase is settled by CRC, not by erasing twice");
            sim.LoseAnswerAt = 0x43000;
            check(Why(() => EcuFlasher.FlashAsync(s, rom, null, 13.0)) == null && sim.Flash.AsSpan().SequenceEqual(rom) && sim.Erased.Count(a => a == 0x40000) == 2, "SH7058: a lost answer to a write is settled by CRC too");
            sim.RefuseCommits = (0x44000, 1);
            check(Why(() => EcuFlasher.FlashAsync(s, tune, null, 13.0)) == null && sim.Flash.AsSpan().SequenceEqual(done) && sim.Erased.Count(a => a == 0x40000) == 4, "SH7058: a refused write erases that block and does it again");
            s.CloseAsync().GetAwaiter().GetResult();
        }
        {
            var (ecu, s) = Car(rom);
            var sim = ecu.Sh7058!;
            sim.RefuseCommits = (0x45000, 99);
            var why = Why(() => EcuFlasher.FlashAsync(s, tune, null, 13.0));
            check(why?.Contains("0x040000") == true && why.Contains("Leave the ignition on") && !sim.HasProgram, "SH7058: a write that can't finish says where and what to do");
            sim.RefuseCommits = default;
            check(Why(() => EcuFlasher.FlashAsync(s, tune, null, 13.0)) == null && sim.Flash.AsSpan().SequenceEqual(done), "SH7058: writing again right after finishes it");
            sim.RefuseCommits = (0x45000, 99);
            Why(() => EcuFlasher.FlashAsync(s, rom, null, 13.0));
            sim.RefuseCommits = default;
            s.CloseAsync().GetAwaiter().GetResult();

            // The ignition went off in the middle of it: only the ECU's own loader is left.
            sim.PowerCycle();
            var again = new EcuSession(new SimulatedTransport(ecu));
            bool silent = false;
            try { again.ConnectAsync().GetAwaiter().GetResult(); } catch (NoEcuAnswerException) { silent = true; }
            check(silent && Why(() => EcuFlasher.RecoverAsync(again, new RomBackup(rom, null))) == null && sim.Flash.AsSpan().SequenceEqual(rom), "SH7058: an ECU without a program is recovered through its own loader");
            again.CloseAsync().GetAwaiter().GetResult();
        }
        {
            var (ecu, s) = Car(rom);
            var sim = ecu.Sh7058!;
            check(Why(() => EcuFlasher.RecoverAsync(s, new RomBackup(rom, null)))?.Contains("isn't stuck") == true && !sim.InKernel, "SH7058: recovery is refused on a car that's running normally");
            var boot = (byte[])rom.Clone();
            boot[0x3000] ^= 1;
            check(Why(() => EcuFlasher.FlashAsync(s, boot, null, 13.0)) is { } w && w.Contains("first 32 KB") && w.Contains("Nothing was changed") && sim.Erased.Count == 0 && !sim.FlashOn, "SH7058: a file with another boot area is refused before anything is erased");
            var brz = Rom("EA1M210A");
            check(Why(() => EcuFlasher.FlashAsync(s, brz, null, 13.0, allowDifferentCalId: true))?.Contains("different kind of ECU") == true, "SH7058: another ECU's file is refused");
            s.CloseAsync().GetAwaiter().GetResult();
            var (_, air) = Car(rom, wired: false);
            check(Why(() => EcuFlasher.FlashAsync(air, tune, null, 13.0))?.Contains("Bluetooth") == true, "SH7058: refused over Bluetooth");
            air.CloseAsync().GetAwaiter().GetResult();
        }
    }

    // ---- the definitions of every car, from Jengacat's own files ----

    public static void Definitions(Action<bool, string> check)
    {
        var src = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "GitHub Source Files");
        var files = Directory.Exists(src) ? Directory.GetDirectories(src, "subaru-*-defs-*").Select(d => Path.Combine(d, "definitions", "romraider")).Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*RomRaider.xml")).ToList() : new();
        if (files.Count == 0) { Console.WriteLine("SKIP  Jengacat's definition files not found"); return; }
        var tmp = Path.Combine(Path.GetTempPath(), "raytuned-defs-" + Guid.NewGuid().ToString("N"));
        var live = Path.Combine(tmp, "live");
        try
        {
            Parallel.ForEach(files, p => { using var s = File.OpenRead(p); DefinitionsDownloader.SplitStreamAsync(s, Path.Combine(tmp, Path.GetFileName(p))).GetAwaiter().GetResult(); });
            int installed = files.Sum(p => DefinitionsDownloader.InstallPlatform(Path.Combine(tmp, Path.GetFileName(p)), Path.GetFileName(p), live));
            check(installed == Directory.GetFiles(live, "*.xml").Length, $"definitions: {files.Count} files install as {installed} calibrations and none overwrites another");

            var lib = new DefinitionLibrary();
            lib.Folders.Add(live);
            long before = GC.GetTotalMemory(true);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            lib.Refresh();
            var first = clock.Elapsed;
            clock.Restart(); lib.Refresh();
            long held = GC.GetTotalMemory(true) - before;
            var roms = lib.All.Where(h => !h.IsBase).ToList();
            check(lib.All.Count == installed && lib.Problems.Count == 0 && held < 20_000_000, $"definitions: all {installed} are found in {first.TotalSeconds:0.0} s (again in {clock.ElapsedMilliseconds} ms) and take {held / 1e6:0.0} MB of memory");

            // Every calibration belongs to a car on the list, and its ID is where RayTuned looks for it.
            static int? Fixed(RomLayout l) => l.Id switch { "fa20d" => 0x8000, "sh7058" => 0x2004, "mpc5743" => 0x16040, "mpc5746" => 0x1C040, _ => null };
            var strange = roms.Where(h => CalFamily.For(h.RomId.InternalIdString) is not { } f || h.RomId.XmlId != h.RomId.InternalIdString || (Fixed(f.Layout) is int at ? h.RomId.InternalIdAddress != at : !FoundAt(f.Layout, h.RomId))).Select(h => h.RomId.XmlId).ToList();
            check(strange.Count == 0, $"definitions: all {roms.Count} calibrations are of a car on the list, with the ID where RayTuned looks {string.Join(", ", strange.Take(12))}{(strange.Count > 12 ? $" and {strange.Count - 12} more" : "")}");

            // One of each family, opened on a made-up ROM: every table has to be inside the file.
            var bad = new System.Collections.Concurrent.ConcurrentBag<string>();
            var few = new System.Collections.Concurrent.ConcurrentBag<string>();
            var one = roms.GroupBy(h => CalFamily.All.SelectMany(f => f.Prefixes).First(p => h.RomId.XmlId.StartsWith(p, StringComparison.Ordinal))).SelectMany(g => new[] { g.First(), g.Last() }.Distinct()).ToList();
            Parallel.ForEach(one, new ParallelOptions { MaxDegreeOfParallelism = 6 }, h =>
            {
                var l = CalFamily.For(h.RomId.XmlId)!.Layout;
                var rom = new byte[l.Size];
                System.Text.Encoding.ASCII.GetBytes(h.RomId.InternalIdString!).CopyTo(rom, h.RomId.InternalIdAddress!.Value);
                var m = lib.MatchesFor(rom);
                if (m.Count != 1 || m[0].RomId.XmlId != h.RomId.XmlId) { bad.Add($"{h.RomId.XmlId}: {m.Count} matches"); return; }
                var def = lib.Resolve(m[0]);
                var doc = new TuneDocument("x.bin", rom, def);
                int open = 0, no = 0;
                foreach (var t in def.Tables)
                    try
                    {
                        if (doc.IsSwitch(t)) { if (doc.Switch(t.Name) is { } s && s.Address >= 0 && s.Address + s.Length <= rom.Length) open++; else no++; }
                        else if (doc.Table(t.Name) is { } x) { doc.Values(x); x.X?.Values(rom); x.Y?.Values(rom); open++; }
                        else no++;
                    }
                    catch (Exception) { bad.Add($"{h.RomId.XmlId}: {t.Name} is outside the ROM"); }
                if (def.MissingIncludes.Count > 0) bad.Add($"{h.RomId.XmlId}: no {string.Join(", ", def.MissingIncludes)}");
                if (open < 100 || no > open / 5) few.Add($"{h.RomId.XmlId}: {open} open, {no} don't");
            });
            check(bad.IsEmpty, $"definitions: {one.Count} ROMs, first and last of every family, open with every table inside the file {string.Join("; ", bad.Take(8))}");
            check(few.IsEmpty, $"definitions: and nearly every table can be shown {string.Join("; ", few.Take(12))}");
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    private static bool FoundAt(RomLayout l, RomId id)
    {
        var rom = new byte[l.Size];
        System.Text.Encoding.ASCII.GetBytes(id.InternalIdString!).CopyTo(rom, id.InternalIdAddress!.Value);
        return l.CalId(rom) == id.InternalIdString;
    }
}
