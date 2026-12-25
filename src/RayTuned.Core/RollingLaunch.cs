namespace RayTuned.Core;

/// <summary>
/// Rolling launch: in gear, holding the cruise Cancel button with the pedal down holds the engine at the rpm it was at while
/// boost builds. It comes with launch control that builds boost, and flat-foot shift. Map switching has a rolling launch of its
/// own, because the two change the same places in the factory program.
///
/// Data/rolling-launch.json holds RayTuned's own code and the addresses. How it works and how it was tested is in
/// RayTuned-Notes, ecu-features/rolling-launch-and-buttons.md. It worked on one 2020 WRX on 2026-12-24.
/// </summary>
public sealed class RollingLaunch : LaunchCode
{
    public const string Unproven = "Rolling launch is on. It has run on one 2020 WRX so far, for one drive. " + Fault + " Have your backup ready.";
    public const string Broken = "This ROM has part of rolling launch in it, but not as RayTuned writes it. Don't write it to a car. Start again from a ROM without it.";
    public const string Category = "Rolling Launch";
    public const string BoostTable = "Rolling Launch Boost Target", TimeTable = "Rolling Launch Time Limit";
    private const string OwnScaling = "rolling launch|";

    public override string Name => "Rolling launch";
    public override string Folder => Category;
    public override string NotProven => Unproven;
    public override string NotWhole => Broken;
    protected override int LaunchAt => 4;

    /// <summary>The calibrations it has been worked out for.</summary>
    public static IReadOnlyList<RollingLaunch> All { get; } = Load<RollingLaunch>("rolling-launch.json");
    public static RollingLaunch? For(string? calId) => Pick(All, calId);
    public new static RollingLaunch? For(byte[] rom) => Pick(All, rom);

    public new static bool Adds(TableDef t) => t.Scaling?.StartsWith(OwnScaling, StringComparison.Ordinal) == true;

    protected override IReadOnlyList<Setting> Settings { get; } = new Setting[]
    {
        new(BoostTable, 22), new(TimeTable, 28), new("Rolling Launch Pedal", 36), new("Rolling Launch Lowest Speed", 37), new("Rolling Launch Top Speed", 38),
        new("Rolling Launch Lowest RPM", 24), new("Rolling Launch Highest RPM", 26),
        new(LaunchControl.FirstTable, 4), new("Launch Boost Target", 20), new("Launch and Flat-Foot Pedal", 32), new("Launch Top Speed", 33),
        new("Flat-Foot Shift RPM", 6), new("Flat-Foot Lowest Speed", 34),
        new("Launch Timing Pull per kPa", 39), new("Launch Timing Pull Limit", 40), new("Launch Lowest Timing", 41), new("Launch Timing Pull Time Limit", 18), new("Launch Lowest Coolant Temperature", 14),
    };

    public override ResolvedDefinition Extend(ResolvedDefinition def) => WithSettings(def, OwnScaling);
}
