using System.Reflection;

namespace RayTuned.Core;

/// <summary>A known factory ROM: its SHA-256 fingerprint and what car it's from.</summary>
public sealed record StockRom(string RomId, string Sha256, string Trust, string Description);

/// <summary>The fingerprints of factory ROMs RayTuned knows (Data/stock_roms.csv).</summary>
public static class StockList
{
    public static readonly IReadOnlyDictionary<string, StockRom> BySha = Load();

    private static Dictionary<string, StockRom> Load()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("stock_roms.csv")
                      ?? throw new InvalidOperationException("stock_roms.csv is missing from the build");
        using var r = new StreamReader(s);
        var d = new Dictionary<string, StockRom>(StringComparer.OrdinalIgnoreCase);
        while (r.ReadLine() is string line)
        {
            var p = line.Split(',');
            if (p.Length < 3) continue;
            d[p[1].Trim()] = new StockRom(p[0].Trim(), p[1].Trim().ToLowerInvariant(), p[2].Trim(), string.Join(",", p.Skip(3)).Trim());
        }
        return d;
    }

    public static StockRom? Find(byte[] sha) => BySha.TryGetValue(Bytes.Hex(sha), out var s) ? s : null;
}

public enum RomKind
{
    /// <summary>On the factory list: safe to edit.</summary>
    Stock,
    /// <summary>Made by RayTuned and untouched since.</summary>
    RayTune,
    /// <summary>An edited copy of a factory ROM that this PC has a copy of: same cal ID, and every difference is in
    /// the editable calibration area. The link is made here, from the stock copy — nothing in the file marks it.</summary>
    Tuned,
    /// <summary>Made by RayTuned, then changed by something else.</summary>
    Modified,
    /// <summary>Right size and good factory checksums, but not a ROM RayTuned knows (and no factory copy of its
    /// cal ID on this PC). Editable with a matching definition; "stock" then means the file as opened.</summary>
    Unverified,
    /// <summary>Bad factory checksums or a damaged signature.</summary>
    Damaged,
    /// <summary>The first 2 MB of a 2019+ WRX ECU (they hold 2.5 MB).</summary>
    Partial,
    Unsupported,
}

/// <summary>What RayTuned found when it checked a ROM.</summary>
public sealed record RomStatus
{
    public required RomKind Kind { get; init; }
    public RomLayout? Layout { get; init; }
    public string? Reason { get; init; }
    public StockRom? Stock { get; init; }
    public RayTuneBlock? Block { get; init; }
    public RayTuneBlock.Located? Located { get; init; }
    /// <summary>For a <see cref="RomKind.Tuned"/> ROM: the factory ROM it was edited from (this PC's copy).</summary>
    public byte[]? StockBytes { get; init; }
    /// <summary>For a RayTune: the factory ROM rebuilt from the signature.</summary>
    public byte[]? Restored { get; init; }
    public bool CanRestoreStock { get; init; }
    public bool BaseVerified { get; init; }
    public string? CalId { get; init; }
}

/// <summary>Checks ROMs and builds signed RayTunes. Port of the app's RomCheck.kt / the web editor's rom-core.js.</summary>
public static class RomCheck
{
    public static RomStatus Classify(byte[] rom, StockStore? stockCopies = null)
    {
        var layout = RomLayout.For(rom);
        if (layout == null)
            return new RomStatus { Kind = RomKind.Unsupported, Reason = $"This file is {rom.Length:N0} bytes, which isn't the size of any Subaru ROM RayTuned knows. It opens full ROMs of {string.Join(", ", RomLayout.All.Select(l => l.SizeText).Distinct().OrderBy(s => double.Parse(s[..^3], System.Globalization.CultureInfo.InvariantCulture)))}." };
        // 2019+ WRX ECUs hold 2.5 MB; a 2 MB file of one is a partial read (header word 0x0506).
        if (layout == RomLayout.Wrx2Mb && rom[0x6C] == 0x05 && rom[0x6D] == 0x06)
            return new RomStatus { Kind = RomKind.Partial, Layout = layout, Reason = "This is the first 2 MB of a 2019+ WRX ECU (they hold 2.5 MB), so its checksums can't be checked and it can't be written. You can look at the tables." };

        var cs = layout.Checksum;
        var calId = layout.CalId(rom);
        // A file cut short, or a bigger ECU read as a smaller one: the calibration belongs on an ECU that holds more.
        if (Partly(rom, calId) is { } whole)
            return new RomStatus { Kind = RomKind.Partial, Layout = layout, CalId = calId, Reason = $"This is only the first {layout.SizeText} of a {whole.SizeText} ROM, so its checksums can't be checked and it can't be written. You can look at the tables." };
        if (!cs.IsValid(rom))
            return new RomStatus { Kind = RomKind.Damaged, Layout = layout, CalId = calId, Reason = "The checksums don't add up the factory way. Either the file is corrupt, or another tuning tool (ECUtek, for example) changed it and uses its own checksums." };

        var located = RayTuneBlock.Find(rom);
        if (located != null)
        {
            if (located.Block == null)
                return new RomStatus { Kind = RomKind.Damaged, Layout = layout, CalId = calId, Reason = located.Error };
            var block = located.Block;
            var intact = Bytes.Sha256(rom, new[] { located.Range, cs.Area(rom) }).SequenceEqual(block.TunedSha256);
            if (!intact)
                return new RomStatus { Kind = RomKind.Modified, Layout = layout, CalId = calId, Block = block, Located = located, Reason = "This RayTune was changed by another tool after RayTuned saved it." };
            var restored = RestoreFrom(rom, located, layout);
            var canRestore = Bytes.Sha256(restored).SequenceEqual(block.BaseSha256);
            var stock = StockList.Find(block.BaseSha256);
            return new RomStatus
            {
                Kind = RomKind.RayTune, Layout = layout, CalId = calId, Block = block, Located = located,
                Restored = restored, CanRestoreStock = canRestore, BaseVerified = stock != null, Stock = stock,
            };
        }

        var sha = Bytes.Sha256(rom);
        var known = StockList.Find(sha);
        if (known != null) return new RomStatus { Kind = RomKind.Stock, Layout = layout, CalId = calId, Stock = known };

        // Not a factory ROM itself. If this PC has the factory ROM with the same cal ID, and every difference from it
        // is a calibration edit (nothing in code, boot or other protected areas), it's a tune of that ROM.
        if (stockCopies != null && calId != null)
            foreach (var (info, stockRom) in stockCopies.Candidates(calId, rom.Length))
                if (RomLayout.For(stockRom) == layout && OnlyCalibrationEdits(stockRom, rom, layout))
                    return new RomStatus { Kind = RomKind.Tuned, Layout = layout, CalId = calId, Stock = info, StockBytes = stockRom };

        return new RomStatus { Kind = RomKind.Unverified, Layout = layout, CalId = calId };
    }

