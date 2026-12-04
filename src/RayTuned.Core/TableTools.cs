namespace RayTuned.Core;

/// <summary>A rectangle of cells in a table (inclusive).</summary>
public readonly record struct CellRange(int Row1, int Col1, int Row2, int Col2)
{
    public int Top => Math.Min(Row1, Row2);
    public int Bottom => Math.Max(Row1, Row2);
    public int Left => Math.Min(Col1, Col2);
    public int Right => Math.Max(Col1, Col2);
    public int Rows => Bottom - Top + 1;
    public int Cols => Right - Left + 1;
    public int Count => Rows * Cols;

    public bool Contains(int r, int c) => r >= Top && r <= Bottom && c >= Left && c <= Right;

    public IEnumerable<(int Row, int Col)> Cells()
    {
        for (int r = Top; r <= Bottom; r++)
            for (int c = Left; c <= Right; c++) yield return (r, c);
    }
}

/// <summary>The usual tuning tools for a selection of cells. Each returns the new values; nothing is written here.</summary>
public static class TableTools
{
    public static List<(int, double)> Set(RomTable t, CellRange sel, double value) =>
        sel.Cells().Select(c => (t.Index(c.Row, c.Col), value)).ToList();

    public static List<(int, double)> Add(RomTable t, double[] v, CellRange sel, double amount) =>
        sel.Cells().Select(c => { int i = t.Index(c.Row, c.Col); return (i, v[i] + amount); }).ToList();

    public static List<(int, double)> Percent(RomTable t, double[] v, CellRange sel, double percent) =>
        sel.Cells().Select(c => { int i = t.Index(c.Row, c.Col); return (i, v[i] * (1 + percent / 100.0)); }).ToList();

    /// <summary>One raw step up or down per cell (the smallest change the ROM can store).</summary>
    public static List<(int, double)> Nudge(RomTable t, double[] v, CellRange sel, int steps) =>
        sel.Cells().Select(c => { int i = t.Index(c.Row, c.Col); return (i, v[i] + steps * t.Codec.StepNear(v[i])); }).ToList();

    /// <summary>
    /// Fills the selection by straight lines between its edges: across for one row, down for one column,
    /// and from the four corners for a block. Uses axis values for spacing when the axis has them.
    /// </summary>
    public static List<(int, double)> Interpolate(RomTable t, double[] v, CellRange sel, double[]? xAxis, double[]? yAxis)
    {
        double Pos(double[]? axis, int i, int a, int b)
        {
            if (b == a) return 0;
            if (axis != null && axis[b] != axis[a]) return (axis[i] - axis[a]) / (axis[b] - axis[a]);
            return (double)(i - a) / (b - a);
        }
        double At(int r, int c) => v[t.Index(r, c)];
        var o = new List<(int, double)>();
        foreach (var (r, c) in sel.Cells())
        {
            double fx = Pos(xAxis, c, sel.Left, sel.Right), fy = Pos(yAxis, r, sel.Top, sel.Bottom);
            double top = At(sel.Top, sel.Left) + (At(sel.Top, sel.Right) - At(sel.Top, sel.Left)) * fx;
            double bottom = At(sel.Bottom, sel.Left) + (At(sel.Bottom, sel.Right) - At(sel.Bottom, sel.Left)) * fx;
            o.Add((t.Index(r, c), top + (bottom - top) * fy));
        }
        return o;
    }

    /// <summary>Each cell becomes the average of itself and its neighbours (inside the table). Softens steps.</summary>
    public static List<(int, double)> Smooth(RomTable t, double[] v, CellRange sel)
    {
        var o = new List<(int, double)>();
        foreach (var (r, c) in sel.Cells())
        {
            double sum = 0;
            int n = 0;
            for (int dr = -1; dr <= 1; dr++)
                for (int dc = -1; dc <= 1; dc++)
                {
                    int rr = r + dr, cc = c + dc;
                    if (rr < 0 || cc < 0 || rr >= t.Rows || cc >= t.Cols) continue;
                    sum += v[t.Index(rr, cc)];
                    n++;
                }
            o.Add((t.Index(r, c), sum / n));
        }
        return o;
    }

    /// <summary>Pasted text (tabs/commas between columns, one row per line) placed from the selection's top-left.</summary>
    public static List<(int, double)> Paste(RomTable t, CellRange sel, string text)
    {
        var o = new List<(int, double)>();
        var lines = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (int li = 0; li < lines.Length; li++)
        {
            var parts = lines[li].Split(new[] { '\t', ',', ';' });
            for (int pi = 0; pi < parts.Length; pi++)
            {
                int r = sel.Top + li, c = sel.Left + pi;
                if (r >= t.Rows || c >= t.Cols) continue;
                if (!double.TryParse(parts[pi].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d))
                    throw new FormatException($"\"{parts[pi].Trim()}\" isn't a number");
                o.Add((t.Index(r, c), d));
            }
        }
        return o;
    }

    public static string Copy(RomTable t, double[] v, CellRange sel) =>
        string.Join("\r\n", Enumerable.Range(sel.Top, sel.Rows).Select(r =>
            string.Join("\t", Enumerable.Range(sel.Left, sel.Cols).Select(c => t.Codec.Format(v[t.Index(r, c)])))));
}
