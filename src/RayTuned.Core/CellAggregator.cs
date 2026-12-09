namespace RayTuned.Core;

/// <summary>
/// A running per-cell accumulator for a table: how many samples landed in each cell and the average of some
/// logged value there. This is what lets logged data sit <em>on</em> the tune table instead of on a separate
/// screen — a hit-count heatmap and, where a channel is chosen, the average logged value in each cell (e.g.
/// the AFR actually seen in each cell of the fuel map). Used both live (fed one sample at a time) and over a
/// whole saved log (see <see cref="CellAggregator"/>).
/// </summary>
public sealed class CellGrid
{
    public int Rows { get; }
    public int Cols { get; }
    private readonly int[,] _count;      // samples that landed in the cell (hits)
    private readonly int[,] _valCount;   // of those, how many carried a finite tracked value
    private readonly double[,] _sum;

    public int TotalSamples { get; private set; }
    public int CellsHit { get; private set; }
    public int MaxCount { get; private set; }

    public CellGrid(int rows, int cols)
    {
        Rows = rows; Cols = cols;
        _count = new int[rows, cols];
        _valCount = new int[rows, cols];
        _sum = new double[rows, cols];
    }

    /// <summary>Record that the engine was in cell (row, col) with an (optional) value for the tracked channel.</summary>
    public void Add(int row, int col, double? value = null)
    {
        if (row < 0 || col < 0 || row >= Rows || col >= Cols) return;
        if (_count[row, col] == 0) CellsHit++;
        _count[row, col]++;
        TotalSamples++;
        if (_count[row, col] > MaxCount) MaxCount = _count[row, col];
        if (value is double v && double.IsFinite(v)) { _sum[row, col] += v; _valCount[row, col]++; }
    }

    public int Count(int row, int col) => _count[row, col];

    /// <summary>The average tracked value in a cell, or NaN if no finite value was recorded there.</summary>
    public double Mean(int row, int col) => _valCount[row, col] > 0 ? _sum[row, col] / _valCount[row, col] : double.NaN;
}

/// <summary>
/// Pools a saved log onto a table's cells: for each sample it works out which cell the engine was in (the
/// table's RPM / load / MAP axes matched against the log, exactly like live map tracing) and adds the chosen
/// channel's value there. The result overlays straight onto the editor grid — hit counts and per-cell logged
/// averages — so a log can be read on the map it belongs to.
/// </summary>
public static class CellAggregator
{
    /// <summary>
    /// Build a <see cref="CellGrid"/> for <paramref name="table"/> from <paramref name="log"/>. When
    /// <paramref name="valueCol"/> is a real column its values become each cell's average; pass -1 to count
    /// hits only. <paramref name="rom"/> supplies the table's axis values.
    /// </summary>
    public static CellGrid FromLog(RomTable table, byte[] rom, LoggedData log, int valueCol = -1)
    {
        var grid = new CellGrid(table.Rows, table.Cols);
        var colCache = new Dictionary<string, int>();
        int Col(string role)
        {
            if (!colCache.TryGetValue(role, out var c)) { c = log.Role(role); colCache[role] = c; }
            return c;
        }

        for (int r = 0; r < log.RowCount; r++)
        {
            double? Get(string role)
            {
                int c = Col(role);
                if (c < 0) return null;
                double x = log.At(r, c);
                return double.IsFinite(x) ? x : (double?)null;
            }
            var cell = CellTracking.Cell(table, rom, Get);
            if (cell is not { } cc) continue;

            double? value = null;
            if (valueCol >= 0)
            {
                double v = log.At(r, valueCol);
                if (double.IsFinite(v)) value = v;
            }
            grid.Add(cc.Row, cc.Col, value);
        }
        return grid;
    }
}
