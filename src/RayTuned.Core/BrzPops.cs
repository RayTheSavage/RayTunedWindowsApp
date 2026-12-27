using System.Buffers.Binary;
using System.Security.Cryptography;

namespace RayTuned.Core;

/// <summary>
/// Pops and bangs in the 2013–2020 BRZ, FR-S and 86. After you lift, the ECU cuts the four cylinders one after another, at the times in the
/// Fuel Cut Cylinder Step Delay tables, and goes over to the timing in Base Timing Idle (Moving). A level makes all four wait longer from an
/// engine speed up, and gives the timing table columns at higher engine speeds with late timing. The factory's table ends at 1,800 or 2,000 rpm
/// and its first columns are all the same, so three of those can go.
///
/// The ECU takes half a second to go over to that timing, except above an engine speed that the factory set to 10,000 rpm. A level sets it to
/// just under its own, so the change comes at once.
///
/// With cruise control on, the factory waits 5 seconds with the fuel cut, and with a catalytic converter over 800 °C, from 2017 on, up to 100.
/// Late timing for that long would be far too hot, so every level turns both waits off.
///
/// The factory's numbers are the same in every calibration with the same gearbox, but for a few delays in the manuals before 2017. Only their places differ.
/// </summary>
public sealed class BrzPops : PopsAndBangs
{
    /// <summary>The first of the delay tables: gear 1 to 4, and "5-6 / (AT)", which an automatic has too.</summary>
    public const string DelayTable = "Fuel Cut Cylinder Step Delay Gear ", TimingTable = "Base Timing Idle (Moving, MT)", AutomaticTimingTable = "Base Timing Idle (Moving)", HotTable = "Fuel Cut Hold (Hot Catalyst) Temperature";
    public override string Wear => "The catalytic converter and the exhaust valves get much hotter. Loud and Extreme can ruin a catalytic converter and shoot flames, so keep away from people and dry grass.";

    /// <summary>Mild and Medium stay above the engine speeds of cruising on a highway. -20 degrees is the latest these tables can hold.</summary>
    public static readonly IReadOnlyList<Setting> Set = new Setting[]
    {
        new(PopsLevel.Mild, 0.5, 4000, -5, 4000), new(PopsLevel.Medium, 1.0, 4000, -10, 4000), new(PopsLevel.Loud, 1.7, 3000, -15, 3000), new(PopsLevel.Extreme, 2.5, 3000, -20, 3000),
    };
    public override IReadOnlyList<Setting> Levels => Set;

    // Where the timing, the first delays, the two engine speeds, the wait with cruise control, the hot catalyst and the delays' engine speeds are.
    private readonly int _timing, _delay, _atOnce, _cruise, _bands;
    private readonly int? _hot;

    private BrzPops(int timing, int delay, int atOnce, int cruise, int? hot, int bands, params string[] calIds) => (_timing, _delay, _atOnce, _cruise, _hot, _bands, CalIds) = (timing, delay, atOnce, cruise, hot, bands, calIds);

    internal static IReadOnlyList<BrzPops> Cars { get; } = new BrzPops[]
    {
        new(0x117CD4, 0x1158FC, 0x11617C, 0x1029F6, null, 0x10E5B0, "ZA1JB01C"),
        new(0x118EFC, 0x116B24, 0x1173A4, 0x102A1C, null, 0x10F518, "ZA1JD00C"),
        new(0x118F34, 0x116B5C, 0x1173DC, 0x102A1C, null, 0x10F52C, "ZA1JF40C"),
        new(0x11D5B0, 0x11AD68, 0x11B7CC, 0x103172, 0x111928, 0x111948, "ZA1JK00C"),
        new(0x11DEA8, 0x11B4EC, 0x11C0DC, 0x103176, 0x111F1C, 0x111F3C, "ZA1JN10C"),
        new(0x11E078, 0x11B6BC, 0x11C2AC, 0x103176, 0x1120EC, 0x11210C, "ZA1JN20C"),
        new(0x11E018, 0x11B65C, 0x11C24C, 0x10318A, 0x11208C, 0x1120AC, "ZA1JS10C"),
        new(0x11E170, 0x11B7B4, 0x11C3A4, 0x10318A, 0x112020, 0x112040, "ZA1JV00C"),
        new(0x116AB4, 0x11586C, 0x11613C, 0x1029F6, null, 0x10E4F4, "ZA1JB01D") { Automatic = true },
        new(0x117DA0, 0x116B58, 0x117428, 0x102A1C, null, 0x10F520, "ZA1JF00D") { Automatic = true },
        new(0x11CB58, 0x11B554, 0x11C1AC, 0x103156, 0x111D34, 0x111D54, "ZA1JV01D") { Automatic = true },
    };

