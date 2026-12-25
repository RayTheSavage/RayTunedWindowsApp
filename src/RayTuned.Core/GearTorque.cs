using System.Buffers.Binary;

namespace RayTuned.Core;

/// <summary>
/// Boost by gear, with a table the factory left in the 2015–2021 WRX: the most torque a manual car may ask for in each gear. The ECU looks
/// up its boost target and wastegate duty with the torque it's asking for, so a gear that gets less torque gets less boost. The factory
/// has 350 Nm in every gear, which changes nothing. Jengacat's definitions have the table since December 2026. For older ones it's found in
/// the ROM and added under the same name.
/// </summary>
public static class GearTorque
{
    public const string Name = "Boost by gear", Table = "Transmission Torque Limit by Gear (Manual)";
    /// <summary>
    /// The rows. The first counts while the car stands still or is only just moving. The ECU has an eighth, for a 7th gear these cars don't have.
    /// The definitions number them 0 to 7; here they always have these names, and the eighth is left out.
    /// </summary>
    public static readonly IReadOnlyList<string> Rows = new[] { "Stopped", "1st", "2nd", "3rd", "4th", "5th", "6th" };
    /// <summary>The table next to it, which the definitions do have. It gives the units and the folder.</summary>
    private const string Neighbor = "Maximum Torque (DAM)";
    private const int Cells = 8;
    private const string OwnScaling = "RayTuned gear torque limit";
    /// <summary>The 2015–2021 WRX. The code that uses the table was read in these. Newer cars may have it too, but nobody has looked.</summary>
    private static readonly string[] Known = { "LF7", "LF9" };

    /// <summary>
    /// Where the table is, or null if this ROM hasn't got it. The main program and the torque monitor each have a pointer to it, and to its
    /// gears, 0 to 7, right behind it. They read the same table, so there's no Monitor copy to keep the same.
    /// </summary>
    public static int? Find(byte[] rom)
    {
        var found = new Dictionary<int, int>();
        ReadOnlySpan<byte> gears = stackalloc byte[] { 0, 1, 2, 3, 4, 5, 6, 7 };
        for (int i = 0; i + 12 <= rom.Length; i += 4)
        {
            if (rom[i] != Cells || rom[i + 1] != 0 || rom[i + 2] != 0 || rom[i + 3] != 0) continue;
            uint axis = BinaryPrimitives.ReadUInt32BigEndian(rom.AsSpan(i + 4)), data = BinaryPrimitives.ReadUInt32BigEndian(rom.AsSpan(i + 8));
            if (axis < rom.Length - Cells && axis == data + 2 * Cells && rom.AsSpan((int)axis, Cells).SequenceEqual(gears)) found[(int)data] = found.GetValueOrDefault((int)data) + 1;
        }
        var both = found.Where(f => f.Value == 2).ToList();
        return both.Count == 1 ? both[0].Key : null;
    }

    /// <summary>The definition with the table in it once, its gears by name, and what the table is called. The same definition and null if the ROM hasn't got it, or the car isn't a manual 2015–2021 WRX: the ECU only uses it with a manual gearbox.</summary>
    public static (ResolvedDefinition Definition, string? Table) AddTo(ResolvedDefinition def, byte[] rom)
    {
        if (def.IsForTunerRom || !Known.Any(k => def.RomId.InternalIdString?.StartsWith(k, StringComparison.Ordinal) == true)) return (def, null);
        if (def.RomId.Transmission?.Trim().EndsWith("MT", StringComparison.OrdinalIgnoreCase) != true) return (def, null);
        if (def.Tables.FirstOrDefault(t => t.Name == Neighbor) is not { } beside || Find(rom) is not { } at) return (def, null);
        // If the definition has it, this takes its place: same bytes, but with names for the gears.
        var others = def.Tables.Where(t => t.Name != Table && t.Address != at);
        def.Scalings.TryGetValue(beside.Scaling ?? "", out var scale);
        // The ECU stores torque as (Nm + 200) x 80. If the definition reads it some other way than Nm or lb-ft, Nm is used.
        if (scale is not { StorageType: "uint16", ToExpr: not null, FromExpr: not null } || Nm(new ScalingExpr(scale.ToExpr).Eval(Raw(350)), scale.Units) is not (> 349 and < 351))
            scale = new Scaling { Name = "", Units = "Nm", ToExpr = "x/80-200", FromExpr = "(x+200)*80", Format = "%0.0f", StorageType = "uint16", Endian = "big" };
        double Shown(double nm) => Math.Round(new ScalingExpr(scale.ToExpr!).Eval(Raw(nm)));
        var scalings = new Dictionary<string, Scaling>(def.Scalings) { [OwnScaling] = scale with { Name = OwnScaling, Min = Shown(100), Max = Shown(600), Step = 5 } };
        var tables = others.Append(
            new()
            {
                Name = Table, Category = beside.Category, Level = 1, Type = "2D", Scaling = OwnScaling, Address = at,
                Description = "Boost by gear. The most torque the ECU may ask for in each gear. It looks up its boost target with that torque, so a lower number means less boost in that gear, and a little less throttle. "
                    + "The factory has the same number in every gear, as high as the car ever asks for. If you raise the other torque limits past it, raise it too. Stopped also counts while you pull away, and for a launch. Manual cars only. There's no Monitor copy to match.",
                Axes = new() { new TableDef { Name = "Gear", Type = "Static Y Axis", StaticData = Rows.ToList() } },
            }).ToList();
        return (new ResolvedDefinition { RomId = def.RomId, Scalings = scalings, Tables = tables, MissingIncludes = def.MissingIncludes, SourceFile = def.SourceFile, Format = def.Format }, Table);
    }

    private static double Raw(double nm) => (nm + 200) * 80;

    private static double? Nm(double v, string? units) =>
        units == null ? null : units.StartsWith("Nm", StringComparison.OrdinalIgnoreCase) || units.StartsWith("N·m", StringComparison.OrdinalIgnoreCase) ? v
        : units.StartsWith("ft", StringComparison.OrdinalIgnoreCase) || units.StartsWith("lb", StringComparison.OrdinalIgnoreCase) ? v / 0.7375621 : null;

    /// <summary>What the Target Boost table of one map asks for with this much torque, at each engine speed it has a row for. Null if it can't be told.</summary>
    public static IReadOnlyList<(double Rpm, double Boost)>? BoostWith(TuneDocument doc, double torque, int map = 1)
    {
        if (doc.GearLimits is not { } limits || doc.Table(MapSwitching.NameIn("Target Boost", map)) is not { X: { } x, Y: { } y } t) return null;
        if (CellTracking.Classify(y) != AxisKind.Rpm || x.Units != limits.Codec.Units || x.Values(doc.Work) is not { } torques || y.Values(doc.Work) is not { } rpm) return null;
        var v = doc.Values(t);
        return rpm.Select((r, row) => (r, TuneChecks.At(torques, Enumerable.Range(0, t.Cols).Select(c => v[t.Index(row, c)]).ToArray(), torque))).ToList();
    }
}
