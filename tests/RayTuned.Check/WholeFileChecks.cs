using RayTuned.Core;

/// <summary>ROM files that aren't the size the definitions go by: they're lined up when one opens, and saved at the size they had. <see cref="Real"/> goes through this PC's own files; the other ROMs are made up.</summary>
static class WholeFileChecks
{
    /// <summary>A size a kind of ROM comes in, and where in the ROM such a file starts.</summary>
    private static readonly (string Cal, int Size, int At)[] Shapes =
    {
        ("ZF2P100X00G", 0x3DFF00, 0x4000), ("XF2L710e00G", 0x3DFF00, 0x4000), ("XE1L710e", 0x400000, -0x10000), ("XE1M300A00G", 0x3D3F00, 0x10000),
        ("XE1J301m00G", 0x3D3F00, 0x10000), ("EH3J280k", 0x180000, 0x8000), ("XH3N500S", 0x173F00, 0x10000), ("LHBHB10B00G", 0x400000, -0x10000),
    };

    /// <summary>A file of a ROM at another size, with something of its own in what isn't the ROM.</summary>
    private static byte[] Cut(byte[] rom, int size, int at)
    {
        var file = new byte[size];
        new Random(size).NextBytes(file);
        int from = Math.Max(0, at), to = Math.Min(rom.Length, at + size);
        rom.AsSpan(from, to - from).CopyTo(file.AsSpan(from - at));
        return file;
    }

    private static void Sizes(Action<bool, string> check)
    {
        foreach (var (cal, size, at) in Shapes)
        {
            var rom = NewCars.Rom(cal);
            var layout = RomLayout.For(rom)!;
            // What a shorter file doesn't have reads as unused. Nothing of the ROM that's written is in there.
            var want = (byte[])rom.Clone();
            if (at > 0) want.AsSpan(0, at).Fill(0xFF);
            if (at + size < want.Length) want.AsSpan(at + size).Fill(0xFF);
            var file = Cut(rom, size, at);
            var f = RomFile.From(file);
            check(f.Rom.AsSpan().SequenceEqual(want) && layout.CalId(f.Rom) == cal && layout.Checksum.IsValid(f.Rom), $"file sizes: {cal} in a file of 0x{size:X} is lined up with its ROM, and the checksum is right");
            check(Math.Max(0, at) <= layout.CodeStart && Math.Min(rom.Length, at + size) >= layout.CodeStart + layout.CodeLength, $"file sizes: {cal}: it has everything that's ever written to the car");
            check(f.ToBytes().AsSpan().SequenceEqual(file), $"file sizes: {cal}: and goes back together byte for byte");
            int edit = layout.CodeStart + 0x20000;
            var tune = RomCheck.BuildUnsigned(f.Rom, layout, new List<(int Address, byte[] Bytes)> { (edit, new[] { (byte)~rom[edit] }) });
            var saved = (f with { Rom = tune }).ToBytes();
            var sums = layout.Checksum.Area(f.Rom);
            check(saved.Length == size && RomFile.From(saved).Rom.AsSpan().SequenceEqual(tune) && layout.Checksum.IsValid(tune)
                && Enumerable.Range(0, size).Where(i => saved[i] != file[i]).All(i => i + at == edit || (i + at >= sums.Start && i + at <= sums.End)), $"file sizes: {cal}: a tune is saved at the size the file had, with only the change and the checksum in it");
            check(RomFile.From(rom) is { Outside: null } whole && ReferenceEquals(whole.Rom, rom) && ReferenceEquals(whole.ToBytes(), rom), $"file sizes: {cal}: a file of just the ROM is left as it is");
            check(RomFile.From(file[..^1]) is var less && less.Rom.Length == size - 1 && less.Outside == null, $"file sizes: {cal}: one that's a byte short isn't taken for it");
        }
        // The Forester XT's ROM is 1.5 MB too, and isn't one of these.
        var forester = NewCars.Rom("AF56001A");
        check(forester.Length == 0x180000 && ReferenceEquals(RomFile.From(forester).Rom, forester), "file sizes: a 1.5 MB Forester XT ROM is left as it is");

        // The factory left the outer checksum blank on some. On any other a blank one means damage.
        foreach (var (cal, may) in new[] { ("ZF2P100X00G", true), ("XF2L710e00G", true), ("ZSUB000fz0G", true), ("XE1J301m00G", true), ("XE1L710e", false), ("XHVN051D00G", false), ("EH3J280k", false), ("ZA1JB01C", false) })
        {
            var rom = NewCars.Rom(cal); var layout = RomLayout.For(rom)!;
            int outer = layout == RomLayout.Mpc5746 ? 0x3E3EE0 : layout == RomLayout.Mpc5743 ? 0x183EE0 : 0x13F5E8;
            bool filled = layout.Checksum.IsValid(rom);
            var wrong = (byte[])rom.Clone(); wrong[outer + 9] ^= 1;
            rom.AsSpan(outer, 24).Fill(0xFF);
            check(filled && !layout.Checksum.IsValid(wrong) && layout.Checksum.IsValid(rom) == may, $"{cal}: a blank outer checksum is {(may ? "how the factory made it" : "damage")}, and a wrong one always is");
            var tune = (byte[])rom.Clone(); tune[layout.CodeStart + 0x20000] ^= 1;
            layout.Checksum.Fix(tune);
            if (may) check(layout.Checksum.IsValid(tune) && tune.AsSpan(outer, 24).IndexOfAnyExcept((byte)0xFF) < 0, $"{cal}: a tune of it leaves the outer checksum blank");
        }
    }