    /// <summary>SHA-256 of the factory's delays in the first so many bands of engine speed. The delays themselves aren't in here: they're read from the ROM. The manuals before 2017 have a few other ones.</summary>
    private static readonly Dictionary<int, string>
        ManualDelays = new() { [2] = "e0c30b2305f97593af463393d8947032b67a09307e88c449d4d74a0896e163f1", [3] = "1a2a01299b082170c3d1a8bc1b443360e23fea2df7634db5478e4ed28e82ae97", [6] = "de8d996d7a2215e7653da28d477e501a7e469cc92b282a1d1b4c690f9ac5d73d" },
        EarlyManualDelays = new() { [2] = "c526add8c4ae239d96b17c250a32a494e299214208f461a4ca8ae273e3a77c13", [3] = "1cc48500c6be7d48dbce20b04b5b8414e746a6f995ddc178b1448accb4eac465", [6] = "a0b764d339728e193058153db5c87fce9e037e9b29a38c2321daa225a8fdb8ba" },
        AutomaticDelays = new() { [2] = "4a75b3717f66cec0ad68b98cd8dabf7c764a758e5473f6494a4cc9f7289c3828", [3] = "21b82a381d6968556fd9de8d0551ce3aca0124815052b216519a53724fd354d3", [6] = "9982b3e25f70950d828beadd556a78abaf2fad767416024517f8f6f985a17426" };
    private Dictionary<int, string> FactoryDelays => Automatic ? AutomaticDelays : _hot == null ? EarlyManualDelays : ManualDelays;

    private const int Gears = 5, NextGear = 0x58, Bands = 6, Band = 8, StepMs = 8;
    private const float FactoryAtOnce = 10000, FactoryHot = 800, NeverHot = 2000;
    private static readonly byte[] FactoryCruise = { 0x02, 0x71 };
    private static readonly int[] ManualSpeeds = { 550, 600, 700, 750, 800, 1300, 1400, 1500, 1600, 1800 }, AutomaticSpeeds = { 400, 600, 800, 1000, 1200, 1400, 1600, 1800, 2000 };
    private static readonly int[] ManualBands = { 1800, 2800, 3500, 5000, 6000 }, AutomaticBands = { 2000, 3000, 4000, 5000, 6000 };
    /// <summary>How many of the first columns a level takes away.</summary>
    private const int Spare = 3;

    private int[] FactorySpeeds => Automatic ? AutomaticSpeeds : ManualSpeeds;
    private int Columns => FactorySpeeds.Length;
    /// <summary>A manual has a row for a cool engine and one for a warm one. A level only changes the warm one.</summary>
    private int Rows => Automatic ? 1 : 2;
    /// <summary>The engine speeds are right before the timing, and in a manual the two temperatures are in between.</summary>
    private int Speeds => _timing - 4 * (Automatic ? 9 : 12);

