namespace RayTuned.Core;

/// <summary>One change to the ROM bytes, kept so it can be undone.</summary>
public sealed record Edit(string Description, string Table, List<(int Address, byte[] Old, byte[] New)> Writes);

/// <summary>
/// An open tune: the file as loaded, its definition, what RayTuned found when checking it, the working copy
/// being edited, and undo/redo. All editing goes through here so the safety rules are applied in one place.
/// </summary>
public sealed class TuneDocument
{
    /// <summary>Where the tune lives. Moves to the new file after a Save As.</summary>
    public string FilePath { get; set; }
    public byte[] Original { get; }
    /// <summary>The factory ROM this tune is built on (the file itself for a stock ROM).</summary>
    public byte[] Stock { get; }
    public byte[] Work { get; }
    public RomStatus Status { get; }
    public ResolvedDefinition Definition { get; }

    private readonly Stack<Edit> _undo = new(), _redo = new();
    private readonly Dictionary<string, RomTable?> _tables = new();
    public event Action? Changed;

    /// <param name="stockCopies">This PC's factory ROM copies: a tune of one of them is compared against it.</param>
    public TuneDocument(string filePath, byte[] rom, ResolvedDefinition definition, StockStore? stockCopies = null)
    {
        FilePath = filePath;
        Original = rom;
        Definition = definition;
        Status = RomCheck.Classify(rom, stockCopies);
        Stock = Status.Kind switch
        {
            RomKind.RayTune when Status.CanRestoreStock && Status.Restored != null => Status.Restored,
            RomKind.Tuned when Status.StockBytes != null => Status.StockBytes,
            _ => rom,
        };
        Work = (byte[])rom.Clone();
        Saved = SavedFile = rom;
    }

    private TuneDocument(TuneDocument from)
    {
        (FilePath, Original, Stock, Status, Definition, Saved, SavedFile) = (from.FilePath, from.Original, from.Stock, from.Status, from.Definition, from.Saved, from.SavedFile);
        Work = (byte[])from.Work.Clone();
    }

    /// <summary>A separate copy with the edits so far, to try changes on. Nothing done to it reaches this one.</summary>
    public TuneDocument Copy() => new(this);

    /// <summary>The ROM as it was opened or last saved: what the edits in hand are measured from.</summary>
    public byte[] Saved { get; private set; }
    /// <summary>The bytes of the file it was opened from or last saved to. The same as <see cref="Saved"/>, but for the checksums a save puts right.</summary>
    public byte[] SavedFile { get; private set; }
    /// <summary>True if the ROM differs from <see cref="Saved"/>, however it got there.</summary>
    public bool HasDifferences => !Work.AsSpan().SequenceEqual(Saved);

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoText => _undo.TryPeek(out var e) ? e.Description : null;
    public string? RedoText => _redo.TryPeek(out var e) ? e.Description : null;
    private Edit? _savedAt;
    /// <summary>True if the edits now in place aren't the ones last saved.</summary>
    public bool HasUnsavedEdits => !ReferenceEquals(_undo.Count > 0 ? _undo.Peek() : null, _savedAt);

    /// <param name="file">What was written to the file, if it was.</param>
    public void MarkSaved(byte[]? file = null) { _savedAt = _undo.Count > 0 ? _undo.Peek() : null; Saved = (byte[])Work.Clone(); SavedFile = file ?? Saved; }

    /// <summary>
    /// Whether this ROM can be edited. A ROM only opens here with a definition that matches its cal ID, so the tables
    /// are where the definition says: any ROM with valid factory checksums is editable — factory, a tune of a factory
    /// ROM, or one not on the list. Not: damaged checksums (another tool's own scheme), partial reads, a RayTune changed
    /// by another tool, or a tuner-ROM definition used on a factory-layout ROM.
    /// </summary>
    public bool CanEdit
    {
        get
        {
            var k = Status.Kind;
            if (Definition.IsForTunerRom && k is RomKind.Stock or RomKind.RayTune or RomKind.Tuned) return false;
            return k is RomKind.Stock or RomKind.Tuned or RomKind.Unverified || (k == RomKind.RayTune && Status.CanRestoreStock);
        }
    }

