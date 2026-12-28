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
    /// <summary>What the file has ahead of the ROM, on a whole 4 MB file of a 2022+ car. It's never shown or changed. Null for every other file.</summary>
    public byte[]? Front { get; }
    /// <summary>The factory ROM this tune is built on (the file itself for a stock ROM).</summary>
    public byte[] Stock { get; }
    public byte[] Work { get; }
    public RomStatus Status { get; }
    /// <summary>The ROM's tables. With map switching or launch control on, the tables that come with it are in here too.</summary>
    public ResolvedDefinition Definition { get; private set; }

    private readonly Stack<Edit> _undo = new(), _redo = new();
    private readonly Dictionary<string, RomTable?> _tables = new();
    private readonly Dictionary<string, string> _errors = new();
    public event Action? Changed;

    /// <param name="stockCopies">This PC's factory ROM copies: a tune of one of them is compared against it.</param>
    public TuneDocument(string filePath, RomFile file, ResolvedDefinition definition, StockStore? stockCopies = null) : this(filePath, file.Rom, definition, stockCopies) => Front = file.Front;

    /// <param name="stockCopies">This PC's factory ROM copies: a tune of one of them is compared against it.</param>
    public TuneDocument(string filePath, byte[] rom, ResolvedDefinition definition, StockStore? stockCopies = null)
    {
        FilePath = filePath;
        Original = rom;
        (_plain, _gearTable) = GearTorque.AddTo(definition, rom);
        Definition = _plain;
        Status = RomCheck.Classify(rom, stockCopies);
        Stock = Status.Kind switch
        {
            RomKind.RayTune when Status.CanRestoreStock && Status.Restored != null => Status.Restored,
            RomKind.Tuned when Status.StockBytes != null => Status.StockBytes,
            _ => rom,
        };
        Work = (byte[])rom.Clone();
        Saved = SavedFile = rom;
        MapSwitching = RayTuned.Core.MapSwitching.For(rom);
        Launch = LaunchControl.For(rom);
        Rolling = RollingLaunch.For(rom);
        Light = DamLight.For(rom);
        Pops = PopsAndBangs.For(rom);
        if (AddedCode.In(rom) is (var broken, FeatureState.Damaged)) _damaged = broken;
        CheckAdded();
    }

    private TuneDocument(TuneDocument from)
    {
        Front = from.Front;
        (FilePath, Original, Stock, Status, Definition, Saved, SavedFile) = (from.FilePath, from.Original, from.Stock, from.Status, from.Definition, from.Saved, from.SavedFile);
        (_gearTable, _plain, _with, _stockWith, MapSwitching, Launch, Rolling, _damaged, Added, _tablesOf) = (from._gearTable, from._plain, new(from._with), new(from._stockWith), from.MapSwitching, from.Launch, from.Rolling, from._damaged, from.Added, from._tablesOf);
        (Light, Pops) = (from.Light, from.Pops);
        Work = (byte[])from.Work.Clone();
    }

    /// <summary>A separate copy with the edits so far, to try changes on. Nothing done to it reaches this one.</summary>
    public TuneDocument Copy() => new(this);

    private readonly string? _gearTable;
    /// <summary>The most torque in each gear, which is how boost by gear is set, or null if this car hasn't got it. See <see cref="GearTorque"/>.</summary>
    public RomTable? GearLimits => _gearTable is { } n ? Table(n) : null;

    // ------------------------------------------------------------ map switching, launch control, rolling launch and the DAM warning light

    private readonly ResolvedDefinition _plain;
    // Map switching has other tables with flex fuel than without, so what goes with a feature depends on that too.
    private readonly Dictionary<(AddedCode, string), ResolvedDefinition> _with = new();
    private readonly Dictionary<(AddedCode, string), byte[]> _stockWith = new();
    private string _tablesOf = "";
    private readonly AddedCode? _damaged;

    /// <summary>Map switching for this calibration, or null if it hasn't been worked out for it.</summary>
    public MapSwitching? MapSwitching { get; }
    /// <summary>Launch control on its own for this calibration, or null if it hasn't been worked out for it.</summary>
    public LaunchControl? Launch { get; }
    /// <summary>Rolling launch for this calibration, with launch control in it, or null if it hasn't been worked out for it.</summary>
    public RollingLaunch? Rolling { get; }
    /// <summary>Which of them is on in the tune as it is now. They share the same places in the program, so it's one at most.</summary>
    public AddedCode? Added { get; private set; }
    public bool MapsOn => Added != null && Added == MapSwitching;
    public bool LaunchOn => Added != null && Added == Launch;
    public bool RollingOn => Added != null && Added == Rolling;
    /// <summary>One of them is in the ROM, but not all of it.</summary>
    public AddedCode? Damaged => _damaged?.Present(Work) == true ? _damaged : null;

    /// <summary>What <paramref name="code"/> is in the tune as it is now.</summary>
    public FeatureState StateOf(AddedCode? code) => code == null ? FeatureState.Off : code == Added ? FeatureState.On : code == Damaged ? FeatureState.Damaged : FeatureState.Off;

    /// <summary>Follows the bytes, so undo and redo bring the tables back and take them away again.</summary>
    private void CheckAdded()
    {
        var now = new AddedCode?[] { MapSwitching, Rolling, Launch }.FirstOrDefault(c => c != null && c != _damaged && c.Present(Work));
        string tables = now?.TablesIn(Work) ?? "";
        if (now == Added && tables == _tablesOf) return;
        (Added, _tablesOf) = (now, tables);
        if (now != null && !_with.ContainsKey((now, tables))) _with[(now, tables)] = now.Extend(_plain, Work);
        Definition = now == null ? _plain : _with[(now, tables)];
        // Forget what was said about the tables that just came or went.
        var known = _plain.Tables.Select(t => t.Name).ToHashSet();
        foreach (var n in _tables.Keys.Where(n => !known.Contains(n)).ToList()) _tables.Remove(n);
        foreach (var n in _errors.Keys.Where(n => !known.Contains(n)).ToList()) _errors.Remove(n);
    }

    /// <summary>What the tables are compared with to say what's changed: <see cref="Stock"/>, with the tables of what's been added as they come.</summary>
    public byte[] Reference
    {
        get
        {
            if (Added is not { } a) return SameRows(Stock);
            if (!_stockWith.TryGetValue((a, _tablesOf), out var r)) _stockWith[(a, _tablesOf)] = r = a.ToCompare(Stock, Work);
            return SameRows(r);
        }
    }

    /// <summary>Another ROM of this calibration, with the added tables as they come if the tune has them and the ROM doesn't, so every table has something to be compared with.</summary>
    public byte[] Comparable(byte[] rom) => ReferenceEquals(rom, Stock) ? Reference : Added == null || rom.Length != Work.Length ? SameRows(rom) : Added.ToCompare(rom, Work) is var with && Pops is { MovesSpeeds: true } p ? p.ToCompare(with, Work) : with;

    /// <summary>Pops and bangs moves rows or columns of the timing tables in some cars. This is the ROM with them where the tune has them, or the ROM itself if they're there already.</summary>
    private byte[] SameRows(byte[] rom)
    {
        if (Pops is not { MovesSpeeds: true } p) return rom;
        int speeds = p.SpeedsIn(Work);
        if (!_sameRows.TryGetValue(speeds, out var known) || !ReferenceEquals(known.Of, rom)) _sameRows[speeds] = known = (rom, p.ToCompare(rom, Work));
        return known.Rom;
    }
    // Asked for every cell of a table, so the last one is kept.
    private readonly Dictionary<int, (byte[] Of, byte[] Rom)> _sameRows = new();

    /// <summary>Why <paramref name="code"/> can't be turned on in this tune, or null if it can.</summary>
    public string? WhyNot(AddedCode code)
    {
        if (!CanEdit) return "This ROM is view-only.";
        if (Damaged is { } d) return d.NotWhole;
        if (code == Launch && MapsOn) return "Map switching has launch control of its own. To use launch control alone, turn map switching off first.";
        if (code == Launch && RollingOn) return "Rolling launch has launch control of its own. To use launch control alone, turn rolling launch off first.";
        if (code == Rolling && MapsOn) return "Map switching has rolling launch of its own. To use rolling launch without the maps, turn map switching off first.";
        return code.WhyNot(Added == code ? Work : Without());
    }

    /// <summary>The tune as it is now, with nothing added.</summary>
    private byte[] Without()
    {
        var rom = (byte[])Work.Clone();
        if (Added is { } a) AddedCode.Write(rom, a.TurnOff(rom));
        return rom;
    }

    /// <summary>The tune with <paramref name="code"/> in place of what was added before. The settings both of them have go along.</summary>
    /// <param name="phone">Whether a phone may set the launch rpm. Null leaves that as it was.</param>
    private byte[] With(AddedCode code, bool? phone = null)
    {
        if (WhyNot(code) is { } no) throw new InvalidOperationException(no);
        var rom = Without();
        AddedCode.Write(rom, code.TurnOn(rom, phone ?? (PhoneRpm && code.CanHavePhone)));
        if (Added is { } had) AddedCode.Write(rom, code.Carry(had, Work));
        return rom;
    }

    /// <summary>Turns map switching on or off. Launch control or rolling launch on its own gives way to it, and its settings go along. Throws with a plain reason if it can't be done.</summary>
    /// <param name="launchRpm">The launch rpm for every map.</param>
    /// <param name="rolling">Whether it comes with rolling launch. Null leaves that as it is.</param>
    /// <param name="phone">Whether a phone may set the launch rpm. Null leaves that as it is.</param>
    public void SetMapSwitching(bool on, double? launchRpm = null, bool? rolling = null, bool lastMap = false, bool? phone = null)
    {
        if (!CanEdit) throw new InvalidOperationException("This ROM is view-only.");
        if (MapSwitching is not { } m) throw new InvalidOperationException("Map switching hasn't been worked out for this ROM yet.");
        if (on == MapsOn) return;
        if (!on) { Become(Without(), "Turn off map switching", m); return; }
        if (m.Automatic && (launchRpm != null || rolling == true || phone == true)) throw new InvalidOperationException(m.NoLaunch);
        var rom = With(m, phone);
        if (launchRpm is { } r) { Launch?.Check(Work, new(r)); AddedCode.Write(rom, m.SetLaunch(r)); }
        if (rolling is { } roll && roll != m.RollingIn(rom)) AddedCode.Write(rom, m.SetRolling(roll));
        if (lastMap) AddedCode.Write(rom, m.SetLastMap(true));
        Become(rom, "Turn on map switching", m);
    }

    /// <summary>Whether flex fuel is on. It's part of map switching: the last map is the ethanol map.</summary>
    public bool FlexOn => MapsOn && MapSwitching!.FlexIn(Work);
    /// <summary>How flex fuel is set, or null if it's off.</summary>
    public FlexSettings? Flex => FlexOn ? MapSwitching!.FlexSettingsIn(Work) : null;
    /// <summary>How many maps the driver can pick from. The ethanol map isn't one of them.</summary>
    public int MapsToPick => MapsOn ? MapSwitching!.MapsToPick(Work) : 1;
    /// <summary>What a table of one map is called in this tune. Maps count from 1.</summary>
    public string NameIn(string table, int map) => MapSwitching?.NameIn(table, map, Work) ?? table;

    /// <summary>Why flex fuel can't be turned on in this tune, or null if it can.</summary>
    public string? WhyNoFlex() => MapSwitching is not { } m ? "Flex fuel hasn't been worked out for this ROM yet." : WhyNot(m) is { } no && !MapsOn ? no : !CanEdit ? "This ROM is view-only." : m.WhyNoFlex(Work);

    /// <summary>Turns flex fuel on, sets it, or turns it off with null. It turns map switching on too if that's needed. Throws with a plain reason if it can't be done.</summary>
    public void SetFlexFuel(FlexSettings? settings)
    {
        if (!CanEdit) throw new InvalidOperationException("This ROM is view-only.");
        if (settings == null) { if (FlexOn) Become(MapSwitching!.WithFlex(Work, null), "Turn off flex fuel", MapSwitching); return; }
        if (WhyNoFlex() is { } no) throw new InvalidOperationException(no);
        Become(MapSwitching!.WithFlex(MapsOn ? Work : With(MapSwitching), settings), FlexOn ? "Change flex fuel" : MapsOn ? "Turn on flex fuel" : "Turn on map switching and flex fuel", MapSwitching);
    }

    /// <summary>Whether a rolling launch works in this tune, on its own or as part of map switching. A time limit of 0 turns it off in both.</summary>
    public bool RollingWorks => Table(RollingLaunch.TimeTable) is { } t && Values(t)[0] > 0;

    /// <summary>Turns map switching's own rolling launch on or off.</summary>
    public void SetMapRolling(bool on)
    {
        if (!CanEdit || !MapsOn) throw new InvalidOperationException("Map switching isn't on in this tune.");
        if (on == MapSwitching!.RollingIn(Work)) return;
        var rom = (byte[])Work.Clone();
        AddedCode.Write(rom, MapSwitching.SetRolling(on));
        Become(rom, on ? "Turn on rolling launch" : "Turn off rolling launch", MapSwitching);
    }

    /// <summary>Whether the engine starts on the map used last, instead of always on map 1.</summary>
    public bool StartsOnLastMap => MapsOn && MapSwitching!.LastMapIn(Work);

    public void SetStartOnLastMap(bool on)
    {
        if (!CanEdit || !MapsOn) throw new InvalidOperationException("Map switching isn't on in this tune.");
        if (on == StartsOnLastMap) return;
        var rom = (byte[])Work.Clone();
        AddedCode.Write(rom, MapSwitching!.SetLastMap(on));
        Become(rom, on ? "Start on the last map" : "Always start on map 1", MapSwitching);
    }

    /// <summary>Whether a phone may set the launch rpm, with rolling launch or map switching on. The ROM's own is used until one does.</summary>
    public bool PhoneRpm => Added?.PhoneIn(Work) == true;
    /// <summary>The phone's launch rpm goes for all maps in this tune, as it did at first. <see cref="SetPhoneRpm"/> gives each map its own.</summary>
    public bool OnePhoneRpm => Added?.OneForAllIn(Work) == true;

    public void SetPhoneRpm(bool on)
    {
        if (!CanEdit || Added is not { } a) throw new InvalidOperationException("Rolling launch or map switching has to be on in this tune for that.");
        if (on && a is MapSwitching { Automatic: true } m) throw new InvalidOperationException(m.NoLaunch);
        if (on != PhoneRpm || (on && OnePhoneRpm)) Become(a.WithPhone(Work, on), OnePhoneRpm && on ? "Give each map its own launch rpm from a phone" : PhoneText(on), a);
    }

    private static string PhoneText(bool on) => on ? "Let a phone set the launch rpm" : "Stop a phone setting the launch rpm";

    /// <summary>Turns launch control on its own on with these speeds, changes them if it's on, or turns it off with null. Throws with a plain reason if it can't be done.</summary>
    public void SetLaunchControl(LaunchSettings? settings) => SetLaunch(Launch, "Launch control", settings);

    /// <summary>The same for rolling launch, which takes the place of launch control on its own.</summary>
    /// <param name="phone">Whether a phone may set the launch rpm. Null leaves that as it is.</param>
    public void SetRollingLaunch(LaunchSettings? settings, bool? phone = null) => SetLaunch(Rolling, "Rolling launch", settings, phone);

    private void SetLaunch(LaunchCode? code, string name, LaunchSettings? settings, bool? phone = null)
    {
        if (!CanEdit) throw new InvalidOperationException("This ROM is view-only.");
        if (code is not { } l) throw new InvalidOperationException($"{name} hasn't been worked out for this ROM yet.");
        bool on = Added == l;
        if (settings == null) { if (on) Become(Without(), $"Turn off {name.ToLowerInvariant()}", l); return; }
        var rom = !on ? With(l, phone) : phone is { } p && p != PhoneRpm ? l.WithPhone(Work, p) : (byte[])Work.Clone();
        bool only = on && l.Read(rom) == settings;
        AddedCode.Write(rom, l.Set(rom, settings));
        Become(rom, !on ? $"Turn on {name.ToLowerInvariant()}" : only ? PhoneText(phone == true) : $"Set launch rpm to {settings.Rpm:N0}", l);
    }

    /// <summary>The DAM warning light for this calibration, or null if it hasn't been worked out for it. It goes beside any of the others.</summary>
    public DamLight? Light { get; }
    /// <summary>What this car calls DAM: "IAM" on a BRZ, FR-S or 86.</summary>
    public string DamWord => Channels.DamWord(AddedCode.CalIdOf(Work));
    public FeatureState LightState => Light?.StateOf(Work) ?? FeatureState.Off;

    /// <summary>Why the DAM warning light can't be turned on in this tune, or null if it can.</summary>
    public string? WhyNoLight() => Light is not { } l ? $"The {DamWord} warning light hasn't been worked out for this ROM yet." : !CanEdit ? "This ROM is view-only." : LightState == FeatureState.Damaged ? l.Broken : Damaged is { } d ? d.NotWhole : l.WhyNot(Without());

    /// <summary>Turns the DAM warning light on or off. Throws with a plain reason if it can't be done.</summary>
    public void SetDamLight(bool on)
    {
        if (!CanEdit) throw new InvalidOperationException("This ROM is view-only.");
        if (on == (LightState == FeatureState.On)) return;
        if (on && WhyNoLight() is { } no) throw new InvalidOperationException(no);
        Become(Light!.With(Work, on), $"Turn {(on ? "on" : "off")} the {Light.Name}", Light.Name);
    }

    /// <summary>Pops and bangs for this calibration, or null if it hasn't been worked out for it. It's only numbers in factory tables, so it goes with everything else, and all maps share it.</summary>
    public PopsAndBangs? Pops { get; }
    /// <summary>The level this tune has. Null if its tables have other numbers in them, or if there's nothing for this calibration.</summary>
    public PopsLevel? PopsNow => Pops?.LevelIn(Work);
    /// <summary>One of the levels is set.</summary>
    public bool PopsOn => PopsNow is { } l && l != PopsLevel.Off;

    /// <summary>Why the level can't be changed in this tune, or null if it can.</summary>
    public string? WhyNoPops() => Pops is not { } p ? $"{PopsAndBangs.Name} hasn't been worked out for this ROM yet." : !CanEdit ? "This ROM is view-only." : p.WhyNot(Work, Stock);

    /// <summary>Sets pops and bangs to a level. Off puts the factory's numbers back. Throws with a plain reason if it can't be done.</summary>
    public void SetPops(PopsLevel level)
    {
        if (WhyNoPops() is { } no) throw new InvalidOperationException(no);
        Become(Pops!.With(Work, level, Stock), level == PopsLevel.Off ? "Turn off pops and bangs" : $"Set pops and bangs to {level}", PopsAndBangs.Name);
    }

    /// <summary>Makes one map's tables the same as another's. Maps count from 1.</summary>
    public void CopyMap(int from, int to)
    {
        if (!CanEdit || !MapsOn) throw new InvalidOperationException("Map switching isn't on in this tune.");
        var rom = (byte[])Work.Clone();
        AddedCode.Write(rom, MapSwitching!.CopyMap(rom, from, to));
        string Name(int map) => FlexOn && map == MapSwitching.Maps ? "the ethanol map" : $"map {map}";
        Become(rom, $"Copy {Name(from)} to {Name(to)}", MapSwitching);
    }

    private void Become(byte[] rom, string description, AddedCode code) => Become(rom, description, code.Folder);

    /// <summary>Changes the tune to these bytes, as one edit.</summary>
    private void Become(byte[] rom, string description, string where)
    {
        var writes = RomCheck.Diff(Work, rom, Array.Empty<(int, int)>()).Select(d => (d.Address, Work[d.Address..(d.Address + d.Bytes.Length)], d.Bytes)).ToList();
        foreach (var (a, _, b) in writes) if (RomLayoutGuard(a, b.Length)) throw new InvalidOperationException($"{Bytes.Addr(a)} is in a protected part of the ROM.");
        if (writes.Count > 0) Apply(new Edit(description, where, writes));
    }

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

    /// <summary>The bytes for a file of this ROM, the size this one was opened at.</summary>
    public byte[] ToFile(byte[] rom) => new RomFile(rom, Front).ToBytes();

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
    public double[] StockValues(RomTable t) => t.Codec.Read(Reference);

    /// <summary>True if any byte of the table differs from the factory ROM.</summary>
    public bool IsChanged(RomTable t) => !t.Codec.Same(Work, Reference);

    public bool IsCellChanged(RomTable t, int index) => !t.Codec.SameCell(Work, Reference, index);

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
        CheckAdded();
        Changed?.Invoke();
    }

    public Edit? Undo()
    {
        if (!_undo.TryPop(out var e)) return null;
        foreach (var (a, old, _) in e.Writes) old.CopyTo(Work, a);
        _redo.Push(e);
        CheckAdded();
        Changed?.Invoke();
        return e;
    }

    public Edit? Redo()
    {
        if (!_redo.TryPop(out var e)) return null;
        foreach (var (a, _, nb) in e.Writes) nb.CopyTo(Work, a);
        _undo.Push(e);
        CheckAdded();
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
