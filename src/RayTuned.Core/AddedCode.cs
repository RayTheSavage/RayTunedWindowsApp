using System.Text.Json;

namespace RayTuned.Core;

public enum FeatureState
{
    Off,
    On,
    /// <summary>Part of it is there, but it isn't all as RayTuned writes it, so it's left alone.</summary>
    Damaged,
}

/// <summary>
/// A feature that needs code of RayTuned's own in the ROM, with settings that show up as tables. They change the same
/// places in the factory program, so a ROM has one of them at most. It has to be worked out for each calibration. <see cref="DamLight"/> goes beside any of them.
/// </summary>
public abstract class AddedCode
{
    /// <summary>What a fault in the code could do. All of it goes straight back to the factory code while the engine is off, and that's when a car is written.</summary>
    private const string Fault = "If the added code has a fault, the engine may stall or not start. It sleeps while the engine is off, so you should still be able to write another ROM, but nobody has tried that.";

    /// <summary>The one calibration whose code has run on a car. All the others have only run in an emulator.</summary>
    internal const string OnACar = "LF9G002T";
    protected bool Driven => OnTheRoad && CalIds.Contains(OnACar);
    /// <summary>False for a BRZ, FR-S or 86: no boost to build, so there are no boost settings, no rolling launch and no tumble valve wires for an ethanol sensor.</summary>
    public bool Turbo { get; protected set; } = true;
    /// <summary>Whether the car a data file's entry is for has a turbo. All do that don't say otherwise.</summary>
    protected static bool TurboIn(JsonElement rom) => !rom.TryGetProperty("turbo", out var t) || t.GetBoolean();
    /// <summary>How far setting the launch rpm from a phone has got on a car. It needs a little more code than the feature by itself.</summary>
    public string PhoneTried => PhoneDriven ? "Setting the launch rpm from a phone has worked on one 2020 WRX." : $"{(Driven ? "With " + Name.ToLowerInvariant() : "In this ROM")}, setting the launch rpm from a phone has only run in an emulator, never in a real ECU.";
    /// <summary>Whether a phone has set the launch rpm on the car, in this feature.</summary>
    protected virtual bool PhoneDriven => false;
    /// <summary>Whether it has run on a car at all.</summary>
    protected virtual bool OnTheRoad => true;

    /// <summary>How far it has got on a car.</summary>
    public virtual string Tried => Driven ? $"{Name} has only run on one 2020 WRX so far."
        : OnTheRoad && Turbo ? $"{Name} has run on one 2020 WRX. In this ROM it has only run in an emulator, never in a real ECU."
        : "It has only run in an emulator, never in a real ECU.";

    /// <summary>What a fault could do, and what to have ready for it.</summary>
    public string IfItFails => IfThisFails(Driven);
    protected static string IfThisFails(bool driven) => Fault + (driven ? " Have your backup ready." : " Test it on a bench ECU first, and have your backup ready.");

    /// <summary>The factory program, which starts after the last table and ends at the first unused byte after it, and its fingerprint.</summary>
    protected (int Start, int End) Program { get; set; }
    protected string ProgramSha { get; set; } = "";
    /// <summary>The unused space it goes in: after the program, or before the tables in the 2015–2017 ROMs, which have none left after it.</summary>
    protected int Start { get; set; }
    protected int End { get; set; }
    protected int SettingsAt { get; set; }

    /// <summary>The calibrations it's for. Some have the same program, and differ only in their tables.</summary>
    public IReadOnlyList<string> CalIds { get; protected set; } = Array.Empty<string>();
    public abstract string Name { get; }
    /// <summary>The folder its settings are in.</summary>
    public abstract string Folder { get; }
    /// <summary>Said wherever a ROM with it is saved or written: how much it has been tried, and what a fault could do.</summary>
    public string NotProven => $"{Contents} on. {Tried} {IfItFails}";
    /// <summary>The same for what's in this ROM: a phone may set the launch rpm in it.</summary>
    public virtual string NotProvenIn(byte[] rom) => PhoneIn(rom) && Driven && !PhoneDriven ? $"{Contents} on. {Tried} {PhoneTried} {IfThisFails(false)}" : NotProven;
    /// <summary>What's in the ROM when it's on, up to the "is" or "are".</summary>
    protected virtual string Contents => Name + " is";
    /// <summary>Said when only part of it is in the ROM.</summary>
    public abstract string NotWhole { get; }

