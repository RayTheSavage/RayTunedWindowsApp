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
    private readonly double[,] _sum, _min, _max;

    public int TotalSamples { get; private set; }
    public int CellsHit { get; private set; }
    public int MaxCount { get; private set; }

    public CellGrid(int rows, int cols)
    {
        Rows = rows; Cols = cols;
        _count = new int[rows, cols];
        _valCount = new int[rows, cols];
        _sum = new double[rows, cols];
        _min = new double[rows, cols];
        _max = new double[rows, cols];
    }

    /// <summary>Record that the engine was in cell (row, col) with an (optional) value for the tracked channel.</summary>
    public void Add(int row, int col, double? value = null)
    {
        if (row < 0 || col < 0 || row >= Rows || col >= Cols) return;
        if (_count[row, col] == 0) CellsHit++;
        _count[row, col]++;
        TotalSamples++;
        if (_count[row, col] > MaxCount) MaxCount = _count[row, col];
        if (value is double v && double.IsFinite(v)) 
        {
            _min[row, col] = _valCount[row, col] == 0 ? v : Math.Min(_min[row, col], v);
            _max[row, col] = _valCount[row, col] == 0 ? v : Math.Max(_max[row, col], v);
            _sum[row, col] += v;
            _valCount[row, col]++;
        }
    }

    public int Count(int row, int col) => _count[row, col];

    /// <summary>The average tracked value in a cell, or NaN if no finite value was recorded there.</summary>
    public double Mean(int row, int col) => _valCount[row, col] > 0 ? _sum[row, col] / _valCount[row, col] : double.NaN;
    /// <summary>The lowest tracked value in a cell (the worst one, for knock), or NaN.</summary>
    public double Min(int row, int col) => _valCount[row, col] > 0 ? _min[row, col] : double.NaN;
    public double Max(int row, int col) => _valCount[row, col] > 0 ? _max[row, col] : double.NaN;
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
    /// Pools logged rows (a saved log or a live session) onto the cells of <paramref name="table"/>.
    /// <paramref name="value"/> gives the number tracked per row; leave it out to count hits only.
    /// </summary>
    public static CellGrid FromRows(RomTable table, byte[] rom, IChannelRows rows, Func<int, double?>? value = null, int fromRow = 0)
    {
        var grid = new CellGrid(table.Rows, table.Cols);
        var loc = new CellLocator(table, rom);
        if (!loc.CanTrace) return grid;
        for (int r = fromRow; r < rows.RowCount; r++)
        {
            int row = r;
            if (loc.Locate(role => rows.Get(role, row)) is { } cc) grid.Add(cc.Row, cc.Col, value?.Invoke(r));
        }
        return grid;
    }

    /// <summary>Same, tracking one raw log column (-1 = count hits only).</summary>
    public static CellGrid FromLog(RomTable table, byte[] rom, LoggedData log, int valueCol = -1) =>
        FromRows(table, rom, log, valueCol < 0 ? null : r => log.At(r, valueCol) is var v && double.IsFinite(v) ? v : null);
}