    private static byte[] Floats(params float[] v) { var b = new byte[4 * v.Length]; for (int i = 0; i < v.Length; i++) BinaryPrimitives.WriteSingleBigEndian(b.AsSpan(4 * i), v[i]); return b; }
    private static bool Holds(byte[] rom, int at, params float[] v) => rom.AsSpan(at, 4 * v.Length).SequenceEqual(Floats(v));
    private static float[] Rpm(int[] speeds) => speeds.Select(s => (float)s).ToArray();

    // ------------------------------------------------------------ the timing

    private const int Under = 300, Over = 1000;
    private int[] SpeedsOf(Setting? s) => s == null ? FactorySpeeds : FactorySpeeds.Skip(Spare).Concat(new[] { s.TimingFrom - Under, s.TimingFrom, s.TimingFrom + Over }).ToArray();
    /// <summary>The levels whose engine speeds this ROM has, any one of them, null in it for the factory's, or nothing if it has others.</summary>
    private (bool Known, Setting? Level) LayoutIn(byte[] rom)
    {
        foreach (var s in Set.Cast<Setting?>().Prepend(null)) if (Holds(rom, Speeds, Rpm(SpeedsOf(s)))) return (true, s);
        return (false, null);
    }
    public override bool MovesSpeeds => true;
    public override int SpeedsIn(byte[] rom) => LayoutIn(rom).Level?.TimingFrom ?? 0;

    private static byte Raw(Setting s) => (byte)Math.Round((s.Timing + 20) / 0.3515625);

    /// <summary>One row at other engine speeds: what the ECU makes of it there, in the steps it's stored in.</summary>
    private static byte[] At(int[] speeds, ReadOnlySpan<byte> row, int[] from)
    {
        var to = new byte[speeds.Length];
        for (int x = 0; x < to.Length; x++)
        {
            int hi = Array.FindIndex(from, f => f >= speeds[x]);
            if (hi < 0) hi = from.Length - 1;
            int lo = hi == 0 || from[hi] <= speeds[x] ? hi : hi - 1;
            to[x] = lo == hi ? row[lo] : (byte)Math.Round(row[lo] + (row[hi] - row[lo]) * (double)(speeds[x] - from[lo]) / (from[hi] - from[lo]), MidpointRounding.AwayFromZero);
        }
        return to;
    }

    /// <summary>The timing at a level, or as the factory lays it out, with what this ROM has at the engine speeds that never go.</summary>
    private byte[] Timing(byte[] rom, Setting? s)
    {
        int first = LayoutIn(rom).Level == null ? Spare : 0, kept = Columns - Spare;
        var to = new byte[Rows * Columns];
        for (int y = 0; y < Rows; y++)
        {
            var row = to.AsSpan(y * Columns, Columns);
            var now = rom.AsSpan(_timing + y * Columns + first, kept);
            if (s == null) { row[..Spare].Fill(now[0]); now.CopyTo(row[Spare..]); continue; }
            now.CopyTo(row);
            row[kept..].Fill(now[^1]);
            if (y == Rows - 1) row[(kept + 1)..].Fill(Raw(s));
        }
        return to;
    }
    private bool TimingIs(byte[] rom, Setting? s) => Holds(rom, Speeds, Rpm(SpeedsOf(s))) && rom.AsSpan(_timing, Rows * Columns).SequenceEqual(Timing(rom, s));

    public override byte[] ToCompare(byte[] rom, byte[] work)
    {
        if (rom.Length != work.Length || LayoutIn(rom) is not (true, var from) || LayoutIn(work) is not (true, var want) || from?.TimingFrom == want?.TimingFrom) return rom;
        var to = (byte[])rom.Clone();
        Floats(Rpm(SpeedsOf(want))).CopyTo(to, Speeds);
        for (int y = 0; y < Rows; y++) At(SpeedsOf(want), rom.AsSpan(_timing + y * Columns, Columns), SpeedsOf(from)).CopyTo(to, _timing + y * Columns);
        return to;
    }

    // ------------------------------------------------------------ the delays

