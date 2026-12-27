using System.Security.Cryptography;

namespace RayTuned.Core;

/// <summary>
/// Pops and bangs in the 2015–2021 WRX and its relatives. After you lift, the ECU waits for Decel Fuel Cut
/// Delay before it cuts the fuel, and fires what's still injected with Base Timing (Pedal Released). A level makes the wait longer and the
/// timing so late that the mixture is still burning when it reaches the exhaust.
///
/// With cruise control on, the factory holds the fuel cut off for up to 18 seconds near the set speed. Late timing for that long would be
/// far too hot, so every level also sets Decel Fuel Cut Cruise Hold Time to 0. The fuel is then always cut when the wait is over.
///
/// The tables hold the same numbers in every calibration here with the same gearbox, and only their places differ. A CVT car's timing tables
/// have other engine speeds, 2,200 and then 5,200 rpm, so a level has to move those too: see <see cref="Swaps"/>.
/// </summary>
public sealed class WrxPops : PopsAndBangs
{
    public const string DelayTable = "Decel Fuel Cut Delay", HoldTable = "Decel Fuel Cut Cruise Hold Time", OpenTable = "Base Timing (Pedal Released, TGV Open)", ClosedTable = "Base Timing (Pedal Released, TGV Closed)";
    public override string Wear => "The catalytic converter, the turbo and the exhaust valves get much hotter. Loud and Extreme can ruin a catalytic converter and shoot flames, so keep away from people and dry grass.";

    /// <summary>Mild and Medium stay above the engine speeds of cruising on a highway. -25 degrees is the latest this ECU fires at.</summary>
    public static readonly IReadOnlyList<Setting> Set = new Setting[]
    {
        new(PopsLevel.Mild, 0.5, 3500, -5, 3600), new(PopsLevel.Medium, 1.0, 3500, -12, 3600), new(PopsLevel.Loud, 1.7, 3000, -18, 2800), new(PopsLevel.Extreme, 2.5, 2500, -25, 2400),
    };

    public override IReadOnlyList<Setting> Levels => Set;

    /// <summary>
    /// In a car with a CVT, nine of the sixteen rows in its timing tables lie on a straight line between their neighbors. A level swaps those
    /// for the rows from 2,400 to 5,600 rpm that manual cars have, and Off swaps them back. No other table uses these engine speeds, and the
    /// ECU gets the same timing at every engine speed until a level changes it.
    /// </summary>
    private bool Swaps => Automatic;
    /// <summary>Where the delay, the cruise hold time and the table for closed tumble valves are. The oldest calibration has only one timing table.</summary>
    private readonly int _delay, _hold;
    private readonly int? _closed;

    private WrxPops(int delay, int hold, int? closed, params string[] calIds) => (_delay, _hold, _closed, CalIds) = (delay, hold, closed, calIds);

    internal static IReadOnlyList<WrxPops> Cars { get; } = new WrxPops[]
    {
        new(0x259B8, 0x289DC, 0x11C98, "LF9G001T", "LF9G002T", "LF9G003T", "LF9K000E"),
        new(0x25758, 0x2877C, 0x11C98, "LF9D010h", "LF9D012h"),
        new(0x243CC, 0x273F0, 0x11C98, "LF9C001P", "LF9C100P", "LF9C101P", "LF9C102P"),
        new(0x2438C, 0x273B0, 0x11C98, "LF79100P", "LF79101P", "LF79103P"),
        new(0x23BCC, 0x26BF0, 0x11C98, "LF79002P"),
        new(0x1DE9C, 0x20EC0, 0x11B34, "LF75300S", "LF75300H", "LF75301K", "LF75400S", "LF75402S", "LF75403S", "LF75404S", "LF75402H", "LF75404H"),
        new(0x1D418, 0x2043C, null, "LF75200S"),
        new(0x259B8, 0x289DC, 0x11C98, "LF9G002S", "LF9K000D") { Automatic = true },
        new(0x25758, 0x2877C, 0x11C98, "LF9D030g") { Automatic = true },
        new(0x243CC, 0x273F0, 0x11C98, "LF9C200N", "LF9C200B") { Automatic = true },
        new(0x2438C, 0x273B0, 0x11C98, "LF79110N") { Automatic = true },
        new(0x236F4, 0x26718, 0x11BD8, "LF78200B") { Automatic = true },
        new(0x1DE9C, 0x20EC0, 0x11B34, "LF75500T", "LF75500A", "LF75500G") { Automatic = true },
    };

