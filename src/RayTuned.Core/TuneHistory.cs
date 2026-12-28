using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RayTuned.Core;

public enum HistoryKind
{
    /// <summary>The ROM as it was read from the car.</summary>
    Read,
    /// <summary>A tune saved to a file.</summary>
    Saved,
    /// <summary>A ROM written to the car.</summary>
    Written,
    /// <summary>A write that stopped after the erase had begun.</summary>
    Failed,
}

/// <summary>One table that changed, in real units. <see cref="Text"/> stands in for the numbers on a switch.</summary>
public sealed record HistoryChange(string Table, int Cells, double Largest, string Units, string Text = "");

/// <summary>One moment in a car's history. The ROM itself is kept beside the list, under its hash.</summary>
public sealed class HistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime When { get; set; }
    public HistoryKind Kind { get; set; }
    /// <summary>The car, such as "2020 Subaru WRX", when one was connected.</summary>
    public string? Car { get; set; }
    /// <summary>The last six of the VIN. It tells two cars apart, and the whole number is never kept.</summary>
    public string? VinEnd { get; set; }
    public bool Simulated { get; set; }
    public string CalId { get; set; } = "";
    public string File { get; set; } = "";
    public string Sha { get; set; } = "";
    public int Size { get; set; }
    /// <summary>The hash of what the file had besides the ROM, which is kept beside it. Null when it had nothing else. See <see cref="RomFile"/>.</summary>
    public string? Front { get; set; }
    /// <summary>How long the file was, if that isn't the size of the ROM.</summary>
    public int? FileSize { get; set; }
    public string Note { get; set; } = "";
    /// <summary>What changed since <see cref="Against"/>. Null until it has been worked out, or when there's nothing to compare with.</summary>
    public List<HistoryChange>? Changes { get; set; }
    public string? Against { get; set; }
}

/// <summary>A car in the history, or a calibration no car has been connected for yet.</summary>
public sealed record HistoryCar(string Key, string Name, IReadOnlyList<HistoryEntry> Entries);