    /// <summary>The factory ROM to save for "Save factory ROM": rebuilt from a RayTune, or this PC's copy for a tune.</summary>
    public byte[]? FactoryRom => Status.Kind switch
    {
        RomKind.RayTune when Status.CanRestoreStock => Status.Restored,
        RomKind.Tuned => Status.StockBytes,
        RomKind.Stock => Stock,
        _ => null,
    };

    /// <summary>True if <paramref name="file"/> is the untouched ROM this was opened from and it isn't on the factory list.
    /// There may be no other copy of it, so a save mustn't replace it without asking.</summary>
    public bool IsUnlistedOriginal(ReadOnlySpan<byte> file) => Status.Kind == RomKind.Unverified && file.SequenceEqual(Stock);

    /// <summary>The factory ROM's cal ID for <see cref="FactoryRom"/>.</summary>
    public string? FactoryRomId => Status.Block?.BaseRomId ?? Status.Stock?.RomId;

    /// <summary>The table, or null if it can't be opened (the reason is in TableError).</summary>
    public RomTable? Table(string name)
    {
        if (_tables.TryGetValue(name, out var t)) return t;
        try { t = RomTable.Open(Definition, name); }
        catch (Exception e) { t = null; _errors[name] = e.Message; }
        return _tables[name] = t;
    }

    private readonly Dictionary<string, string> _errors = new();
    public string? TableError(string name) => _errors.TryGetValue(name, out var e) ? e : null;

    private readonly Dictionary<string, SwitchTable?> _switches = new();

    /// <summary>The switch, or null if it isn't one or can't be opened (the reason is in TableError).</summary>
    public SwitchTable? Switch(string name)
    {
        if (_switches.TryGetValue(name, out var s)) return s;
        try { s = SwitchTable.Open(Definition, name); }
        catch (Exception e) { s = null; _errors[name] = e.Message; }
        return _switches[name] = s;
    }

    public bool IsSwitch(TableDef t) => SwitchTable.IsSwitch(Definition, t);

    public bool IsChanged(SwitchTable s) => s.IsBitwise
        ? (Work[s.Address] & s.Mask) != (Stock[s.Address] & s.Mask)
        : !Work.AsSpan(s.Address, s.Length).SequenceEqual(Stock.AsSpan(s.Address, s.Length));

    /// <summary>True if the table or switch with this name differs from stock (false if it can't be opened).</summary>
    public bool IsChanged(string name)
    {
        var def = Definition.Tables.FirstOrDefault(t => t.Name == name);
        if (def == null) return false;
        if (IsSwitch(def)) return Switch(name) is { } s && IsChanged(s);
        return Table(name) is { } t && IsChanged(t);
    }

    public void SetSwitch(SwitchTable s, int option)
    {
        if (!CanEdit) throw new InvalidOperationException("This ROM is view-only.");
        var nb = s.NewBytes(Work, option);
        if (RomLayoutGuard(s.Address, nb.Length)) throw new InvalidOperationException($"{s.Name} is in a protected part of the ROM.");
        var old = Work[s.Address..(s.Address + nb.Length)];
        if (old.SequenceEqual(nb)) return;
        Apply(new Edit($"{s.Name}: {s.Options[option].Name}", s.Name, new() { (s.Address, old, nb) }));
    }

    public double[] Values(RomTable t) => t.Codec.Read(Work);
    public double[] StockValues(RomTable t) => t.Codec.Read(Stock);

    /// <summary>True if any byte of the table differs from the factory ROM.</summary>
    public bool IsChanged(RomTable t)
    {
        var c = t.Codec;
        for (int i = c.Address; i < c.Address + c.Size; i++) if (Work[i] != Stock[i]) return true;
        return false;
    }

    public bool IsCellChanged(RomTable t, int index)
    {
        int a = t.Codec.CellAddress(index);
        for (int i = a; i < a + t.Codec.BytesPer; i++) if (Work[i] != Stock[i]) return true;
        return false;
    }

