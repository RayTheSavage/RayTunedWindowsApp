using System.Reflection;
using System.Text.Json;

namespace RayTuned.Core;

/// <summary>
/// Map switching: two or four sets of boost, torque, timing and fuel tables in one ROM, picked with the cruise Cancel button, plus
/// launch control that builds boost, flat-foot shift, and rolling launch if it's wanted. With flex fuel, the last map is for ethanol, and
/// the ECU mixes it with the one the driver picked, going by the ethanol content. It adds code to the ROM, so it has to be worked out for each
/// calibration: Data/map-switching.json holds RayTuned's own code and the addresses for the ones that are done. The tables of
/// the other maps are copied from the ROM that's open, never shipped with RayTuned.
///
/// The 2.5 MB ROMs (2019–2021) hold four maps. The 2 MB ones (2015–2018) have about 30 KB free, which is room for two, and our
/// code finds a table in a smaller way there.
///
/// How it works and how it was tested is in RayTuned-Notes, ecu-features/map-switching.md and flex-fuel.md. Map switching worked on one
/// 2020 WRX on 2026-12-25. Flex fuel has never run on a car.
/// </summary>
public sealed class MapSwitching : AddedCode
{
    public const string Broken = "This ROM has map switching from an older version of RayTuned, or only part of it. Don't write it to a car. Start again from a ROM without it.";

    public const string Category = "Map Switching";
    /// <summary>The table to look at first once it's on.</summary>
    public const string FirstTable = "Launch RPM";

    /// <summary>
    /// A table lookup in the factory code. Its first 8 bytes move into <see cref="Code"/>, which carries them out and then goes back:
    /// six of them are at <see cref="Moved"/>, then comes the jump back, and then the other two.
    /// </summary>
    private sealed record Lookup(int At, byte[] Jump, int CodeAt, byte[] Code, int Moved);
    private sealed record Switched(int Address, int Size, bool TwoAxes, int[] Descriptors);

    public override string Name => "Map switching";
    public override string PhoneTried => Driven ? "One launch rpm for all maps, set from a phone, has worked on one 2020 WRX. One for each map has only run in an emulator, never in a real ECU." : base.PhoneTried;
    public override string Folder => Category;
    protected override string Contents => "Map switching and launch control are";
    public override string NotWhole => Broken;

    public int Maps { get; private init; }
    /// <summary>The maps after the first, as they're called in a sentence.</summary>
    public string OtherMaps => Maps == 2 ? "map 2" : $"maps 2 to {Maps}";
    /// <summary>The longest rolling launch, in hundredths of a second. 0 is off, which is how it comes.</summary>
    private const int RollingTimeAt = 0x16, RollingTime = 500;
    private const int LastMapAt = 0x1B, NumberAt = 0x09, ShowTimeAt = 0x0A;
    /// <summary>1 starts the engine on the map used last, which is kept in the RAM the ECU keeps with the key off. 0, which is how it comes, starts on map 1.</summary>
    public const string LastMapTable = "Start on the Last Map";
    private int _descriptorsFrom, _descriptorsTo, _index, _rows, _data;
    /// <summary>With two maps: what a descriptor's address is multiplied by to find its place in the index. It's picked so no two of ours land on the same one.</summary>
    private int _multiplier;
    private Lookup[] _lookups = Array.Empty<Lookup>();
    /// <summary>What's different with flex fuel. The tables are in the same places, and the code for it comes after them.</summary>
    private Flexible _flex = null!;
    /// <param name="Config">Its settings as they come: see <see cref="FlexSettings"/>.</param>
    /// <param name="Inputs">What else has to change in the factory program for each input. A CAN box needs nothing.</param>
    private sealed record Flexible(int End, Lookup[] Lookups, (int At, byte[] Bytes) Config, Parts Plain, Parts WithAPhone, IReadOnlyDictionary<EthanolInput, (int, byte[], byte[])[]> Inputs);
    private Switched[] _tables = Array.Empty<Switched>();