    /// <summary>Our code, the places in the factory program that lead to it, and its settings as they come.</summary>
    /// <param name="Phone">A phone may set the launch rpm.</param>
    /// <param name="Flex">With flex fuel, which only map switching can have.</param>
    protected sealed record Parts((int At, byte[] Bytes)[] Code, (int At, byte[] Factory, byte[] Ours)[] Calls, (int At, byte[] Bytes)[] Settings, bool Phone = false, bool Flex = false);

    protected Parts Plain { get; set; } = new(Array.Empty<(int, byte[])>(), Array.Empty<(int, byte[], byte[])>(), Array.Empty<(int, byte[])>());
    /// <summary>The same feature when a phone may set the launch rpm, or null if it can't have that. The settings that are tables are in the same places.</summary>
    protected Parts? WithAPhone { get; set; }
    /// <summary>That option as map switching first had it, with one number for all maps. Nothing is made with it any more, but a tune that has it is whole, and <see cref="WithPhone"/> brings it up to date.</summary>
    protected Parts? WithAPhoneBefore { get; set; }

    protected static int Hex(JsonElement e) => Convert.ToInt32(e.GetString(), 16);
    protected static byte[] Blob(JsonElement e) => Convert.FromHexString(e.GetString()!);
    protected static (int At, byte[] Bytes) Block(JsonElement e) => (Hex(e[0]), Blob(e[1]));
    protected static (int At, byte[] Factory, byte[] Ours)[] CallsIn(JsonElement e) => e.EnumerateArray().Select(c => (Hex(c[0]), Blob(c[1]), Blob(c[2]))).ToArray();

    /// <summary>Reads the parts from a data file, with a phone and without if it has both.</summary>
    protected void ReadParts(JsonElement rom, (int, byte[])[] settings)
    {
        Plain = ReadPart(rom, settings);
        WithAPhone = ReadPhone(rom, "phone", settings);
        WithAPhoneBefore = ReadPhone(rom, "phoneBefore", settings);
    }
    protected static Parts ReadPart(JsonElement e, (int, byte[])[] settings) => new(Blocks(e.GetProperty("code")), CallsIn(e.GetProperty("calls")), settings);
    protected static Parts? ReadPhone(JsonElement rom, string name, (int, byte[])[] settings) =>
        rom.TryGetProperty(name, out var e) ? ReadPart(e, settings.Append(Block(e.GetProperty("settings"))).ToArray()) with { Phone = true } : null;
    protected static (int At, byte[] Bytes)[] Blocks(JsonElement e) => e.EnumerateArray().Select(Block).ToArray();

    /// <summary>The parts to turn it on with in this ROM, with a phone or without.</summary>
    protected virtual Parts Which(byte[] rom, bool phone) => !phone ? Plain : WithAPhone ?? throw new InvalidOperationException($"A phone can't set the launch rpm of {Name.ToLowerInvariant()} in this ROM.");

    /// <summary>Whether it can come with a launch rpm that a phone sets.</summary>
    public bool CanHavePhone => WithAPhone != null;
    /// <summary>The launch rpms a phone can set. Our code ignores any other.</summary>
    public const double LowestPhoneRpm = 2000, HighestPhoneRpm = 6000;
    /// <summary>Whether a phone may set the launch rpm in this ROM.</summary>
    public bool PhoneIn(byte[] rom) => PartsIn(rom).Phone;
    /// <summary>Whether it's one number for all maps in this ROM, as it was at first.</summary>
    public bool OneForAllIn(byte[] rom) => WithAPhoneBefore is { } before && ReferenceEquals(PartsIn(rom), before);
    /// <summary>Which parts are in a ROM that has it. The last call tells whether a phone may set the launch rpm: it's the ECU's own list of what a phone can get at, and leads to ours. That's its logging list, and on a BRZ, FR-S or 86 the list of memory that can be read and written.</summary>
    protected virtual Parts PartsIn(byte[] rom) => new[] { WithAPhone, WithAPhoneBefore }.FirstOrDefault(p => p?.Calls[^1] is { } list && Has(rom, list.At, list.Ours)) ?? Plain;