    /// <summary>Writes new values (all or nothing). Throws with a plain reason if any value can't be stored.</summary>
    public void SetValues(RomTable t, IReadOnlyList<(int Index, double Value)> values, string description) => SetValues(new[] { (t, values) }, description);

    /// <summary>The same for several tables at once, as one edit, so one undo takes all of it back.</summary>
    public void SetValues(IReadOnlyList<(RomTable Table, IReadOnlyList<(int Index, double Value)> Values)> tables, string description)
    {
        if (!CanEdit) throw new InvalidOperationException("This ROM is view-only.");
        var writes = new List<(int, byte[], byte[])>();
        foreach (var (t, values) in tables)
        {
            var c = t.Codec;
            foreach (var (i, v) in values)
            {
                byte[] nb;
                try { nb = c.Encode(v); }
                catch (ArgumentException e) { throw new ArgumentException($"Row {i / t.Cols + 1}, column {i % t.Cols + 1}: {e.Message}"); }
                int a = c.CellAddress(i);
                if (RomLayoutGuard(a, nb.Length)) throw new InvalidOperationException($"{t.Name} is in a protected part of the ROM.");
                var old = Work[a..(a + nb.Length)];
                if (!old.SequenceEqual(nb)) writes.Add((a, old, nb));
            }
        }
        if (writes.Count == 0) return;
        Apply(new Edit(description, string.Join("; ", tables.Select(t => t.Table.Name)), writes));
    }

    private bool RomLayoutGuard(int address, int length) => Status.Layout?.TouchesProtected(address, length) ?? true;

    private void Apply(Edit e)
    {
        foreach (var (a, _, nb) in e.Writes) nb.CopyTo(Work, a);
        _undo.Push(e);
        _redo.Clear();
        Changed?.Invoke();
    }

    public Edit? Undo()
    {
        if (!_undo.TryPop(out var e)) return null;
        foreach (var (a, old, _) in e.Writes) old.CopyTo(Work, a);
        _redo.Push(e);
        Changed?.Invoke();
        return e;
    }

    public Edit? Redo()
    {
        if (!_redo.TryPop(out var e)) return null;
        foreach (var (a, _, nb) in e.Writes) nb.CopyTo(Work, a);
        _undo.Push(e);
        Changed?.Invoke();
        return e;
    }

    /// <summary>Puts a whole table back to its factory values.</summary>
    public void RevertTable(RomTable t)
    {
        var stock = StockValues(t);
        SetValues(t, stock.Select((v, i) => (i, v)).ToList(), $"Put {t.Name} back to stock");
    }

    /// <summary>Changes from the factory ROM, ignoring an old signature and the checksum bytes.</summary>
    public List<(int Address, byte[] Bytes)> ChangesFromStock()
    {
        var layout = Status.Layout ?? throw new InvalidOperationException("Unknown ROM layout.");
        var candidate = (byte[])Work.Clone();
        if (Status.Located is { } old) Array.Copy(Stock, old.Offset, candidate, old.Offset, old.Length);
        var area = layout.Checksum.Area(Stock);
        Array.Copy(Stock, area.Start, candidate, area.Start, area.End - area.Start + 1);
        return RomCheck.Diff(Stock, candidate, Array.Empty<(int, int)>());
    }

    /// <summary>Names of the tables that differ from stock.</summary>
    public List<string> ChangedTables() =>
        Definition.Tables.Select(t => t.Name).Distinct().Where(IsChanged).ToList();

    /// <summary>The finished tune file: the base ROM with the edits applied and checksums fixed, carrying no
    /// RayTuned marking of any kind. Throws if it can't be built.</summary>
    public byte[] BuildTune()
    {
        if (!CanEdit) throw new InvalidOperationException("This ROM is view-only, so it can't be saved as a tune.");
        var layout = Status.Layout!;
        var changes = ChangesFromStock();
        if (changes.Count == 0) throw new InvalidOperationException("Nothing has changed from the factory ROM yet.");
        var tuned = RomCheck.BuildUnsigned(Stock, layout, changes);
        if (!layout.Checksum.IsValid(tuned))
            throw new InvalidOperationException("The finished tune's checksums didn't come out right, so it wasn't saved. Nothing was written.");
        return tuned;
    }
}