    // ------------------------------------------------------------ which ROMs

    /// <summary>The calibrations it has been worked out for.</summary>
    public static IReadOnlyList<MapSwitching> All { get; } = Load();

    public static MapSwitching? For(string? calId) => All.FirstOrDefault(m => m.CalIds.Contains(calId?.Trim()));

    public new static MapSwitching? For(byte[] rom) => For(CalIdOf(rom));

    private static MapSwitching[] Load()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("map-switching.json") ?? throw new InvalidOperationException("map-switching.json is missing from the build");
        using var doc = JsonDocument.Parse(s);
        return doc.RootElement.GetProperty("roms").EnumerateArray().Select(r =>
        {
            var m = new MapSwitching
            {
                CalIds = r.GetProperty("calIds").EnumerateArray().Select(x => x.GetString()!).ToArray(),
                Maps = r.GetProperty("maps").GetInt32(),
                Program = (Hex(r.GetProperty("program")[0]), Hex(r.GetProperty("program")[1])),
                ProgramSha = r.GetProperty("programSha256").GetString()!,
                _descriptorsFrom = Hex(r.GetProperty("descriptors")[0]),
                _descriptorsTo = Hex(r.GetProperty("descriptors")[1]),
                _multiplier = r.GetProperty("multiplier").GetInt32(),
                _index = Hex(r.GetProperty("index")),
                _rows = Hex(r.GetProperty("rows")),
                _data = Hex(r.GetProperty("data")),
                Start = Hex(r.GetProperty("start")),
                End = Hex(r.GetProperty("end")),
                SettingsAt = Hex(r.GetProperty("settingsAt")),
                _lookups = r.GetProperty("lookups").EnumerateArray().Select(l => new Lookup(Hex(l.GetProperty("at")), Blob(l.GetProperty("jump")), Hex(l.GetProperty("code")), Blob(l.GetProperty("bytes")), l.GetProperty("bytes").GetString()!.Length / 2 - 10)).ToArray(),
                _tables = r.GetProperty("tables").EnumerateArray().Select(t => new Switched(Hex(t[0]), t[1].GetInt32() * t[2].GetInt32() * t[3].GetInt32(), t[2].GetInt32() > 1, t[4].EnumerateArray().Select(Hex).ToArray())).ToArray(),
            };
            m.ReadParts(r, Blocks(r.GetProperty("settings")));
            m._flex = m.ReadFlex(r.GetProperty("flex"));
            return m;
        }).ToArray();
    }

    private Flexible ReadFlex(JsonElement f)
    {
        var config = Block(f.GetProperty("config"));
        var settings = Blocks(f.GetProperty("settings")).Append(config).ToArray();
        var own = Blocks(f.GetProperty("pieces"));
        Parts With(Parts p) => p with { Code = p.Code.Concat(own).ToArray(), Flex = true };
        var tumble = CallsIn(f.GetProperty("inputs").GetProperty("tgv"));
        return new(Hex(f.GetProperty("end")), _lookups.Zip(f.GetProperty("lookups").EnumerateArray(), (l, x) => l with { Moved = x[0].GetInt32(), Code = Blob(x[1]) }).ToArray(), config,
            With(ReadPart(f, settings)), With(ReadPhone(f, "phone", settings)!),
            new Dictionary<EthanolInput, (int, byte[], byte[])[]>
            {
                [EthanolInput.Can] = Array.Empty<(int, byte[], byte[])>(), [EthanolInput.LeftTumbleValve] = tumble, [EthanolInput.RightTumbleValve] = tumble, [EthanolInput.RearO2] = CallsIn(f.GetProperty("inputs").GetProperty("o2")),
            });
    }

    /// <summary>The parts with flex fuel. The logging list, which tells whether a phone may set the launch rpm, stays the last call.</summary>
    private Parts WithFlexFuel(bool phone, EthanolInput input)
    {
        var p = phone ? _flex.WithAPhone : _flex.Plain;
        return p with { Calls = _flex.Inputs.GetValueOrDefault(input, Array.Empty<(int, byte[], byte[])>()).Concat(p.Calls).ToArray() };
    }

    protected override Parts Which(byte[] rom, bool phone) => FlexIn(rom) ? WithFlexFuel(phone, InputIn(rom)) : base.Which(rom, phone);

    protected override Parts PartsIn(byte[] rom) => FlexIn(rom) ? WithFlexFuel(_flex.WithAPhone.Calls[^1] is var list && Has(rom, list.At, list.Ours), InputIn(rom)) : base.PartsIn(rom);

    // ------------------------------------------------------------ flex fuel

    /// <summary>How far flex fuel has got on a car.</summary>
    public const string FlexTried = "Flex fuel has only run in an emulator, never in a real ECU. A wrong ethanol reading gives the engine the wrong amount of fuel, so watch the AFR and the fuel trims on the first drives.";

    public static string IfFlexFails => IfThisFails(false);

    /// <summary>Whether flex fuel is on in this ROM. Its settings start with a mark that nothing else has.</summary>
    public bool FlexIn(byte[] rom) => Has(rom, _flex.Config.At, _flex.Config.Bytes.AsSpan(0, 4));
    private EthanolInput InputIn(byte[] rom) => (EthanolInput)Bytes.U16(rom, _flex.Config.At + 4);
    /// <summary>How flex fuel is set in this ROM, or null if it's off, or not as RayTuned sets it.</summary>
    public FlexSettings? FlexSettingsIn(byte[] rom) => FlexIn(rom) ? FlexSettings.Read(rom.AsSpan(_flex.Config.At)) : null;
    protected override bool SettingsFit(byte[] rom) => !FlexIn(rom) || FlexSettingsIn(rom) != null;

    /// <summary>The maps the driver can pick: with flex fuel the last one is the ethanol map.</summary>
    public int MapsToPick(byte[] rom) => FlexIn(rom) ? Maps - 1 : Maps;

    /// <summary>Why flex fuel can't be turned on in this ROM, whether map switching is on or not, or null if it can.</summary>
    public string? WhyNoFlex(byte[] rom) => FlexIn(rom) ? null
        : Present(rom) && OneForAllIn(rom) ? "In this tune a phone sets one launch rpm for all maps. Under Map switching, give each map its own first."
        : InUse(rom, End, _flex.End);

    /// <summary>
    /// The ROM with flex fuel on and set like this, or off with null, and everything else the tuner has set left as it is. Map switching has to be
    /// on in it. The last map keeps its tables. The driver can't pick it any more, not even when flex fuel is off again, because its tables may be for ethanol.
    /// </summary>
    public byte[] WithFlex(byte[] rom, FlexSettings? settings)
    {
        if (settings != null && (settings.Problem() ?? WhyNoFlex(rom)) is { } no) throw new InvalidOperationException(no);
        var parts = settings == null ? base.Which(rom, PhoneIn(rom)) : WithFlexFuel(PhoneIn(rom), settings.Input);
        var to = Rebuilt(rom, parts);
        // The rev counter shows the ethanol content after the map, which takes longer.
        parts.Settings[0].Bytes.AsSpan(ShowTimeAt, 2).CopyTo(to.AsSpan(SettingsAt + ShowTimeAt));
        if (settings == null) return to;
        to[SettingsAt + NumberAt] = Math.Min(to[SettingsAt + NumberAt], (byte)(Maps - 1));
        settings.Write(to.AsSpan(_flex.Config.At, FlexSettings.Length));
        return to;
    }

    public override string NotProvenIn(byte[] rom) => !FlexIn(rom) ? base.NotProvenIn(rom) : $"Map switching, launch control and flex fuel are on. {Tried} {(PhoneIn(rom) ? PhoneTried + " " : "")}{FlexTried} {IfThisFails(false)}";

    // ------------------------------------------------------------ on, off, or neither

    public override bool Present(byte[] rom) => base.Present(rom) || _lookups.Any(l => Has(rom, l.At, l.Jump));

    public override string? WhyNot(byte[] rom) => NoRoom(rom, _lookups[0].CodeAt)
        ?? (_lookups.All(l => l.At >= Program.Start && l.At < Program.End) && _tables.All(t => t.Descriptors.All(d => PointsAt(rom, t, d))) ? null : NotFactory);

    private static int DataAt(Switched t) => t.TwoAxes ? 16 : 8;

    /// <summary>The descriptor leads to this table, or to the torque monitor's own copy of it, which is the only other one that shares its entry.</summary>
    private bool PointsAt(byte[] rom, Switched t, int descriptor) =>
        Bytes.U32(rom, descriptor + DataAt(t)) is var a && (descriptor == t.Descriptors[0] ? a == t.Address : a < Program.Start);

    // ------------------------------------------------------------ turning it on and off

    /// <summary>Where the maps after the first keep each table's values, in the order they're laid out.</summary>
    private IEnumerable<(Switched Table, int[] Copies, int Descriptors)> Placed()
    {
        int p = _data;
        foreach (var t in _tables)
        {
            var copies = new int[Maps - 1];
            for (int m = 0; m < copies.Length; m++) { copies[m] = p; p = (p + t.Size + 3) & ~3; }
            yield return (t, copies, p);
            p += t.Descriptors.Length * copies.Length * (DataAt(t) + 4);
        }
        if (p != End) throw new InvalidOperationException($"The map switching data for {CalIds[0]} doesn't add up.");
    }

    /// <summary>The bytes that are the tuner's: the settings, the values of the maps after the first, and how flex fuel is set.</summary>
    protected override IEnumerable<(int Address, int Length)> TunerBytes(byte[] rom, Parts parts)
    {
        var b = base.TunerBytes(rom, parts).Concat(Placed().SelectMany(p => p.Copies.Select(c => (c, p.Table.Size))));
        return parts.Flex && FlexIn(rom) ? b.Append((_flex.Config.At, _flex.Config.Bytes.Length)) : b;
    }

    /// <summary>What to write to turn it on. Every map starts as a copy of the tables in <paramref name="rom"/>.</summary>
    protected override List<(int Address, byte[] Bytes)> TurnOn(byte[] rom, Parts parts)
    {
        if ((WhyNot(rom) ?? (parts.Flex ? WhyNoFlex(rom) : null)) is { } no) throw new InvalidOperationException(no);
        var w = new List<(int, byte[])>();
        foreach (var l in parts.Flex ? _flex.Lookups : _lookups)
        {
            var code = (byte[])l.Code.Clone();
            Array.Copy(rom, l.At, code, l.Moved, 6);
            Array.Copy(rom, l.At + 6, code, l.Moved + 8, 2);
            w.Add((l.CodeAt, code));
            w.Add((l.At, l.Jump));
        }
        w.AddRange(parts.Code);
        w.AddRange(parts.Settings);
        foreach (var h in parts.Calls)
        {
            if (!Has(rom, h.At, h.Factory)) throw new InvalidOperationException($"The factory code at {Bytes.Addr(h.At)} isn't what it should be.");
            w.Add((h.At, h.Ours));
        }

        // The index says which row is for a descriptor. With four maps it has a byte for every place a descriptor can be, and a row
        // holds the descriptors of maps 2 to 4 and the factory one. With two the index is small, and a row holds the factory one, to check, and map 2's.
        bool two = Maps == 2;
        int row = two ? 8 : 16;
        var index = new byte[two ? 1024 : (_descriptorsTo - _descriptorsFrom) / 4];
        Array.Fill(index, (byte)0xFF);
        var rows = new byte[_tables.Sum(t => t.Descriptors.Length) * row];
        Array.Fill(rows, (byte)0xFF);
        int slot = 0;
        foreach (var (t, copies, first) in Placed())
        {
            foreach (var c in copies) w.Add((c, rom[t.Address..(t.Address + t.Size)]));
            int p = first;
            foreach (var d in t.Descriptors)
            {
                index[two ? ((d >> 2) * _multiplier & 0xFFFF) >> 6 : (d - _descriptorsFrom) / 4] = (byte)slot;
                for (int m = 0; m < copies.Length; m++)
                {
                    var desc = rom[d..(d + DataAt(t) + 4)];
                    Bytes.Put32(desc, DataAt(t), (uint)copies[m]);
                    w.Add((p, desc));
                    Bytes.Put32(rows, slot * row + (two ? 4 : m * 4), (uint)p);
                    p += desc.Length;
                }
                Bytes.Put32(rows, slot * row + (two ? 0 : 12), (uint)d);
                slot++;
            }
        }
        w.Add((_index, index));
        w.Add((_rows, rows));
        return w;
    }

    /// <summary>What to write to take it out. The other maps and the launch settings are lost; map 1's tables stay as they are.</summary>
    public override List<(int Address, byte[] Bytes)> TurnOff(byte[] rom)
    {
        var w = new List<(int, byte[])>();
        var parts = PartsIn(rom);
        foreach (var l in parts.Flex ? _flex.Lookups : _lookups)
        {
            if (!Has(rom, l.At, l.Jump)) throw new InvalidOperationException("Map switching isn't all there in this ROM, so it can't be taken out. Start again from a ROM without it.");
            int moved = l.CodeAt + l.Moved;
            w.Add((l.At, rom[moved..(moved + 6)].Concat(rom[(moved + 8)..(moved + 10)]).ToArray()));
        }
        foreach (var h in parts.Calls) w.Add((h.At, h.Factory));
        var empty = new byte[(parts.Flex ? _flex.End : End) - _lookups[0].CodeAt];
        Array.Fill(empty, (byte)0xFF);
        w.Add((_lookups[0].CodeAt, empty));
        return w;
    }

    /// <summary>
    /// A ROM without it, with every map holding that ROM's own tables and the settings as they come. Only for comparing tables
    /// with a tune that has it: the code isn't in there. A ROM that has it is returned as it is, unless only the tune has flex fuel.
    /// </summary>
    public override byte[] ToCompare(byte[] rom, byte[] with)
    {
        bool here = Present(rom), flex = FlexIn(with) && !FlexIn(rom);
        if (here && !flex) return rom;
        var r = (byte[])rom.Clone();
        if (!here)
        {
            Write(r, Plain.Settings);
            foreach (var (t, copies, _) in Placed())
                foreach (var c in copies) Array.Copy(rom, t.Address, r, c, t.Size);
        }
        if (!flex) return r;
        r[SettingsAt + NumberAt] = Math.Min(r[SettingsAt + NumberAt], (byte)(Maps - 1));
        // Without the mark, so it doesn't pass for a ROM with flex fuel.
        _flex.Config.Bytes.AsSpan(4).CopyTo(r.AsSpan(_flex.Config.At + 4));
        return r;
    }

    /// <summary>Whether rolling launch is on in this ROM, which has to have map switching in it.</summary>
    public bool RollingIn(byte[] rom) => Bytes.U16(rom, SettingsAt + RollingTimeAt) > 0;

    /// <summary>What to write to turn rolling launch on or off.</summary>
    public List<(int Address, byte[] Bytes)> SetRolling(bool on) => new() { (SettingsAt + RollingTimeAt, new[] { (byte)((on ? RollingTime : 0) >> 8), (byte)((on ? RollingTime : 0) & 0xFF) }) };

    /// <summary>Whether the engine starts on the map used last in this ROM, which has to have map switching in it.</summary>
    public bool LastMapIn(byte[] rom) => rom[SettingsAt + LastMapAt] != 0;

    /// <summary>What to write to start on the map used last, or always on map 1.</summary>
    public List<(int Address, byte[] Bytes)> SetLastMap(bool on) => new() { (SettingsAt + LastMapAt, new[] { (byte)(on ? 1 : 0) }) };

    /// <summary>What to write to give every map the same launch rpm.</summary>
    public List<(int Address, byte[] Bytes)> SetLaunch(double rpm)
    {
        return Enumerable.Range(0, Maps).Select(m => (SettingsAt + 0x40 + 16 * m, RpmBytes(rpm))).ToList();
    }

    /// <summary>What to write to make one map's tables the same as another's. Maps count from 1.</summary>
    public List<(int Address, byte[] Bytes)> CopyMap(byte[] rom, int from, int to)
    {
        if (from == to || from < 1 || to < 1 || from > Maps || to > Maps) throw new ArgumentException("Pick two different maps.");
        int At((Switched Table, int[] Copies, int) p, int map) => map == 1 ? p.Table.Address : p.Copies[map - 2];
        var w = Placed().Select(p => (At(p, to), rom[At(p, from)..(At(p, from) + p.Table.Size)])).ToList();
        if (to != 1) return w;
        // Map 1's torque tables have a second copy the torque monitor reads. It has to change with them.
        foreach (var t in _tables)
            foreach (var d in t.Descriptors.Skip(1))
                if ((int)Bytes.U32(rom, d + DataAt(t)) is var twin && twin != t.Address) w.Add((twin, w.First(x => x.Item1 == t.Address).Item2));
        return w;
    }

    // ------------------------------------------------------------ the tables it adds

    private const string OwnScaling = "map switching|";

    /// <summary>True for a table that's only there because map switching is on.</summary>
    public new static bool Adds(TableDef t) => t.Scaling?.StartsWith(OwnScaling, StringComparison.Ordinal) == true || (t.Name.EndsWith(']') && (t.Name.Contains(" [Map ") && t.Category?.StartsWith("Map ", StringComparison.Ordinal) == true || t.Name.EndsWith(Ethanol, StringComparison.Ordinal) && t.Category?.StartsWith(EthanolFolder, StringComparison.Ordinal) == true));

    /// <summary>What a table of one map is called. Maps count from 1.</summary>
    public static string NameIn(string table, int map) => map == 1 ? table : $"{table} [Map {map}]";
    /// <summary>The same in this ROM, where the last one can be the ethanol map.</summary>
    public string NameIn(string table, int map, byte[] rom) => map == Maps && FlexIn(rom) ? table + Ethanol : NameIn(table, map);
    private const string Ethanol = " [Ethanol]", EthanolFolder = "Ethanol Map";

    private Setting[]? _ownTables;
    protected override IReadOnlyList<Setting> Settings => _ownTables ??= TablesFor(Maps);

    /// <param name="maps">The maps the driver can pick.</param>
    private static Setting[] TablesFor(int maps) => new Setting[]
    {
        new(FirstTable, 0x40, maps), new("Launch Boost Target", 0x44, maps), new("Launch Timing Pull per kPa", 0x46, maps), new("Launch Timing Pull Limit", 0x47, maps),
        new("Launch Lowest Timing", 0x48, maps), new("Launch and Flat-Foot Pedal", 0x49, maps), new("Launch Top Speed", 0x4A, maps),
        new("Flat-Foot Shift RPM", 0x42, maps), new("Flat-Foot Lowest Speed", 0x4B, maps), new(RollingLaunch.BoostTable, 0x4C, maps),
        new(RollingLaunch.TimeTable, RollingTimeAt), new("Rolling Launch Pedal", 0x18), new("Rolling Launch Lowest Speed", 0x19), new("Rolling Launch Top Speed", 0x1A),
        new("Rolling Launch Lowest RPM", 0x12), new("Rolling Launch Highest RPM", 0x14),
        new("Number of Maps", 0x09, Max: maps), new(LastMapTable, LastMapAt), new("Map Change Hold Time", 0x04), new("Launch Timing Pull Time Limit", 0x10), new("Launch Lowest Coolant Temperature", 0x0C),
    };

    public const string FlexFolder = "Flex Fuel";
    /// <summary>The fuel for each 8% of ethanol, and the ethanol content until there's a reading.</summary>
    public const string FuelTable = "Ethanol Fuel Correction", FirstEthanolTable = "Ethanol Before the First Reading";

    /// <summary>Flex fuel's own tables. The rest is set in its window.</summary>
    private IEnumerable<(TableDef, Scaling)> FlexTables()
    {
        (TableDef, Scaling) One(string name, int at, Scaling scale, string description, List<TableDef>? axes = null, int? rows = null) =>
            (new TableDef { Name = name, Category = FlexFolder, Level = 1, Type = rows == null ? "1D" : "2D", SizeY = rows, Scaling = OwnScaling + name, Address = _flex.Config.At + at, Description = description, Axes = axes ?? new() },
                scale with { Name = OwnScaling + name, Endian = "big" });
        yield return One(FuelTable, FlexSettings.FuelAt, Scale("%", "x/163.84-100", "(x+100)*163.84", "uint16", 1, -10, 65, 0.5),
            "How much more fuel the engine gets at each ethanol content, compared with pump gas with 10% ethanol, which is what the injector scaling is set for. It's worked out from how much air each fuel burns. If the fuel trims move when the ethanol content does, change it here. No mixture has 104%: that row only makes 96% to 100% come out right.",
            new() { new TableDef { Name = "Ethanol", Type = "Static Y Axis", StaticData = Enumerable.Range(0, FlexSettings.FuelRows).Select(i => $"{8 * i}%").ToList() } }, FlexSettings.FuelRows);
        yield return One(FirstEthanolTable, FlexSettings.FirstAt, Scale("%", "x/256", "x*256", "uint16", 0, 0, 100, 5),
            "The ethanol content the ECU goes by until the sensor's first good reading. It remembers the last one with the key off, so this only counts the first time, and after the battery was off.");
    }

    public override string TablesIn(byte[] rom) => FlexIn(rom) ? FlexFolder : "";

    /// <summary>The definition with the launch settings and the other maps added.</summary>
    public override ResolvedDefinition Extend(ResolvedDefinition def, byte[] rom)
    {
        bool flex = FlexIn(rom);
        // With one map to pick, there's no number of maps to set.
        var with = WithSettings(def, OwnScaling, flex ? TablesFor(Maps - 1).Where(s => Maps > 2 || s.Name != "Number of Maps").ToArray() : null);
        var tables = with.Tables;
        if (flex)
            foreach (var (t, scale) in FlexTables()) { tables.Add(t); with.Scalings[scale.Name] = scale; }
        var byAddress = def.Tables.Where(t => t.Address != null && !t.Name.EndsWith("Monitor)", StringComparison.Ordinal)).GroupBy(t => t.Address!.Value).ToDictionary(g => g.Key, g => g.First());
        var placed = Placed().ToList();
        for (int map = 2; map <= Maps; map++)
            foreach (var (t, copies, _) in placed)
                if (byAddress.TryGetValue(t.Address, out var d) && Fits(def, d, t.Size))
                    tables.Add(d with
                    {
                        Name = NameIn(d.Name, map, rom),
                        Category = $"{(flex && map == Maps ? EthanolFolder : $"Map {map}")}//{d.Category}",
                        Address = copies[map - 2],
                        Description = $"{(flex && map == Maps ? "The ethanol map's" : $"Map {map}'s")} own copy. Its axes are shared with map 1. {d.Description}".TrimEnd(),
                    });
        return with;
    }

    /// <summary>The definition agrees about how big the table is, so its values can't run into the next one.</summary>
    private static bool Fits(ResolvedDefinition def, TableDef d, int size)
    {
        try { return RomTable.Open(def, d.Name).Codec.Size == size; }
        catch (InvalidDataException) { return false; }
    }
}