    private static RomLayout? Partly(byte[] rom, string? calId) =>
        CalFamily.For(calId)?.Layout is { } real && real.Size > rom.Length ? real : null;

    /// <summary>True if [edited] differs from [stock] somewhere, and only outside the protected areas (the
    /// checksum bytes, which every tune changes, aside).</summary>
    public static bool OnlyCalibrationEdits(byte[] stock, byte[] edited, RomLayout layout)
    {
        if (stock.Length != edited.Length) return false;
        var area = layout.Checksum.Area(stock);
        var runs = Diff(stock, edited, new[] { (area.Start, area.End) });
        return runs.Count > 0 && runs.All(r => !layout.TouchesProtected(r.Address, r.Bytes.Length));
    }

    /// <summary>The factory ROM, rebuilt by putting back the original bytes and erasing the signature.</summary>
    public static byte[] RestoreFrom(byte[] rom, RayTuneBlock.Located located, RomLayout layout)
    {
        var restored = (byte[])rom.Clone();
        foreach (var (a, orig) in located.Block!.Restore) orig.CopyTo(restored, a);
        Array.Fill(restored, (byte)0xFF, located.Offset, located.Length);
        layout.Checksum.Fix(restored);
        return restored;
    }

    /// <summary>Byte runs where [edited] differs from [baseRom], skipping the given inclusive ranges.</summary>
    public static List<(int Address, byte[] Bytes)> Diff(byte[] baseRom, byte[] edited, IEnumerable<(int Start, int End)> skip)
    {
        var sk = skip.ToArray();
        bool Skipped(int i) => sk.Any(r => i >= r.Start && i <= r.End);
        var changes = new List<(int, byte[])>();
        int i = 0;
        while (i < baseRom.Length)
        {
            if (baseRom[i] != edited[i] && !Skipped(i))
            {
                int j = i;
                while (j < baseRom.Length && baseRom[j] != edited[j] && !Skipped(j)) j++;
                changes.Add((i, edited[i..j]));
                i = j;
            }
            else i++;
        }
        return changes;
    }

    /// <summary>
    /// Builds a tune from a factory ROM plus changes: the stock bytes with the changes applied and the factory
    /// checksums corrected — nothing else. RayTuned writes no signature or identifier of any kind into the tune,
    /// so a finished tune (and the ROM flashed from it) is indistinguishable from any other edited ROM and carries
    /// no RayTuned marking. The same protected-area and checksum guards as before still apply.
    /// </summary>
    public static byte[] BuildUnsigned(byte[] stock, RomLayout layout, List<(int Address, byte[] Bytes)> changes)
    {
        if (!layout.Checksum.IsValid(stock)) throw new InvalidOperationException("The base ROM's checksums are wrong.");
        foreach (var (a, b) in changes)
            if (layout.TouchesProtected(a, b.Length)) throw new InvalidOperationException($"The change at {Bytes.Addr(a)} is in a protected area of the ROM.");

        var tuned = (byte[])stock.Clone();
        foreach (var (a, b) in changes) b.CopyTo(tuned, a);
        layout.Checksum.Fix(tuned);
        return tuned;
    }
}
