using System.Reflection;
using System.Text.Json;

namespace RayTuned.Core;

/// <summary>
/// Map switching: two or four sets of boost, torque, timing and fuel tables in one ROM, picked with the cruise Cancel button, plus
/// launch control that builds boost, flat-foot shift, and rolling launch if it's wanted. It adds code to the ROM, so it has to be worked out for each
/// calibration: Data/map-switching.json holds RayTuned's own code and the addresses for the ones that are done. The tables of
/// the other maps are copied from the ROM that's open, never shipped with RayTuned.
///
/// The 2.5 MB ROMs (2019–2021) hold four maps. The 2 MB ones (2015–2018) have about 30 KB free, which is room for two, and our
/// code finds a table in a smaller way there.
///
/// How it works and how it was tested is in RayTuned-Notes, ecu-features/map-switching.md. It worked on one 2020 WRX on 2026-12-25.
/// </summary>
public sealed class MapSwitching : AddedCode
{
    public const string Broken = "This ROM has map switching from an older version of RayTuned, or only part of it. Don't write it to a car. Start again from a ROM without it.";

    public const string Category = "Map Switching";
    /// <summary>The table to look at first once it's on.</summary>
    public const string FirstTable = "Launch RPM";

    private sealed record Hook(int At, byte[] Factory, byte[] Ours);
    /// <summary>A table lookup in the factory code. Its first 8 bytes move into <see cref="Code"/>, which carries them out and then goes back.</summary>
    private sealed record Lookup(int At, byte[] Jump, int CodeAt, byte[] Code);
    private sealed record Switched(int Address, int Size, bool TwoAxes, int[] Descriptors);

    public override string Name => "Map switching";
    public override string Folder => Category;
    protected override string Contents => "Map switching and launch control are";
    public override string NotWhole => Broken;