    /// <summary>Every real file of these sizes here. They're only read. With RAYTUNED_DEFS set to a folder of definitions, each is opened with its own as well.</summary>
    public static void Real(Action<bool, string> check, string folder)
    {
        DefinitionLibrary? lib = null;
        if (Environment.GetEnvironmentVariable("RAYTUNED_DEFS") is { Length: > 0 } defs) { lib = new(); lib.Folders.Add(defs); lib.Refresh(); }
        int opened = 0;
        var none = new System.Collections.Concurrent.ConcurrentBag<string>();
        if (!Directory.Exists(folder)) { Console.WriteLine("SKIP  file sizes: no ROM collection here"); return; }
        var sizes = Shapes.Select(s => (long)s.Size).ToHashSet();
        var bad = new System.Collections.Concurrent.ConcurrentBag<string>();
        var seen = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var files = new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => sizes.Contains(f.Length)).ToList();
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 4 }, info =>
        {
            var file = File.ReadAllBytes(info.FullName);
            var f = RomFile.From(file);
            var layout = RomLayout.For(f.Rom);
            // Other cars have files of these sizes too, and RayTuned doesn't know them.
            if (layout?.CalId(f.Rom) is not { } cal || CalFamily.For(cal)?.Layout != layout) { seen.AddOrUpdate("unknown", 1, (_, n) => n + 1); return; }
            if (f.Rom == file) { seen.AddOrUpdate("as it is", 1, (_, n) => n + 1); return; }
            seen.AddOrUpdate($"{layout.Id} 0x{info.Length:X}", 1, (_, n) => n + 1);
            if (!layout.Checksum.IsValid(f.Rom) || RomCheck.Classify(f.Rom).Kind != RomKind.Unverified) bad.Add($"{cal}: checksum");
            if (!f.ToBytes().AsSpan().SequenceEqual(file)) bad.Add($"{cal}: doesn't go back together");
            int edit = layout.CodeStart + 0x20000;
            var tune = RomCheck.BuildUnsigned(f.Rom, layout, new List<(int Address, byte[] Bytes)> { (edit, new[] { (byte)~f.Rom[edit] }) });
            var again = RomFile.From((f with { Rom = tune }).ToBytes());
            if (again.Size != file.Length || !again.Rom.AsSpan().SequenceEqual(tune) || !layout.Checksum.IsValid(again.Rom)) bad.Add($"{cal}: a tune of it doesn't open again");
            if (lib == null) return;
            if (lib.MatchesFor(f.Rom) is not { Count: > 0 } m) { none.Add(cal); return; }
            if (!CalFamily.SameId(m[0].RomId.XmlId.Split('_')[0], cal)) { bad.Add($"{cal}: opens with {m[0].RomId.XmlId}"); return; }
            var doc = new TuneDocument(info.FullName, f, lib.Resolve(m[0]));
            int shown = doc.Definition.Tables.Count(t => doc.IsSwitch(t) ? doc.Switch(t.Name) != null : doc.Table(t.Name) is { } x && doc.Values(x).Length > 0);
            if (!doc.CanEdit || shown < 100 || shown < doc.Definition.Tables.Count * 4 / 5) bad.Add($"{cal}: only {shown} of {doc.Definition.Tables.Count} tables");
            Interlocked.Increment(ref opened);
        });
        check(bad.IsEmpty, $"file sizes: every real file here opens with its checksum right, saves at its own size and opens again ({string.Join(", ", bad.Distinct().Take(8))})");
        Console.WriteLine("      real files: " + string.Join(", ", seen.OrderBy(k => k.Key).Select(k => $"{k.Key}: {k.Value}")));
        if (lib != null) Console.WriteLine($"      {opened} opened with their definition, {none.Count} have none: {string.Join(", ", none.Distinct().Order())}");
        check(seen.Count(k => k.Key.Contains("0x")) == 6, $"file sizes: all six kinds were among them ({string.Join(", ", seen.Keys)})");
    }

    public static void Run(Action<bool, string> check)
    {
        Sizes(check);
        var rom = NewCars.Rom("LHBHB10B00G");   // real ones have 11 characters
        var front = new byte[0x10000];
        new Random(5).NextBytes(front);
        var whole = front.Concat(rom).ToArray();

        var f = RomFile.From(whole);
        check(whole.Length == 0x400000 && f.Rom.AsSpan().SequenceEqual(rom) && f.Outside!.AsSpan().SequenceEqual(front) && RomLayout.For(f.Rom) == RomLayout.Rh850, "whole file: a 4 MB file of a 2022+ WRX is the ROM with 64 KB ahead of it");
        check(f.ToBytes().AsSpan().SequenceEqual(whole), "whole file: and goes back together byte for byte");
        check(RomFile.From(rom) is { Outside: null } plain && ReferenceEquals(plain.Rom, rom) && ReferenceEquals(plain.ToBytes(), rom), "whole file: a 4,032 KB file is left as it is");

        // A 4 MB file with its calibration somewhere else isn't one RayTuned knows.
        var other = new byte[0x400000];
        NewCars.Rom("XE1L710e").CopyTo(other, 0);
        check(RomFile.From(other) is { Outside: null } o && ReferenceEquals(o.Rom, other), "whole file: a 4 MB file with the ROM in another place isn't cut");
        check(RomFile.From(new byte[0x400000]).Outside == null && RomFile.From(NewCars.Rom("LF9G002T")).Outside == null && RomFile.From(whole[..^1]).Outside == null, "whole file: nor is an empty one, a WRX's 2.5 MB, or one that's cut short");

        var dir = Path.Combine(Path.GetTempPath(), "raytuned-whole-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Opened, changed and saved: only the ROM's own part changes, and the checksum is right.
            var path = Path.Combine(dir, "whole.bin");
            File.WriteAllBytes(path, whole);
            var def = new ResolvedDefinition { RomId = new RomId { XmlId = "LHBHB10B" }, Scalings = new(), Tables = new(), MissingIncludes = new() };
            var doc = new TuneDocument(path, RomFile.Read(path), def);
            check(doc.CanEdit && doc.Status is { Kind: RomKind.Unverified, CalId: "LHBHB10B00G" } && doc.Work.Length == RomLayout.Rh850.Size && doc.Copy().File == doc.File, "whole file: opens ready to edit");
            check(doc.IsUnlistedOriginal(RomFile.Read(path).Rom), "whole file: the original is protected from being saved over, like any ROM that isn't on the factory list");
            var tune = RomCheck.BuildUnsigned(doc.Stock, RomLayout.Rh850, new List<(int Address, byte[] Bytes)> { (0x45000, new byte[] { 1, 2, 3, 4 }) });
            var saved = doc.ToFile(tune);
            check(saved.Length == whole.Length && saved.AsSpan(0, front.Length).SequenceEqual(front) && RomLayout.Rh850.Checksum.IsValid(saved[front.Length..]), "whole file: saves at 4 MB, with the front as it was and the checksum right");
            check(Enumerable.Range(0, whole.Length).Where(i => saved[i] != whole[i]).All(i => i is >= 0x55000 and < 0x55004 or 0x3FFF7E or 0x3FFF7F), "whole file: nothing but the change and the checksum is different");
            check(new TuneDocument(path, rom, def).ToFile(tune).AsSpan().SequenceEqual(tune), "whole file: a ROM opened at 4,032 KB is saved at 4,032 KB");

            // The history keeps the front too, once for however many tunes have the same one.
            var h = new TuneHistory(Path.Combine(dir, "history"));
            var a = h.Add(HistoryKind.Saved, tune, path, like: f)!;
            var b = h.Add(HistoryKind.Saved, rom, path, like: f)!;
            var c = h.Add(HistoryKind.Saved, rom, path)!;
            var again = new TuneHistory(h.Folder);
            var back = again.Cars().Single().Entries.Single(e => e.Id == a.Id);
            int Copies() => Directory.GetFiles(h.Folder, "*.gz").Length;
            check(Copies() == 3 && a.Size == RomLayout.Rh850.Size && again.FileOf(back)!.ToBytes().AsSpan().SequenceEqual(saved) && again.Rom(back)!.AsSpan().SequenceEqual(tune), "whole file: comes back whole from the history after a restart");
            check(c.Id != b.Id && again.FileOf(again.Cars().Single().Entries.Single(e => e.Id == c.Id)) is { Outside: null }, "whole file: the same ROM saved at both sizes is two entries");
            again.Remove(back);
            check(Copies() == 2 && again.FileOf(again.Cars().Single().Entries.Single(e => e.Id == b.Id))!.Outside != null, "whole file: taking one off the history leaves the front for the other");
            var left = again.Cars().Single().Entries.Single(e => e.Id == b.Id);
            File.WriteAllBytes(Path.Combine(h.Folder, left.Front + ".gz"), new byte[] { 1, 2, 3 });
            check(again.FileOf(left) == null, "whole file: with a damaged front it's refused, not opened as a smaller file");
            again.Remove(left);
            check(Copies() == 1, "whole file: the front goes with the last tune that has it");
            // One the version before this one kept, which didn't write down how long the file was.
            var old = h.Add(HistoryKind.Saved, tune, path, like: f)!;
            old.FileSize = null;
            check(h.FileOf(old)!.ToBytes().AsSpan().SequenceEqual(saved), "whole file: one the history kept before it had the size comes back whole");
            // A shorter file has nothing besides the ROM, only a size of its own.
            var brz = RomFile.From(Cut(NewCars.Rom("ZF2P100X00G"), 0x3DFF00, 0x4000));
            var kept = h.Add(HistoryKind.Saved, brz.Rom, path, like: brz)!;
            var full = h.Add(HistoryKind.Saved, brz.Rom, path)!;
            check(kept.Id != full.Id && new TuneHistory(h.Folder).FileOf(kept)!.ToBytes().AsSpan().SequenceEqual(brz.ToBytes()) && h.FileOf(full)!.ToBytes().Length == RomLayout.Mpc5746.Size, "file sizes: the history gives a BRZ's file back at the size it had");
            var beside = new TuneDocument(path, brz, def);
            check(beside.CanEdit && beside.ToFile(beside.Work).Length == 0x3DFF00 && beside.Copy().ToFile(beside.Work).Length == 0x3DFF00, "file sizes: a BRZ's file opens ready to edit, and is saved at the size it had");
        }
        finally { Directory.Delete(dir, true); }
        check(WritePreflight.PrepareImage(whole) == null && WritePreflight.PrepareImage(rom) == null, "whole file: neither size is ever made ready to write");
    }
}