/// <summary>
/// Every tune saved, read or written, with a copy of each ROM, so any of them can be opened again. It lives in RayTuned's
/// data folder and never leaves the PC.
/// </summary>
public sealed class TuneHistory
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() }, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
    private readonly List<HistoryEntry> _all = new();
    private readonly object _lock = new();

    public string Folder { get; }
    private string ListPath => Path.Combine(Folder, "history.json");

    /// <summary>Why the history couldn't be read or kept, or null.</summary>
    public string? Problem { get; private set; }

    public event Action? Changed;

    public TuneHistory(string folder)
    {
        Folder = folder;
        try
        {
            if (System.IO.File.Exists(ListPath)) _all = JsonSerializer.Deserialize<List<HistoryEntry>>(System.IO.File.ReadAllText(ListPath), Json) ?? new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Put aside rather than written over, so nothing in it is lost.
            Problem = "The history couldn't be read, so a new one was started. " + ex.Message;
            try { System.IO.File.Move(ListPath, Path.Combine(Folder, $"history-unreadable-{DateTime.Now:yyyyMMdd_HHmmss}.json")); } catch { }
        }
    }

    /// <summary>Adds an entry with its ROM. A save of exactly what was saved last isn't a new entry. Never throws: a full disk mustn't look like a failed write to the car.</summary>
    public HistoryEntry? Add(HistoryKind kind, byte[] rom, string file, string? car = null, string? vin = null, bool simulated = false, string note = "", DateTime? when = null, RomFile? like = null)
    {
        HistoryEntry e;
        try
        {
            var sha = Hash(rom);
            var around = like?.Outside;
            e = new HistoryEntry
            {
                When = when ?? DateTime.Now, Kind = kind, Car = car, VinEnd = LogMeta.EndOf(vin), Simulated = simulated,
                CalId = RomLayout.For(rom)?.CalId(rom)?.Trim() ?? "", File = file, Sha = sha, Size = rom.Length, Note = note.Trim(), Front = around == null ? null : Hash(around), FileSize = like == null || like.Size == rom.Length ? null : like.Size,
            };
            lock (_lock)
            {
                if (kind == HistoryKind.Saved && _all.LastOrDefault(x => x.Kind == HistoryKind.Saved && x.CalId == e.CalId) is { } last && last.Sha == sha && last.File == file && last.Front == e.Front && SizeOf(last) == SizeOf(e))
                {
                    if (e.Note.Length == 0) return last;
                    last.Note = last.Note.Length == 0 ? e.Note : last.Note + "\n" + e.Note;
                    Save();
                    e = last;
                }
                else
                {
                    Directory.CreateDirectory(Folder);
                    Keep(rom, sha);
                    if (around != null) Keep(around, e.Front!);
                    _all.Add(e);
                    Save();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = "The last tune wasn't added to the history. " + ex.Message; e = null!; }
        Changed?.Invoke();
        return e;
    }

    private void Keep(byte[] bytes, string sha)
    {
        var to = RomPath(sha);
        if (System.IO.File.Exists(to)) return;
        using (var f = System.IO.File.Create(to + ".new")) using (var z = new GZipStream(f, CompressionLevel.Fastest)) z.Write(bytes);
        System.IO.File.Move(to + ".new", to, true);
    }

    private static string Hash(byte[] rom) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(rom)).ToLowerInvariant();
    private string RomPath(string sha) => Path.Combine(Folder, sha + ".gz");

    /// <summary>The ROM of an entry, or null if its copy is gone or damaged.</summary>
    public byte[]? Rom(HistoryEntry e) => Kept(e.Sha, e.Size);

    /// <summary>The file of an entry, as it was. Null if any of it is gone or damaged.</summary>
    public RomFile? FileOf(HistoryEntry e) =>
        Rom(e) is not { } rom ? null : e.Front == null ? new(rom, SizeOf(e)) : Kept(e.Front, SizeOf(e) - e.Size) is { } around ? new(rom, SizeOf(e), around) : null;

    /// <summary>How long the entry's file was. One from before <see cref="HistoryEntry.FileSize"/> that has more than the ROM is a whole 4 MB file.</summary>
    private static int SizeOf(HistoryEntry e) => e.FileSize ?? (e.Front == null ? e.Size : 0x400000);

    private byte[]? Kept(string sha, int size)
    {
        try
        {
            using var z = new GZipStream(System.IO.File.OpenRead(RomPath(sha)), CompressionMode.Decompress);
            var m = new MemoryStream(size);
            z.CopyTo(m);
            var bytes = m.ToArray();
            return Hash(bytes) == sha ? bytes : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The hash a ROM is kept under.</summary>
    public static string HashOf(byte[] rom) => Hash(rom);

    /// <summary>When exactly this ROM was first saved, read or written, or null if it never was.</summary>
    public DateTime? FirstSeen(byte[] rom)
    {
        var sha = Hash(rom);
        lock (_lock) return _all.Where(e => e.Sha == sha && !e.Simulated).Select(e => (DateTime?)e.When).Min();
    }

    /// <summary>The entry whose id starts with this, if only one does.</summary>
    public HistoryEntry? Find(string id)
    {
        if (id.Length < 6) return null;
        lock (_lock) return _all.Where(e => e.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase)).Take(2).ToList() is { Count: 1 } one ? one[0] : null;
    }

    public void SetNote(HistoryEntry e, string note)
    {
        lock (_lock) { if (e.Note == note.Trim()) return; e.Note = note.Trim(); TrySave(); }
        Changed?.Invoke();
    }

    /// <summary>Takes an entry off the list, and its copy of the ROM if no other entry has the same one.</summary>
    public void Remove(HistoryEntry e)
    {
        lock (_lock)
        {
            if (!_all.Remove(e)) return;
            if (TrySave()) foreach (var sha in new[] { e.Sha, e.Front }.OfType<string>().Where(s => _all.All(x => x.Sha != s && x.Front != s)))
                try { System.IO.File.Delete(RomPath(sha)); } catch { /* in use: it stays, which does no harm */ }
        }
        Changed?.Invoke();
    }

    private bool TrySave()
    {
        try { Save(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = "The history couldn't be saved. " + ex.Message; return false; }
    }

    private void Save()
    {
        System.IO.File.WriteAllText(ListPath + ".new", JsonSerializer.Serialize(_all, Json));
        System.IO.File.Move(ListPath + ".new", ListPath, true);
        Problem = null;
    }

    // ------------------------------------------------------------ cars

    /// <summary>
    /// The history by car, the latest first. A tune saved with no car connected goes with the car that has that calibration,
    /// if only one does.
    /// </summary>
    public List<HistoryCar> Cars()
    {
        lock (_lock)
        {
            return _all.GroupBy(KeyOf).Select(g =>
            {
                var list = g.OrderByDescending(e => e.When).ToList();
                var known = list.FirstOrDefault(e => e.Car != null);
                string name = g.Key == "sim" ? "Simulator, not a car"
                    : known != null ? known.Car + (LogMeta.EndOf(known.VinEnd) is { } end ? $", VIN ending {end}" : known.CalId.Length > 0 ? $", {known.CalId}" : "")
                    : list[0].CalId.Length > 0 ? $"{list[0].CalId}, no car connected yet" : "Other files";
                return new HistoryCar(g.Key, name, list);
            }).OrderBy(c => c.Key == "sim").ThenByDescending(c => c.Entries[0].When).ToList();
        }
    }

    private string KeyOf(HistoryEntry e)
    {
        if (e.Simulated) return "sim";
        if (Own(e) is { } own) return own;
        if (e.CalId.Length == 0) return "other";
        var owners = _all.Where(x => !x.Simulated && x.CalId == e.CalId).Select(Own).Where(k => k != null).Distinct().Take(2).ToList();
        return owners.Count == 1 ? owners[0]! : "cal:" + e.CalId;

        static string? Own(HistoryEntry x) => LogMeta.EndOf(x.VinEnd) is { } end ? "vin:" + end : null;
    }

    /// <summary>
    /// What an entry is compared with: for a write, what was on the car before it; for a save, the save before it.
    /// Null for the first one, which is compared with the factory ROM if there is a copy.
    /// </summary>
    public HistoryEntry? Before(HistoryEntry e)
    {
        lock (_lock)
        {
            var key = KeyOf(e);
            bool OnCar(HistoryEntry x) => x.Kind is HistoryKind.Written or HistoryKind.Read;
            return _all.Where(x => x != e && x.When <= e.When && x.CalId == e.CalId && x.Size == e.Size && KeyOf(x) == key && (e.Kind == HistoryKind.Saved ? x.Kind == HistoryKind.Saved : OnCar(x)))
                .OrderByDescending(x => x.When).FirstOrDefault();
        }
    }

    /// <summary>
    /// Works out what changed in an entry and keeps the answer. Slow: call it off the UI thread.
    /// <paramref name="define"/> gives the definition for a ROM, or null if there is none.
    /// </summary>
    public void WorkOut(HistoryEntry e, Func<byte[], ResolvedDefinition?> define, StockStore stock)
    {
        if (e.Changes != null || Rom(e) is not { } rom || define(rom) is not { } def) return;
        var now = new TuneDocument(e.File, rom, def, stock);
        var before = Before(e);
        byte[]? old = before == null ? now.FactoryRom : Rom(before);
        if (old == null || old.Length != rom.Length) return;
        var changes = old.AsSpan().SequenceEqual(rom) ? new List<HistoryChange>()
            : RomCompare.Differences(now, new TuneDocument("", old, def, stock)).Select(d => new HistoryChange(d.Name, d.CellsDifferent, double.IsFinite(d.Largest) ? d.Largest : 0, d.Units, d.IsSwitch ? d.Note.Replace(" here, ", ", was ").Replace(" there", "") : "")).ToList();
        string against = before == null ? "the factory ROM"
            : before.Kind switch { HistoryKind.Saved => "the save before it", HistoryKind.Read => "the ROM read from the car", _ => "what was on the car before" } + $", {before.When:d MMM yyyy, HH:mm}";
        lock (_lock) { (e.Changes, e.Against) = (changes, against); TrySave(); }
    }
}