    public int Maps { get; private init; }
    /// <summary>The maps after the first, as they're called in a sentence.</summary>
    public string OtherMaps => Maps == 2 ? "map 2" : $"maps 2 to {Maps}";
    /// <summary>The longest rolling launch, in hundredths of a second. 0 is off, which is how it comes.</summary>
    private const int RollingTimeAt = 0x16, RollingTime = 500;
    private const int LastMapAt = 0x1B;
    /// <summary>1 starts the engine on the map used last, which is kept in the RAM the ECU keeps with the key off. 0, which is how it comes, starts on map 1.</summary>
    public const string LastMapTable = "Start on the Last Map";
    private int _descriptorsFrom, _descriptorsTo, _index, _rows, _data;
    /// <summary>With two maps: what a descriptor's address is multiplied by to find its place in the index. It's picked so no two of ours land on the same one.</summary>
    private int _multiplier;
    private Lookup[] _lookups = Array.Empty<Lookup>();
    private (int At, byte[] Bytes)[] _code = Array.Empty<(int, byte[])>(), _settings = Array.Empty<(int, byte[])>();
    private Hook[] _hooks = Array.Empty<Hook>();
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
        static int A(JsonElement e) => Convert.ToInt32(e.GetString(), 16);
        static byte[] B(JsonElement e) => Convert.FromHexString(e.GetString()!);
        static (int, byte[])[] Blocks(JsonElement e) => e.EnumerateArray().Select(x => (A(x[0]), B(x[1]))).ToArray();
        return doc.RootElement.GetProperty("roms").EnumerateArray().Select(r => new MapSwitching
        {
            CalIds = r.GetProperty("calIds").EnumerateArray().Select(x => x.GetString()!).ToArray(),
            Maps = r.GetProperty("maps").GetInt32(),
            Program = (A(r.GetProperty("program")[0]), A(r.GetProperty("program")[1])),
            ProgramSha = r.GetProperty("programSha256").GetString()!,
            _descriptorsFrom = A(r.GetProperty("descriptors")[0]),
            _descriptorsTo = A(r.GetProperty("descriptors")[1]),
            _multiplier = r.GetProperty("multiplier").GetInt32(),
            _index = A(r.GetProperty("index")),
            _rows = A(r.GetProperty("rows")),
            _data = A(r.GetProperty("data")),
            Start = A(r.GetProperty("start")),
            End = A(r.GetProperty("end")),
            SettingsAt = A(r.GetProperty("settingsAt")),
            _settings = Blocks(r.GetProperty("settings")),
            _code = Blocks(r.GetProperty("code")),
            _lookups = r.GetProperty("lookups").EnumerateArray().Select(l => new Lookup(A(l.GetProperty("at")), B(l.GetProperty("jump")), A(l.GetProperty("code")), B(l.GetProperty("bytes")))).ToArray(),
            _hooks = r.GetProperty("calls").EnumerateArray().Select(c => new Hook(A(c[0]), B(c[1]), B(c[2]))).ToArray(),
            _tables = r.GetProperty("tables").EnumerateArray().Select(t => new Switched(A(t[0]), t[1].GetInt32() * t[2].GetInt32() * t[3].GetInt32(), t[2].GetInt32() > 1, t[4].EnumerateArray().Select(A).ToArray())).ToArray(),
        }).ToArray();
    }

    // ------------------------------------------------------------ on, off, or neither

    public override bool Present(byte[] rom) => _hooks.Any(h => Has(rom, h.At, h.Ours)) || _lookups.Any(l => Has(rom, l.At, l.Jump));

    protected override bool OtherVersion(byte[] rom) => OtherVersion(rom, _hooks.Select(h => (h.At, h.Factory)));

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

    /// <summary>The bytes that are the tuner's: the settings, and the values of the maps after the first.</summary>
    protected override IEnumerable<(int Address, int Length)> TunerBytes() =>
        _settings.Select(s => (s.At, s.Bytes.Length)).Concat(Placed().SelectMany(p => p.Copies.Select(c => (c, p.Table.Size))));

    /// <summary>What to write to turn it on. Every map starts as a copy of the tables in <paramref name="rom"/>.</summary>
    public override List<(int Address, byte[] Bytes)> TurnOn(byte[] rom)
    {
        if (WhyNot(rom) is { } no) throw new InvalidOperationException(no);
        var w = new List<(int, byte[])>();
        foreach (var l in _lookups)
        {
            // Our code ends with the factory function's first six bytes, a jump back, and the two bytes after those.
            var code = (byte[])l.Code.Clone();
            Array.Copy(rom, l.At, code, code.Length - 10, 6);
            Array.Copy(rom, l.At + 6, code, code.Length - 2, 2);
            w.Add((l.CodeAt, code));
            w.Add((l.At, l.Jump));
        }
        w.AddRange(_code);
        w.AddRange(_settings);
        foreach (var h in _hooks)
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
        foreach (var l in _lookups)
        {
            if (!Has(rom, l.At, l.Jump)) throw new InvalidOperationException("Map switching isn't all there in this ROM, so it can't be taken out. Start again from a ROM without it.");
            int end = l.CodeAt + l.Code.Length;
            w.Add((l.At, rom[(end - 10)..(end - 4)].Concat(rom[(end - 2)..end]).ToArray()));
        }
        foreach (var h in _hooks) w.Add((h.At, h.Factory));
        var empty = new byte[End - _lookups[0].CodeAt];
        Array.Fill(empty, (byte)0xFF);
        w.Add((_lookups[0].CodeAt, empty));
        return w;
    }

    /// <summary>
    /// A ROM without it, with every map holding that ROM's own tables and the settings as they come. Only for comparing tables
    /// with a tune that has it: the code isn't in there. A ROM that has it is returned as it is.
    /// </summary>
    public override byte[] ToCompare(byte[] rom)
    {
        if (Present(rom)) return rom;
        var r = (byte[])rom.Clone();
        Write(r, _settings.Select(s => (s.At, s.Bytes)));
        foreach (var (t, copies, _) in Placed())
            foreach (var c in copies) Array.Copy(rom, t.Address, r, c, t.Size);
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
    public new static bool Adds(TableDef t) => t.Scaling?.StartsWith(OwnScaling, StringComparison.Ordinal) == true || (t.Name.EndsWith(']') && t.Name.Contains(" [Map ") && t.Category?.StartsWith("Map ", StringComparison.Ordinal) == true);

    public static string NameIn(string table, int map) => map == 1 ? table : $"{table} [Map {map}]";

    private Setting[]? _ownTables;
    protected override IReadOnlyList<Setting> Settings => _ownTables ??= TablesFor(Maps);

    private static Setting[] TablesFor(int maps) => new Setting[]
    {
        new(FirstTable, 0x40, maps), new("Launch Boost Target", 0x44, maps), new("Launch Timing Pull per kPa", 0x46, maps), new("Launch Timing Pull Limit", 0x47, maps),
        new("Launch Lowest Timing", 0x48, maps), new("Launch and Flat-Foot Pedal", 0x49, maps), new("Launch Top Speed", 0x4A, maps),
        new("Flat-Foot Shift RPM", 0x42, maps), new("Flat-Foot Lowest Speed", 0x4B, maps), new(RollingLaunch.BoostTable, 0x4C, maps),
        new(RollingLaunch.TimeTable, RollingTimeAt), new("Rolling Launch Pedal", 0x18), new("Rolling Launch Lowest Speed", 0x19), new("Rolling Launch Top Speed", 0x1A),
        new("Rolling Launch Lowest RPM", 0x12), new("Rolling Launch Highest RPM", 0x14),
        new("Number of Maps", 0x09, Max: maps), new(LastMapTable, LastMapAt), new("Map Change Hold Time", 0x04), new("Launch Timing Pull Time Limit", 0x10), new("Launch Lowest Coolant Temperature", 0x0C),
    };

    /// <summary>The definition with the launch settings and the other maps added.</summary>
    public override ResolvedDefinition Extend(ResolvedDefinition def)
    {
        var with = WithSettings(def, OwnScaling);
        var tables = with.Tables;
        var byAddress = def.Tables.Where(t => t.Address != null && !t.Name.EndsWith("Monitor)", StringComparison.Ordinal)).GroupBy(t => t.Address!.Value).ToDictionary(g => g.Key, g => g.First());
        var placed = Placed().ToList();
        for (int map = 2; map <= Maps; map++)
            foreach (var (t, copies, _) in placed)
                if (byAddress.TryGetValue(t.Address, out var d) && Fits(def, d, t.Size))
                    tables.Add(d with
                    {
                        Name = NameIn(d.Name, map),
                        Category = $"Map {map}//{d.Category}",
                        Address = copies[map - 2],
                        Description = $"Map {map}'s own copy. Its axes are shared with map 1. {d.Description}".TrimEnd(),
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
