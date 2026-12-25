namespace RayTuned.Core;

/// <summary>
/// Launch control on its own, with flat-foot shift if it's wanted. It's the smallest way to do it: two calls in the factory
/// limiter go through a few lines of ours, which tell the limiter the engine is turning faster than it is. It uses no memory,
/// and below 1,500 rpm it hands straight back to the factory code, so with the engine off it does nothing at all.
///
/// Data/launch-control.json holds RayTuned's own code and the addresses. How it works and how it was tested is in
/// RayTuned-Notes, ecu-features/launch-control.md. It has only run in an emulator.
/// </summary>
public sealed class LaunchControl : LaunchCode
{
    public const string Unproven = "Launch control is on. It has only run in an emulator, never in a real ECU. " + IfItFails;
    public const string Broken = "This ROM has part of launch control in it, but not as RayTuned writes it. Don't write it to a car. Start again from a ROM without it.";
    public const string Category = "Launch Control";
    /// <summary>The table to look at first once it's on.</summary>
    public const string FirstTable = "Launch RPM";
    private const string OwnScaling = "launch control|";

    public override string Name => "Launch control";
    public override string Folder => Category;
    public override string NotProven => Unproven;
    public override string NotWhole => Broken;
    protected override int LaunchAt => 0;

    /// <summary>The calibrations it has been worked out for.</summary>
    public static IReadOnlyList<LaunchControl> All { get; } = Load<LaunchControl>("launch-control.json");
    public static LaunchControl? For(string? calId) => Pick(All, calId);
    public new static LaunchControl? For(byte[] rom) => Pick(All, rom);

    public new static bool Adds(TableDef t) => t.Scaling?.StartsWith(OwnScaling, StringComparison.Ordinal) == true;

    protected override IReadOnlyList<Setting> Settings { get; } = new Setting[]
    {
        new(FirstTable, 0), new("Flat-Foot Shift RPM", 2), new("Launch and Flat-Foot Pedal", 4), new("Launch Top Speed", 5), new("Flat-Foot Lowest Speed", 6),
    };

    public override ResolvedDefinition Extend(ResolvedDefinition def) => WithSettings(def, OwnScaling);
}
