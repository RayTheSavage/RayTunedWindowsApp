namespace RayTuned.Core;

/// <summary>One table that differs between two ROMs. <see cref="CanCopy"/> is false when the layouts don't match.</summary>
public sealed record TableDifference(string Name, string? Category, bool IsSwitch, int CellsDifferent, int Cells, double Largest, string Units, bool CanCopy, string Note);

/// <summary>
/// Compares the open tune with another ROM table by table, in real units. Tables are matched by name, so two ROMs with
/// different calibration IDs (each read through its own definition) can still be compared.
/// </summary>
public static class RomCompare
{
    public static List<TableDifference> Differences(TuneDocument tune, TuneDocument other)
    {
        var list = new List<TableDifference>();
        foreach (var code in new[] { tune.Added, other.Added }.OfType<AddedCode>().DistinctBy(c => c.Name))
        {
            string With(TuneDocument d) => d.Added?.Name != code.Name ? "Off" : d.OnePhoneRpm ? "On (one launch rpm for all maps from a phone)" : d.PhoneRpm ? "On (launch rpm from a phone)" : "On";
            // Flex fuel is set in its window, not in tables, so it's said here.
            string On(TuneDocument d) => With(d) + (d.Added?.Name == code.Name && d.Flex is { } f ? $", with flex fuel ({f.Summary})" : "");
            if (On(tune) != On(other)) list.Add(new(code.Name, code.Folder, true, 1, 1, 0, "", false, $"{On(tune)} here, {On(other)} there"));
        }
        static string Light(TuneDocument d) => d.LightState switch { FeatureState.On => "On", FeatureState.Damaged => "Damaged", _ => "Off" };
        if (Light(tune) != Light(other)) list.Add(new((tune.Light ?? other.Light)!.Name, "", true, 1, 1, 0, "", false, $"{Light(tune)} here, {Light(other)} there"));
        static string Pops(TuneDocument d) => d.Pops == null ? "Off" : d.PopsNow?.ToString() ?? "Custom";
        if (Pops(tune) != Pops(other)) list.Add(new(PopsAndBangs.Name, "", true, 1, 1, 0, "", false, $"{Pops(tune)} here, {Pops(other)} there"));
        var theirs = other.Definition.Tables.GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First());
        foreach (var def in tune.Definition.Tables.GroupBy(t => t.Name).Select(g => g.First()))
        {
            if (!theirs.TryGetValue(def.Name, out var od)) continue;
            if (tune.IsSwitch(def))
            {
                if (!other.IsSwitch(od) || tune.Switch(def.Name) is not { } a || other.Switch(def.Name) is not { } b) continue;
                string na = Option(a, tune.Work), nb = Option(b, other.Work);
                if (na == nb) continue;
                list.Add(new(def.Name, def.Category, true, 1, 1, 0, "", a.Options.Any(o => o.Name == nb), $"{na} here, {nb} there"));
                continue;
            }
            if (other.IsSwitch(od) || tune.Table(def.Name) is not { } x || other.Table(def.Name) is not { } y) continue;
            if (x.Rows != y.Rows || x.Cols != y.Cols || x.Codec.Units != y.Codec.Units)
            {
                list.Add(new(def.Name, def.Category, false, x.Cells, x.Cells, 0, x.Codec.Units, false, $"Different size or units ({x.Rows}×{x.Cols} here, {y.Rows}×{y.Cols} there)"));
                continue;
            }
            double[] va = tune.Values(x), vb = other.Values(y);
            int n = 0;
            double largest = 0;
            for (int i = 0; i < va.Length; i++)
            {
                double d = va[i] - vb[i];
                if (va[i].Equals(vb[i]) || Math.Abs(d) < 1e-9) continue;
                n++;
                if (Math.Abs(d) > Math.Abs(largest)) largest = d;
            }
            if (n == 0) continue;
            bool axes = SameAxis(x.X, y.X, tune.Work, other.Work) && SameAxis(x.Y, y.Y, tune.Work, other.Work);
            list.Add(new(def.Name, def.Category, false, n, va.Length, largest, x.Codec.Units, axes, axes ? "" : "The axis values differ, so cells don't line up"));
        }
        return list;
    }

    private static string Option(SwitchTable s, byte[] rom) => s.Current(rom) is var i && i >= 0 ? s.Options[i].Name : "unknown";

    private static bool SameAxis(TableAxis? a, TableAxis? b, byte[] ra, byte[] rb) =>
        (a == null && b == null) || (a != null && b != null && a.Labels(ra).SequenceEqual(b.Labels(rb)));

    /// <summary>Copies one table's values from the other ROM into the tune, as one undoable edit.</summary>
    public static void CopyInto(TuneDocument tune, TuneDocument other, string name)
    {
        var def = tune.Definition.Tables.First(t => t.Name == name);
        if (tune.IsSwitch(def))
        {
            var a = tune.Switch(name)!;
            var want = Option(other.Switch(name)!, other.Work);
            int i = a.Options.FindIndex(o => o.Name == want);
            if (i < 0) throw new InvalidOperationException($"{name}: this ROM has no \"{want}\" option.");
            tune.SetSwitch(a, i);
            return;
        }
        var x = tune.Table(name)!;
        var y = other.Table(name)!;
        if (x.Rows != y.Rows || x.Cols != y.Cols || x.Codec.Units != y.Codec.Units || !SameAxis(x.X, y.X, tune.Work, other.Work) || !SameAxis(x.Y, y.Y, tune.Work, other.Work))
            throw new InvalidOperationException($"{name}: the two tables don't have the same layout, so the values can't be copied.");
        tune.SetValues(x, other.Values(y).Select((v, i) => (i, v)).ToList(), $"{name}: copied from {Path.GetFileName(other.FilePath)}");
    }
}
