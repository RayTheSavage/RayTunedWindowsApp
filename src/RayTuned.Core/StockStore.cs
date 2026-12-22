namespace RayTuned.Core;

/// <summary>
/// This PC's copies of factory ROMs (by default in the RayTuned data folder, "stock"). RayTuned keeps a copy of every
/// ROM on its factory list that it opens or reads, so a tune of one — which carries no marking of its own — can still
/// be compared against its real stock: changed-table marks, "Back to stock" and rebuilding the factory file. Only files
/// whose fingerprint is on the factory list are kept or used.
/// </summary>
public sealed class StockStore
{
    public string Folder { get; }

    public StockStore(string folder) { Folder = folder; }

    /// <summary>The store in RayTuned's data folder.</summary>
    public static StockStore Default => new(AppPaths.StockRoms);

    /// <summary>Keeps a copy if [rom] is a factory ROM on the list (once per ROM). True if it is one.</summary>
    public bool Remember(byte[] rom)
    {
        var known = StockList.Find(Bytes.Sha256(rom));
        if (known == null) return false;
        try
        {
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, $"{Safe(known.RomId)}_{known.Sha256[..12]}.bin");
            if (!File.Exists(path)) File.WriteAllBytes(path, rom);
        }
        catch { /* a copy is a convenience; never let it break opening a ROM */ }
        return true;
    }

    /// <summary>Remembers the file at [path] if it's a factory ROM; ignores anything unreadable or the wrong size.</summary>
    public bool RememberFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is < 0x100000 or > 0x400000) return false;
            return Remember(File.ReadAllBytes(path));
        }
        catch { return false; }
    }

    /// <summary>Kept factory ROMs with this cal ID and size — each re-checked against the factory list on read.</summary>
    public IEnumerable<(StockRom Info, byte[] Rom)> Candidates(string calId, int size)
    {
        if (!Directory.Exists(Folder)) yield break;
        foreach (var f in Directory.EnumerateFiles(Folder, "*.bin"))
        {
            byte[] rom;
            try { if (new FileInfo(f).Length != size) continue; rom = File.ReadAllBytes(f); }
            catch { continue; }
            var known = StockList.Find(Bytes.Sha256(rom));
            if (known == null) continue;
            var layout = RomLayout.For(rom);
            if (layout == null || !string.Equals(layout.CalId(rom), calId, StringComparison.Ordinal)) continue;
            yield return (known, rom);
        }
    }

    private static string Safe(string s) => string.Concat(s.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
}
