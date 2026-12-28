using RayTuned.Core;

/// <summary>Whole 4 MB files of the 2022+ cars: what's ahead of the ROM comes off when one opens and goes back when it's saved. The ROMs are made up.</summary>
static class WholeFileChecks
{
    public static void Run(Action<bool, string> check)
    {
        var rom = NewCars.Rom("LHBHB10B00G");   // real ones have 11 characters
        var front = new byte[RomFile.FrontSize];
        new Random(5).NextBytes(front);
        var whole = front.Concat(rom).ToArray();

        var f = RomFile.From(whole);
        check(whole.Length == 0x400000 && f.Rom.AsSpan().SequenceEqual(rom) && f.Front!.AsSpan().SequenceEqual(front) && RomLayout.For(f.Rom) == RomLayout.Rh850, "whole file: a 4 MB file of a 2022+ WRX is the ROM with 64 KB ahead of it");
        check(f.ToBytes().AsSpan().SequenceEqual(whole), "whole file: and goes back together byte for byte");
        check(RomFile.From(rom) is { Front: null } plain && ReferenceEquals(plain.Rom, rom) && ReferenceEquals(plain.ToBytes(), rom), "whole file: a 4,032 KB file is left as it is");

        // 4 MB is the size of other cars' whole files as well.
        var other = new byte[0x400000];
        NewCars.Rom("XE1L710e").CopyTo(other, 0);
        check(RomFile.From(other) is { Front: null } o && ReferenceEquals(o.Rom, other), "whole file: a 4 MB file of another kind of car isn't cut");
        check(RomFile.From(new byte[0x400000]).Front == null && RomFile.From(NewCars.Rom("LF9G002T")).Front == null && RomFile.From(whole[..^1]).Front == null, "whole file: nor is an empty one, a WRX's 2.5 MB, or one that's cut short");

        var dir = Path.Combine(Path.GetTempPath(), "raytuned-whole-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Opened, changed and saved: only the ROM's own part changes, and the checksum is right.
            var path = Path.Combine(dir, "whole.bin");
            File.WriteAllBytes(path, whole);
            var def = new ResolvedDefinition { RomId = new RomId { XmlId = "LHBHB10B" }, Scalings = new(), Tables = new(), MissingIncludes = new() };
            var doc = new TuneDocument(path, RomFile.Read(path), def);
            check(doc.CanEdit && doc.Status is { Kind: RomKind.Unverified, CalId: "LHBHB10B00G" } && doc.Work.Length == RomLayout.Rh850.Size && doc.Copy().Front == doc.Front, "whole file: opens ready to edit");
            check(doc.IsUnlistedOriginal(RomFile.Read(path).Rom), "whole file: the original is protected from being saved over, like any ROM that isn't on the factory list");
            var tune = RomCheck.BuildUnsigned(doc.Stock, RomLayout.Rh850, new List<(int Address, byte[] Bytes)> { (0x45000, new byte[] { 1, 2, 3, 4 }) });
            var saved = doc.ToFile(tune);
            check(saved.Length == whole.Length && saved.AsSpan(0, front.Length).SequenceEqual(front) && RomLayout.Rh850.Checksum.IsValid(saved[front.Length..]), "whole file: saves at 4 MB, with the front as it was and the checksum right");
            check(Enumerable.Range(0, whole.Length).Where(i => saved[i] != whole[i]).All(i => i is >= 0x55000 and < 0x55004 or 0x3FFF7E or 0x3FFF7F), "whole file: nothing but the change and the checksum is different");
            check(new TuneDocument(path, rom, def).ToFile(tune).AsSpan().SequenceEqual(tune), "whole file: a ROM opened at 4,032 KB is saved at 4,032 KB");

            // The history keeps the front too, once for however many tunes have the same one.
            var h = new TuneHistory(Path.Combine(dir, "history"));
            var a = h.Add(HistoryKind.Saved, tune, path, front: front)!;
            var b = h.Add(HistoryKind.Saved, rom, path, front: front)!;
            var c = h.Add(HistoryKind.Saved, rom, path)!;
            var again = new TuneHistory(h.Folder);
            var back = again.Cars().Single().Entries.Single(e => e.Id == a.Id);
            int Copies() => Directory.GetFiles(h.Folder, "*.gz").Length;
            check(Copies() == 3 && a.Size == RomLayout.Rh850.Size && again.FileOf(back)!.ToBytes().AsSpan().SequenceEqual(saved) && again.Rom(back)!.AsSpan().SequenceEqual(tune), "whole file: comes back whole from the history after a restart");
            check(c.Id != b.Id && again.FileOf(again.Cars().Single().Entries.Single(e => e.Id == c.Id)) is { Front: null }, "whole file: the same ROM saved at both sizes is two entries");
            again.Remove(back);
            check(Copies() == 2 && again.FileOf(again.Cars().Single().Entries.Single(e => e.Id == b.Id))!.Front != null, "whole file: taking one off the history leaves the front for the other");
            var left = again.Cars().Single().Entries.Single(e => e.Id == b.Id);
            File.WriteAllBytes(Path.Combine(h.Folder, left.Front + ".gz"), new byte[] { 1, 2, 3 });
            check(again.FileOf(left) == null, "whole file: with a damaged front it's refused, not opened as a smaller file");
            again.Remove(left);
            check(Copies() == 1, "whole file: the front goes with the last tune that has it");
        }
        finally { Directory.Delete(dir, true); }
        check(WritePreflight.PrepareImage(whole) == null && WritePreflight.PrepareImage(rom) == null, "whole file: neither size is ever made ready to write");
    }
}