    /// <summary>The ROM with that turned on or off, and everything the tuner has set left as it is. It has to be on in this ROM.</summary>
    public byte[] WithPhone(byte[] rom, bool on) => Rebuilt(rom, Which(rom, on));

    /// <summary>The ROM with it taken out and these parts put in, and everything the tuner has set left as it is.</summary>
    protected byte[] Rebuilt(byte[] rom, Parts parts)
    {
        var to = (byte[])rom.Clone();
        Write(to, TurnOff(rom));
        Write(to, TurnOn(to, parts));
        foreach (var (a, n) in TunerBytes(rom, parts)) Array.Copy(rom, a, to, a, n);
        return to;
    }

    /// <summary>A quick look: the factory code calls ours. <see cref="StateOf"/> checks all of it.</summary>
    public virtual bool Present(byte[] rom) => new[] { Plain, WithAPhone, WithAPhoneBefore }.Any(p => p?.Calls.Any(c => Has(rom, c.At, c.Ours)) == true);
    /// <summary>Why it can't be turned on in this ROM, or null if it can.</summary>
    public abstract string? WhyNot(byte[] rom);
    /// <summary>What to write to turn it on, with its settings as they come, and with the launch rpm from a phone if that's asked for.</summary>
    public List<(int Address, byte[] Bytes)> TurnOn(byte[] rom, bool phone = false) => TurnOn(rom, Which(rom, phone));
    protected abstract List<(int Address, byte[] Bytes)> TurnOn(byte[] rom, Parts parts);
    /// <summary>What to write to take it out.</summary>
    public abstract List<(int Address, byte[] Bytes)> TurnOff(byte[] rom);
    /// <summary>The bytes of <paramref name="rom"/> that are the tuner's to change, and that a ROM with these parts has too.</summary>
    protected virtual IEnumerable<(int Address, int Length)> TunerBytes(byte[] rom, Parts parts) => Plain.Settings.Select(s => (s.At, s.Bytes.Length));
    /// <summary>Which tables it adds to this ROM, when it can be more than one set. Tables made for one ROM go for any other with the same answer.</summary>
    public virtual string TablesIn(byte[] rom) => "";
    /// <summary>The definition with the tables it adds to this ROM, which has it.</summary>
    public abstract ResolvedDefinition Extend(ResolvedDefinition def, byte[] rom);
    /// <summary>
    /// A ROM without it, with its tables filled in as they come. Only for comparing tables with a tune that has it: the code
    /// isn't in there. A ROM that has them already is returned as it is.
    /// </summary>
    /// <param name="with">The tune it's compared with.</param>
    public abstract byte[] ToCompare(byte[] rom, byte[] with);

    /// <summary>The calibration of a whole ROM file, or null. A read that stopped early isn't the size its calibration has.</summary>
    internal static string? CalIdOf(byte[] rom) => RomLayout.For(rom) is { } size && size.CalId(rom) is { } id && CalFamily.For(id)?.Layout == size ? id : null;

    /// <summary>Everything there is for this ROM.</summary>
    public static IReadOnlyList<AddedCode> For(byte[] rom) => new AddedCode?[] { MapSwitching.For(rom), RollingLaunch.For(rom), LaunchControl.For(rom) }.OfType<AddedCode>().ToList();