    // The same place in all of them: the table for open tumble valves, its engine speeds, and the switch that says the ECU uses it.
    private const int Open = 0x1061E, Speeds = 0x105DE, InUse = 0x1071E;
    /// <summary>The factory has the rows this changes once more, in Base Timing (EGR Off, TGV Open).</summary>
    private const int Twin = 0x1005C;
    private const int Row = 16, FirstRow = 7, FirstSpeed = 2400, Rows = 9, Changed = Rows * Row;
    /// <summary>Rpm / 50 and coolant + 50 °C, right before the delays.</summary>
    private static readonly byte[] DelayAxes = { 0, 10, 20, 30, 40, 50, 60, 70, 10, 30, 50, 70, 90, 110, 130, 150 };
    /// <summary>18 seconds, in steps of 10 ms.</summary>
    private static readonly byte[] FactoryHold = { 0x07, 0x08 };
    /// <summary>SHA-256 of the factory's first so many rows from 2,400 rpm up. The rows themselves aren't in here: they're read from the ROM.</summary>
    private static readonly Dictionary<int, string> FactoryRows = new()
    {
        [1] = "c2599a17afcb11cf4be0dc99ba1e9b2bae877b7b82e005f13fe0b0e757b35e95", [3] = "1b7966ba7775f23def12ed2c027ce7ad5133f350b55acb5d5172ab94721ef476", [Rows] = "a6c83e652817da6415185cf1983dbb956b7af192c456fa59c1a0e1d5c54992b2",
    };

    /// <summary>A CVT car's engine speeds from the factory, the ones a level keeps, and all of them with a level: the ones it keeps, and then the manual cars'.</summary>
    private static readonly int[] CvtSpeeds = { 400, 800, 1000, 1100, 1150, 1200, 1300, 1400, 1500, 1600, 1800, 2000, 2200, 5200, 5600, 6000 }, CvtKept = { 400, 800, 1000, 1100, 1200, 2000, 2200 },
        CvtLevelSpeeds = CvtKept.Concat(Enumerable.Range(0, Rows).Select(i => FirstSpeed + 400 * i)).ToArray();

    private int[] Tables => _closed is { } c ? new[] { Open, c } : new[] { Open };
    private IEnumerable<int> TimingTables => Tables.Select(t => t + FirstRow * Row);
    private static bool IsFactory(byte[] rom, int at, int rows) => rows == 0 || Convert.ToHexString(SHA256.HashData(rom.AsSpan(at, rows * Row))).Equals(FactoryRows[rows], StringComparison.OrdinalIgnoreCase);
    private static int FactoryRowsIn(Setting? s) => s == null ? Rows : (s.TimingFrom - FirstSpeed) / 400;

    /// <summary>The delays: 8 temperatures by 8 engine speeds, in steps of 10 ms. The factory has none when cold or under 1,500 rpm, and 0.05 s in the rest.</summary>
    private static byte[] Delays(Setting? s) => Enumerable.Range(0, 64).Select(i => (Cold: i / 8, Rpm: i % 8 * 500))
        .Select(c => s != null && c.Cold >= 6 && c.Rpm >= s.From ? (byte)Math.Round(s.Seconds * 100) : c.Cold < 3 || c.Rpm < 1500 ? (byte)0 : (byte)5).ToArray();

    public override PopsLevel? LevelIn(byte[] rom)
    {
        foreach (var level in Enum.GetValues<PopsLevel>())
        {
            var s = Of(level);
            int kept = FactoryRowsIn(s);
            if (rom.AsSpan(_delay, 64).SequenceEqual(Delays(s)) && rom.AsSpan(_hold, 2).SequenceEqual(s == null ? FactoryHold : new byte[2]) && (Swaps ? CvtTimingIs(rom, s)
                : TimingTables.All(t => IsFactory(rom, t, kept) && (s == null || rom.AsSpan(t + kept * Row, Changed - kept * Row).IndexOfAnyExcept(Raw(s)) < 0)))) return level;
        }
        return null;
    }

    private static byte Raw(Setting s) => unchecked((byte)(sbyte)(s.Timing * 2));

    // ------------------------------------------------------------ a CVT car's engine speeds

    /// <summary>Engine speeds as the ECU stores them. These are all whole.</summary>
    private static byte[] SpeedBytes(int[] speeds) => speeds.SelectMany(s => new[] { (byte)(s / 50), (byte)0 }).ToArray();
    private static bool HasSpeeds(byte[] rom, int[] speeds) => rom.AsSpan(Speeds, 32).SequenceEqual(SpeedBytes(speeds));
    /// <summary>The timing tables of this CVT car's ROM have the engine speeds of a level.</summary>
    public static bool HasLevelSpeeds(byte[] rom) => HasSpeeds(rom, CvtLevelSpeeds);
    public override bool MovesSpeeds => Swaps;
    public override int SpeedsIn(byte[] rom) => Swaps && HasLevelSpeeds(rom) ? 1 : 0;
    /// <summary>The engine speeds in this ROM, if it's one of the two sets there are, or null.</summary>
    private static int[]? CvtSpeedsIn(byte[] rom) => HasSpeeds(rom, CvtSpeeds) ? CvtSpeeds : HasSpeeds(rom, CvtLevelSpeeds) ? CvtLevelSpeeds : null;

