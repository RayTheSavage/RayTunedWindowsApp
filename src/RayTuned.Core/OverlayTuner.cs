namespace RayTuned.Core;

/// <summary>
/// The one entry point the on-table auto-tune overlay uses to turn a log into per-cell suggestions, so there is
/// a single path instead of a separate "MAF scaling" flow and a separate "auto-tune a table" flow. It picks the
/// right tuner for the open table:
///   • a 1-D MAF-voltage scaling curve → <see cref="MafTuner"/> (correction factors pooled onto voltage breakpoints);
///   • any other fuel/airflow map (RPM × load/MAP) → <see cref="FuelTableTuner"/> (cell-by-cell).
/// Both return <see cref="CellChange"/>s (current → suggested, with the backing sample count), confidence-weighted
/// by sample count and capped per pass, which the overlay shades on the grid and the owner applies.
/// </summary>
public static class OverlayTuner
{
    /// <summary>True when <paramref name="t"/> looks like a MAF-sensor scaling curve: a 1-D table whose single
    /// axis is a voltage and whose name/axis mentions the MAF / mass airflow.</summary>
    public static bool IsMafVoltageTable(RomTable t)
    {
        if (t.Rows <= 1 && t.Cols <= 1) return false;
        if (t.Rows > 1 && t.Cols > 1) return false; // 2-D map, not a curve
        var axis = t.Cols == 1 ? (t.Y ?? t.X) : (t.X ?? t.Y);
        string units = (axis?.Units ?? "").Trim().ToLowerInvariant();
        string text = ((axis?.Name ?? "") + " " + (t.Def.Name ?? "")).ToLowerInvariant();
        bool voltage = units is "v" or "volt" or "volts" || units.Contains("volt");
        bool maf = text.Contains("maf") || text.Contains("mass air") || text.Contains("airflow") || text.Contains("air flow");
        return voltage && maf;
    }

    /// <summary>Per-cell suggestions for the open table from a log. <paramref name="current"/> is the table's
    /// values (row-major); <paramref name="rom"/> supplies the axis breakpoints.</summary>
    public static IReadOnlyList<CellChange> Suggest(RomTable table, byte[] rom, LoggedData log, double[] current, MafTuneOptions? options = null)
    {
        if (IsMafVoltageTable(table))
        {
            bool column = table.Cols == 1;
            var axis = column ? (table.Y ?? table.X) : (table.X ?? table.Y);
            int n = column ? table.Rows : table.Cols;
            double[] volts = axis?.Values(rom) ?? Enumerable.Range(0, n).Select(i => (double)i).ToArray();

            var obs = MafTuner.Observe(log, options);
            var sug = MafTuner.Suggest(volts, current, obs, options);
            var list = new List<CellChange>(sug.Count);
            for (int i = 0; i < sug.Count; i++)
            {
                int row = column ? i : 0, col = column ? 0 : i;
                list.Add(new CellChange(row, col, sug[i].Current, sug[i].Suggested, sug[i].Samples, Detail: sug[i].ChangePct));
            }
            return list;
        }
        return FuelTableTuner.Suggest(table, rom, log, current, options);
    }
}