    /// <summary>What's in this ROM, and whether all of it is.</summary>
    public static (AddedCode? Code, FeatureState State) In(byte[] rom)
    {
        var all = For(rom);
        if (all.FirstOrDefault(c => c.Present(rom)) is { } c) return (c, c.StateOf(rom));
        return all.FirstOrDefault(c => c.OtherVersion(rom)) is { } other ? (other, FeatureState.Damaged) : (null, FeatureState.Off);
    }

    /// <summary>All the places it changes are changed, but not to this version of it, and its space isn't empty: another version of RayTuned put it there.</summary>
    private bool OtherVersion(byte[] rom) => rom.AsSpan(Start, End - Start).IndexOfAnyExcept((byte)0xFF) >= 0 && Plain.Calls.All(c => !Has(rom, c.At, c.Factory));

    /// <summary>True for a table that's only there because one of them is on.</summary>
    public static bool Adds(TableDef t) => MapSwitching.Adds(t) || RollingLaunch.Adds(t) || LaunchControl.Adds(t);

    public FeatureState StateOf(byte[] rom)
    {
        if (!Present(rom)) return FeatureState.Off;
        // Take it out, put it back, and see whether the same code comes out. Only the settings and the tables themselves may differ.
        try { return Rebuilt(rom, PartsIn(rom)).AsSpan().SequenceEqual(rom) && SettingsFit(rom) ? FeatureState.On : FeatureState.Damaged; }
        catch (InvalidOperationException) { return FeatureState.Damaged; }
    }

    /// <summary>Whether the settings that aren't tables are ones RayTuned would write.</summary>
    protected virtual bool SettingsFit(byte[] rom) => true;

    public static void Write(byte[] rom, IEnumerable<(int Address, byte[] Bytes)> writes) { foreach (var (a, b) in writes) b.CopyTo(rom, a); }

    protected static bool Has(byte[] rom, int at, ReadOnlySpan<byte> bytes) => at >= 0 && at + bytes.Length <= rom.Length && rom.AsSpan(at, bytes.Length).SequenceEqual(bytes);