    /// <summary>The same timing with rows at other engine speeds: what the ECU makes of <paramref name="rows"/> there, in the half degrees it's stored in.</summary>
    private static byte[] At(int[] speeds, ReadOnlySpan<byte> rows, int[] from)
    {
        var to = new byte[speeds.Length * Row];
        for (int y = 0; y < speeds.Length; y++)
        {
            int hi = Array.FindIndex(from, f => f >= speeds[y]);
            if (hi < 0) hi = from.Length - 1;
            int lo = hi == 0 || from[hi] <= speeds[y] ? hi : hi - 1;
            for (int x = 0; x < Row; x++)
            {
                double a = (sbyte)rows[lo * Row + x], b = (sbyte)rows[hi * Row + x];
                to[y * Row + x] = unchecked((byte)(sbyte)Math.Round(lo == hi ? a : a + (b - a) * (speeds[y] - from[lo]) / (from[hi] - from[lo]), MidpointRounding.AwayFromZero));
            }
        }
        return to;
    }

    /// <summary>The rows of one table that a level keeps.</summary>
    private static byte[] Kept(byte[] rom, int table, int[] speeds) => At(CvtKept, rom.AsSpan(table, 16 * Row), speeds);

    private bool CvtTimingIs(byte[] rom, Setting? s) => HasSpeeds(rom, s == null ? CvtSpeeds : CvtLevelSpeeds) && Tables.All(t => rom.AsSpan(t, 16 * Row).SequenceEqual(CvtTiming(rom, t, s)));

    /// <summary>One table at a level, or as the factory lays it out, with the timing under 2,400 rpm that this ROM has.</summary>
    private static byte[] CvtTiming(byte[] rom, int table, Setting? s)
    {
        var rows = At(s == null ? CvtSpeeds : CvtLevelSpeeds, Kept(rom, table, CvtSpeedsIn(rom)!), CvtKept);
        if (s != null) rows.AsSpan((FirstRow + FactoryRowsIn(s)) * Row).Fill(Raw(s));
        return rows;
    }

    public override byte[] ToCompare(byte[] rom, byte[] work)
    {
        if (!Swaps || rom.Length != work.Length || CvtSpeedsIn(rom) is not { } from || CvtSpeedsIn(work) is not { } want || from == want) return rom;
        var to = (byte[])rom.Clone();
        SpeedBytes(want).CopyTo(to, Speeds);
        foreach (int t in Tables) At(want, rom.AsSpan(t, 16 * Row), from).CopyTo(to, t);
        return to;
    }

    // ------------------------------------------------------------ setting a level

    /// <summary>The factory's rows, from whichever of these ROMs still has them somewhere, or null.</summary>
    private byte[]? Factory(params byte[][] roms)
    {
        foreach (var rom in roms)
            foreach (int at in TimingTables.Append(Twin))
                if (IsFactory(rom, at, Rows)) return rom[at..(at + Changed)];
        return null;
    }

    public override string? WhyNot(byte[] rom, byte[] stock)
    {
        bool speeds = Swaps ? CvtSpeedsIn(rom) != null : Enumerable.Range(0, Rows).All(i => ((rom[Speeds + 2 * (FirstRow + i)] << 8 | rom[Speeds + 2 * (FirstRow + i) + 1]) * 0.1953125) is var v && Math.Abs(v - (FirstSpeed + 400 * i)) < 1);
        if (!speeds || !rom.AsSpan(_delay - 16, 16).SequenceEqual(DelayAxes) || rom[InUse] != 1) return OtherAxes;
        if (Swaps) return HasSpeeds(rom, CvtLevelSpeeds) || Tables.All(t => rom.AsSpan(t, 16 * Row).SequenceEqual(CvtTiming(rom, t, null))) ? null
            : $"This tune has its own numbers in {OpenTable} or {ClosedTable}, in rows that a level needs for other engine speeds. Put both tables back to stock first.";
        return Factory(stock, rom) != null ? null : NoFactory;
    }

    public override byte[] With(byte[] rom, PopsLevel level, byte[] stock)
    {
        var to = (byte[])rom.Clone();
        var s = Of(level);
        Delays(s).CopyTo(to, _delay);
        if (s == null) FactoryHold.CopyTo(to, _hold); else to.AsSpan(_hold, 2).Clear();
        if (Swaps)
        {
            if (WhyNot(rom, stock) is { } no) throw new InvalidOperationException(no);
            SpeedBytes(s == null ? CvtSpeeds : CvtLevelSpeeds).CopyTo(to, Speeds);
            foreach (int t in Tables) CvtTiming(rom, t, s).CopyTo(to, t);
            return to;
        }
        var rows = Factory(stock, rom) ?? throw new InvalidOperationException(WhyNot(rom, stock));
        if (s != null) rows.AsSpan(FactoryRowsIn(s) * Row).Fill(Raw(s));
        foreach (int t in TimingTables) rows.CopyTo(to, t);
        return to;
    }
}
