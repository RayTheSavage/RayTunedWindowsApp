namespace RayTuned.Core;

/// <summary>How much of it. Off is the factory's own numbers.</summary>
public enum PopsLevel { Off, Mild, Medium, Loud, Extreme }

/// <summary>
/// Pops and bangs, with tables the factory left in the ECU, so no code is added. A level keeps the fuel on for longer after you lift, and
/// fires it so late that the mixture is still burning when it reaches the exhaust. Which tables that takes depends on the ECU:
/// <see cref="WrxPops"/> or <see cref="BrzPops"/>.
///
/// How it works and how it was tested is in RayTuned-Notes, ecu-features/pops-and-bangs.md. It has only run in an emulator.
/// </summary>
public abstract class PopsAndBangs
{
    public const string Name = "Pops and bangs";
    public const string Tried = "It has only run in an emulator, never on a car, so nobody has heard the levels yet.";
    protected const string OtherAxes = "The tables it uses have other axes in this ROM than the factory's, or are turned off, so the levels don't fit it.";
    protected const string NoFactory = "RayTuned can't find the factory numbers to go back to. Open the factory ROM of this calibration once, so RayTuned keeps a copy, and then this tune again.";

    /// <summary>What one level sets.</summary>
    /// <param name="Seconds">The longest the fuel stays on after a lift, with a warm engine.</param>
    /// <param name="From">The engine speed from which it pops.</param>
    /// <param name="Timing">What it's fired at, in degrees before top dead center.</param>
    /// <param name="TimingFrom">The first engine speed in the timing table that has it. Just under it, the timing goes over to the factory's.</param>
    public sealed record Setting(PopsLevel Level, double Seconds, int From, int Timing, int TimingFrom);

    public abstract IReadOnlyList<Setting> Levels { get; }
    public IReadOnlyList<string> CalIds { get; protected init; } = Array.Empty<string>();
    /// <summary>The car has a CVT or an automatic.</summary>
    public bool Automatic { get; protected init; }
    /// <summary>What it does to the engine and the exhaust.</summary>
    public abstract string Wear { get; }

    public static IReadOnlyList<PopsAndBangs> All { get; } = WrxPops.Cars.Concat<PopsAndBangs>(BrzPops.Cars).ToList();
    public static PopsAndBangs? For(string? calId) => All.FirstOrDefault(p => p.CalIds.Contains(calId?.Trim()));
    public static PopsAndBangs? For(byte[] rom) => For(AddedCode.CalIdOf(rom));

    protected Setting? Of(PopsLevel level) => Levels.FirstOrDefault(s => s.Level == level);

    /// <summary>The level in this ROM, or null if someone has put other numbers in these tables.</summary>
    public abstract PopsLevel? LevelIn(byte[] rom);

    /// <summary>Why the level can't be changed in this ROM, or null if it can.</summary>
    /// <param name="stock">The factory ROM it's built on, or the ROM as it was opened if that isn't known.</param>
    public abstract string? WhyNot(byte[] rom, byte[] stock);

    /// <summary>The ROM with this level, and everything else as it is. <see cref="WhyNot"/> has to be asked first.</summary>
    public abstract byte[] With(byte[] rom, PopsLevel level, byte[] stock);

    /// <summary>A level moves rows or columns of a timing table to other engine speeds in this car.</summary>
    public virtual bool MovesSpeeds => false;
    /// <summary>Which engine speeds the timing tables of this ROM have. 0 is the factory's.</summary>
    public virtual int SpeedsIn(byte[] rom) => 0;

    /// <summary>
    /// <paramref name="rom"/> with its timing at the engine speeds <paramref name="work"/> has, so the cells of the two line up. The same array
    /// if they do already, as they always do in a manual WRX.
    /// </summary>
    public virtual byte[] ToCompare(byte[] rom, byte[] work) => rom;

    /// <summary>Said wherever a tune with it is saved or written.</summary>
    public string About(PopsLevel level) => $"{Name} is set to {level}. {Wear} {Tried}";
}