    /// <summary>What they all need: the factory program, and room for ours.</summary>
    protected string? NoRoom(byte[] rom, int from)
    {
        if (Present(rom)) return "It's already in this ROM.";
        if (InUse(rom, from, End) is { } used) return used;
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(DamLight.FactoryProgram(rom).AsSpan(Program.Start, Program.End - Program.Start))).Equals(ProgramSha, StringComparison.OrdinalIgnoreCase) ? null : NotFactory;
    }

    /// <summary>Why this space can't be used, or null if it's empty.</summary>
    protected static string? InUse(byte[] rom, int from, int to) => rom.AsSpan(from, to - from).IndexOfAnyExcept((byte)0xFF) < 0 ? null
        : "Something is already stored in the part of the ROM it needs. If this tune came from an older version of RayTuned, save it, open it again and then turn this on.";

    protected string NotFactory => $"The program in this ROM isn't the factory one, so another tool has changed more than its tables. {Name} is only safe on the factory program.";

    // ------------------------------------------------------------ the settings, as tables

    /// <summary>One setting: the table it shows up as, and where it is after <see cref="SettingsAt"/>. With more than one row it's one for each map, 16 bytes apart.</summary>
    protected sealed record Setting(string Name, int At, int Rows = 1, double? Max = null);

    protected abstract IReadOnlyList<Setting> Settings { get; }

    /// <summary>What to write to give this one the settings <paramref name="from"/> has in <paramref name="rom"/>, wherever both have the same one. Every map gets them.</summary>
    public List<(int Address, byte[] Bytes)> Carry(AddedCode from, byte[] rom)
    {
        var w = new List<(int, byte[])>();
        foreach (var s in Settings)
            if (from.Settings.FirstOrDefault(x => x.Name == s.Name) is { } old)
                for (int i = 0; i < s.Rows; i++) w.Add((SettingsAt + s.At + 16 * i, rom.AsSpan(from.SettingsAt + old.At, Meaning(s.Name, null).Scale.StorageType!.EndsWith("16") ? 2 : 1).ToArray()));
        return w;
    }

    /// <summary>The definition with the settings added as tables.</summary>
    protected ResolvedDefinition WithSettings(ResolvedDefinition def, string ownScaling, IReadOnlyList<Setting>? settings = null)
    {
        settings ??= Settings;
        var scalings = new Dictionary<string, Scaling>(def.Scalings);
        var tables = new List<TableDef>(def.Tables);
        bool maps = settings.Any(s => s.Rows > 1);
        foreach (var s in settings)
        {
            var (scale, description) = Meaning(s.Name, def);
            if (s.Max != null) scale = scale with { Max = s.Max };
            bool perMap = s.Rows > 1;
            var key = ownScaling + s.Name;
            scalings[key] = scale with { Name = key, Endian = "big" };
            tables.Add(new TableDef
            {
                Name = s.Name, Category = Folder, Level = 1, Scaling = key, Address = SettingsAt + s.At, Description = description + (maps && !perMap ? " The same on every map." : ""),
                Type = perMap ? "2D" : "1D", SizeY = perMap ? s.Rows : null, Stride = perMap ? 16 : null,
                Axes = perMap ? new() { new TableDef { Name = "Map number", Type = "Static Y Axis", StaticData = Enumerable.Range(1, s.Rows).Select(i => $"Map {i}").ToList() } } : new(),
            });
        }
        return new ResolvedDefinition { RomId = def.RomId, Scalings = scalings, Tables = tables, MissingIncludes = def.MissingIncludes, SourceFile = def.SourceFile, Format = def.Format };
    }

    /// <summary>How a setting reads and what it does. A setting means the same in all of them.</summary>
    private static (Scaling Scale, string Description) Meaning(string name, ResolvedDefinition? def)
    {
        // Boost reads the way the definition writes Target Boost, which the ECU stores the same way.
        Scaling? boost = null;
        def?.Scalings.TryGetValue(def.Tables.FirstOrDefault(t => t.Name == "Target Boost")?.Scaling ?? "", out boost);
        if (boost is not { StorageType: "uint16", ToExpr: not null, FromExpr: not null }) boost = new Scaling { Name = "", Units = "kPa abs", ToExpr = "(x+3404)/256", FromExpr = "x*256-3404", StorageType = "uint16", Step = 1 };
        bool us = boost.Units?.StartsWith("psi", StringComparison.OrdinalIgnoreCase) == true;
        double Kpa(double k) => us ? k * 0.1450377 - (boost.Units!.Contains("gauge") ? 101.325 * 0.1450377 : 0) : k;
        var pressure = boost with { Min = Kpa(100), Max = Kpa(200), Format = us ? "%0.1f" : "%0.0f" };
        var pedal = Scale("%", "x/2.56", "x*2.56", "uint8", 0, 20, 99, 5);
        Scaling Speed(double min, double max, double step) => Scale("km/h", "x", "x", "uint8", 0, min, max, step);
        Scaling Seconds(double min, double max, double step) => Scale("seconds", "x/100", "x*100", "uint16", 1, min, max, step);
        return name switch
        {
            LaunchControl.FirstTable => (Rpm(), "The engine speed launch control holds with the clutch in, the pedal down and the car stopped. Above the rev limit it's off."),
            "Launch Boost Target" => (pressure, "Launch control pulls timing to build boost until it gets here, then timing goes back to normal. It's a starting point: how much boost it really makes hasn't been tested."),
            "Launch Timing Pull per kPa" => (Scale("degrees", "x/32", "x*32", "uint8", 2, 0, 2, 0.125), "How much timing comes out for each kPa (0.145 psi) that boost is under the target. Rolling launch uses it too."),
            "Launch Timing Pull Limit" => (Scale("degrees", "x/2", "x*2", "uint8", 1, 0, 30, 1), "The most timing launch control and rolling launch may take out. 0 turns boost building off and keeps the rpm limit."),
            "Launch Lowest Timing" => (Scale("degrees", "x/2", "x*2", "int8", 1, -20, 20, 1), "Launch control and rolling launch never pull timing below this. Late timing is hard on the turbo and the catalytic converter."),
            "Launch and Flat-Foot Pedal" => (pedal, "The least accelerator pedal for launch control and flat-foot shift."),
            "Launch Top Speed" => (Speed(0, 20, 1), "Launch control works up to this speed."),
            "Flat-Foot Shift RPM" => (Rpm(12799), "The engine speed held when the clutch goes in while driving with the pedal down, so you can shift without lifting. Above the rev limit it's off, and 12,800 is how it's switched off."),
            "Flat-Foot Lowest Speed" => (Speed(10, 250, 5), "Flat-foot shift works from this speed up."),
            "Launch Timing Pull Time Limit" => (Seconds(1, 15, 1), "The longest launch control and rolling launch may pull timing at a stretch. After that it needs as long again to cool down. The rpm limit keeps working."),
            "Launch Lowest Coolant Temperature" => (us ? Scale("F", "x/409.6*1.8-40", "(x+40)/1.8*409.6", "uint16", 0, 104, 212, 5) : Scale("C", "x/409.6-40", "(x+40)*409.6", "uint16", 0, 40, 100, 5), "Launch control pulls no timing while the engine is colder than this, though the rpm limit still works. Rolling launch doesn't work at all below it."),
            RollingLaunch.BoostTable => (pressure, "Rolling launch pulls timing to build boost until it gets here, then timing goes back to normal. It's a starting point: how much boost it really makes hasn't been tested."),
            RollingLaunch.TimeTable => (Seconds(0, 10, 0.5), "The longest rolling launch holds the engine. After that full power comes back by itself, even with Cancel still held. 0 turns rolling launch off."),
            "Rolling Launch Pedal" => (pedal, "The least accelerator pedal for rolling launch. Lifting off below it ends the hold."),
            "Rolling Launch Lowest Speed" => (Speed(20, 250, 5), "Rolling launch works from this speed up."),
            "Rolling Launch Top Speed" => (Speed(20, 250, 5), "Rolling launch works up to this speed."),
            "Rolling Launch Lowest RPM" => (Rpm(), "Rolling launch can start from this engine speed up. It holds the speed the engine was at."),
            "Rolling Launch Highest RPM" => (Rpm(), "Rolling launch can start up to this engine speed. It does nothing at or above the rev limit."),
            "Number of Maps" => (Scale("", "x", "x", "uint8", 0, 1, 4, 1), "How many maps the Cancel button goes through."),
            MapSwitching.LastMapTable => (Scale("", "x", "x", "uint8", 0, 0, 1, 1), "1 starts the engine on the map used last. 0 always starts on map 1. If the ECU has lost its memory, as when the battery was off, it starts on map 1."),
            "Map Change Hold Time" => (Seconds(0.5, 5, 0.5), "How long to hold cruise Cancel for the next map. The car has to be stopped, with the engine running and your foot off the pedal."),
            _ => throw new ArgumentException(name),
        };
    }

    /// <summary>A scaling for one of the settings, which are all our own.</summary>
    protected static Scaling Scale(string units, string to, string from, string storage, int decimals, double min, double max, double step) =>
        new() { Name = "", Units = units, ToExpr = to, FromExpr = from, StorageType = storage, Format = $"%0.{decimals}f", Min = min, Max = max, Step = step };

    protected const double RpmPerCount = 0.1953125;
    public const double LowestLaunchRpm = 2000, HighestLaunchRpm = 9000;
    protected static Scaling Rpm(double max = HighestLaunchRpm) => Scale("rpm", "x*0.1953125", "x/0.1953125", "uint16", 0, LowestLaunchRpm, max, 50);
    protected static byte[] RpmBytes(double rpm) { var b = new byte[2]; System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)Math.Clamp(Math.Round(rpm / RpmPerCount), 0, 65535)); return b; }
}