    /// <summary>How many bands of engine speed keep the factory's delays: the ones that end by the engine speed it pops from.</summary>
    private int KeptBands(Setting? s) => s == null ? Bands : (Automatic ? AutomaticBands : ManualBands).Count(b => b <= s.From);

    private byte[] DelaysIn(byte[] rom, int bands) => Enumerable.Range(0, Gears).SelectMany(g => rom[(_delay + g * NextGear)..(_delay + g * NextGear + bands * Band)]).ToArray();
    private bool FactoryIn(byte[] rom, int bands) => Convert.ToHexString(SHA256.HashData(DelaysIn(rom, bands))).Equals(FactoryDelays[bands], StringComparison.OrdinalIgnoreCase);

    private static byte[] Step(Setting s) { int n = (int)Math.Round(s.Seconds * 1000 / StepMs, MidpointRounding.ToEven); return new[] { (byte)(n >> 8), (byte)n }; }
    private bool DelaysAre(byte[] rom, Setting? s)
    {
        int kept = KeptBands(s);
        if (!FactoryIn(rom, kept)) return false;
        for (int g = 0; g < Gears; g++)
            for (int at = kept * Band; at < Bands * Band; at += 2)
                if (!rom.AsSpan(_delay + g * NextGear + at, 2).SequenceEqual(Step(s!))) return false;
        return true;
    }

    // ------------------------------------------------------------ setting a level

    private bool WaitsAre(byte[] rom, Setting? s)
    {
        float atOnce = s == null ? FactoryAtOnce : s.TimingFrom - Under;
        return Holds(rom, _atOnce, atOnce, atOnce) && rom.AsSpan(_cruise, 2).SequenceEqual(s == null ? FactoryCruise : new byte[2]) && (_hot is not { } hot || Holds(rom, hot, s == null ? FactoryHot : NeverHot));
    }

    public override PopsLevel? LevelIn(byte[] rom)
    {
        foreach (var level in Enum.GetValues<PopsLevel>())
            if (Of(level) is var s && TimingIs(rom, s) && DelaysAre(rom, s) && WaitsAre(rom, s)) return level;
        return null;
    }

    public override string? WhyNot(byte[] rom, byte[] stock)
    {
        if (LayoutIn(rom) is not (true, var now) || !Holds(rom, _bands, Rpm(Automatic ? AutomaticBands : ManualBands))) return OtherAxes;
        if (now == null && !TimingIs(rom, null)) return $"This tune has its own numbers in {(Automatic ? AutomaticTimingTable : TimingTable)}, in columns that a level needs for other engine speeds. Put that table back to stock first.";
        return FactoryIn(stock, Bands) || FactoryIn(rom, Bands) ? null : NoFactory;
    }

    public override byte[] With(byte[] rom, PopsLevel level, byte[] stock)
    {
        if (WhyNot(rom, stock) is { } no) throw new InvalidOperationException(no);
        var to = (byte[])rom.Clone();
        var s = Of(level);
        var from = FactoryIn(stock, Bands) ? stock : rom;
        for (int g = 0; g < Gears; g++)
        {
            int at = _delay + g * NextGear;
            from.AsSpan(at, Bands * Band).CopyTo(to.AsSpan(at));
            if (s != null) for (int i = KeptBands(s) * Band; i < Bands * Band; i += 2) Step(s).CopyTo(to, at + i);
        }
        Floats(Rpm(SpeedsOf(s))).CopyTo(to, Speeds);
        Timing(rom, s).CopyTo(to, _timing);
        float atOnce = s == null ? FactoryAtOnce : s.TimingFrom - Under;
        Floats(atOnce, atOnce).CopyTo(to, _atOnce);
        (s == null ? FactoryCruise : new byte[2]).CopyTo(to, _cruise);
        if (_hot is { } hot) Floats(s == null ? FactoryHot : NeverHot).CopyTo(to, hot);
        return to;
    }
}
