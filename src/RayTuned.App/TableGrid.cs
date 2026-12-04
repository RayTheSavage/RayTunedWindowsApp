using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>
/// Draws a table as a colour-shaded grid (blue = low, red = high) with its axes, and handles selection and typing.
/// Changed cells (different from the factory ROM) get an orange corner and bold text.
/// Keys: arrows move (Shift extends), type a number then Enter to set every selected cell, Esc cancels,
/// + / - nudge by one step, Ctrl+A selects all.
/// </summary>
public sealed class TableGrid : Canvas
{
    private RomTable? _t;
    private double[] _v = Array.Empty<double>();
    private bool[] _changed = Array.Empty<bool>();
    private string[] _xl = Array.Empty<string>(), _yl = Array.Empty<string>();
    private double _min, _max;
    private (int r, int c) _anchor, _cursor;
    private bool _dragging;

    // Cell tracking (live map tracing): the cell the engine is in now, and how often each cell has been hit.
    private (int r, int c)? _track;
    private int[,]? _visited;
    private int _visitMax;
    private bool _showHits;
    /// <summary>Draw each visited cell's sample count on it, so you can see which cells have enough data to tune.</summary>
    public bool ShowHits { get => _showHits; set { if (_showHits != value) { _showHits = value; InvalidateVisual(); } } }
    private static readonly Brush TrackFill = Freeze(new SolidColorBrush(Color.FromArgb(0x70, 0x22, 0xC5, 0x5E)));
    private static readonly Pen TrackPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)), 3));
    private readonly TextBox _edit;

    private const double HeaderH = 28, RowH = 26;
    private double _headerW = 70, _cellW = 60;
    private readonly Typeface _face = new("Segoe UI");
    private readonly Typeface _bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Brush HeaderBg = Freeze(new SolidColorBrush(Color.FromRgb(0x25, 0x29, 0x32)));
    private static readonly Brush HeaderText = Freeze(new SolidColorBrush(Color.FromRgb(0xB8, 0xBF, 0xCC)));
    private static readonly Pen GridPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x55, 0x10, 0x12, 0x16)), 1));
    private static readonly Pen SelPen = Freeze(new Pen(Brushes.White, 2));
    private static readonly Brush SelFill = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush ChangedMark = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x1C)));
    private static readonly Brush HitCountText = Freeze(new SolidColorBrush(Color.FromArgb(0xDD, 0xEA, 0xFF, 0xF0)));

    public CellRange Selection { get; private set; }
    public bool ReadOnly { get; set; }
    public event Action? SelectionChanged;
    /// <summary>The user typed a value and pressed Enter.</summary>
    public event Action<string>? ValueTyped;
    public event Action<int>? Nudge;

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public TableGrid()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _edit = new TextBox { Visibility = Visibility.Collapsed, Padding = new Thickness(3, 2, 3, 2), FontSize = 13 };
        _edit.KeyDown += Edit_KeyDown;
        _edit.LostKeyboardFocus += (_, _) => { if (_edit.IsVisible) EndEdit(false); };
        Children.Add(_edit);
    }

    /// <summary>Shows a table. Keeps the selection if the size didn't change.</summary>
    public void Show(RomTable t, double[] values, bool[] changed, string[] xLabels, string[] yLabels)
    {
        bool same = _t != null && _t.Rows == t.Rows && _t.Cols == t.Cols && _t.Name == t.Name;
        _t = t;
        _v = values;
        _changed = changed;
        _xl = xLabels;
        _yl = yLabels;
        var finite = values.Where(double.IsFinite).ToArray();
        _min = finite.Length > 0 ? finite.Min() : 0;
        _max = finite.Length > 0 ? finite.Max() : 0;

        double maxText = values.Select(v => t.Codec.Format(v).Length).DefaultIfEmpty(3).Max();
        maxText = Math.Max(maxText, xLabels.Select(s => s.Length).DefaultIfEmpty(3).Max());
        _cellW = Math.Clamp(maxText * 8 + 18, 52, 110);
        _headerW = Math.Clamp(yLabels.Select(s => s.Length).DefaultIfEmpty(3).Max() * 8 + 22, 56, 120);
        if (!same)
        {
            _anchor = _cursor = (0, 0);
            Selection = new CellRange(0, 0, 0, 0);
            EndEdit(false);
            _track = null;
            _visited = null;
            _visitMax = 0;
        }
        InvalidateMeasure();
        InvalidateVisual();
        if (!same) SelectionChanged?.Invoke();
    }

    public void Clear()
    {
        _t = null;
        _v = Array.Empty<double>();
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Live map tracing: mark the cell the engine is in now (and count it as visited). -1,-1 clears.</summary>
    public void SetTrack(int row, int col)
    {
        if (_t == null || row < 0 || col < 0 || row >= _t.Rows || col >= _t.Cols) { if (_track != null) { _track = null; InvalidateVisual(); } return; }
        _visited ??= new int[_t.Rows, _t.Cols];
        _visited[row, col]++;
        if (_visited[row, col] > _visitMax) _visitMax = _visited[row, col];
        _track = (row, col);
        InvalidateVisual();
    }

    public void ClearTrack()
    {
        _track = null;
        _visited = null;
        _visitMax = 0;
        InvalidateVisual();
    }

    /// <summary>How many cells have been visited, the busiest cell's count, and the total samples traced.</summary>
    public (int Cells, int Max, int Total) TraceStats()
    {
        if (_visited == null) return (0, 0, 0);
        int cells = 0, total = 0;
        foreach (var v in _visited) { if (v > 0) cells++; total += v; }
        return (cells, _visitMax, total);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        _edit.Measure(new Size(_cellW, RowH));
        if (_t == null) return new Size(0, 0);
        return new Size(_headerW + _t.Cols * _cellW + 1, HeaderH + _t.Rows * RowH + 1);
    }

    private Rect CellRect(int r, int c) => new(_headerW + c * _cellW, HeaderH + r * RowH, _cellW, RowH);

    /// <summary>Blue → cyan → green → yellow → red, toned down for the dark theme.</summary>
    private Brush Heat(double v)
    {
        double f = _max > _min ? (v - _min) / (_max - _min) : 0.5;
        if (!double.IsFinite(f)) f = 0.5;
        double hue = 240 * (1 - f);
        var c = FromHsv(hue, 0.62, 0.52);
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Color FromHsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    private FormattedText Text(string s, Brush brush, bool bold = false, double size = 12.5) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? _bold : _face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void DrawCentered(DrawingContext dc, string s, Rect r, Brush brush, bool bold = false)
    {
        var ft = Text(s, brush, bold);
        ft.MaxTextWidth = Math.Max(1, r.Width - 4);
        ft.MaxLineCount = 1;
        ft.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(ft, new Point(r.X + Math.Max(2, (r.Width - ft.Width) / 2), r.Y + (r.Height - ft.Height) / 2));
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_t == null) return;
        var t = _t;
        var sel = Selection;

        // Corner, then column and row headers (axis values).
        dc.DrawRectangle(HeaderBg, null, new Rect(0, 0, _headerW, HeaderH));
        for (int c = 0; c < t.Cols; c++)
        {
            var r = new Rect(_headerW + c * _cellW, 0, _cellW, HeaderH);
            dc.DrawRectangle(HeaderBg, GridPen, r);
            bool on = c >= sel.Left && c <= sel.Right;
            DrawCentered(dc, c < _xl.Length ? _xl[c] : "", r, on ? Brushes.White : HeaderText, on);
        }
        for (int row = 0; row < t.Rows; row++)
        {
            var r = new Rect(0, HeaderH + row * RowH, _headerW, RowH);
            dc.DrawRectangle(HeaderBg, GridPen, r);
            bool on = row >= sel.Top && row <= sel.Bottom;
            DrawCentered(dc, row < _yl.Length ? _yl[row] : "", r, on ? Brushes.White : HeaderText, on);
        }

        for (int row = 0; row < t.Rows; row++)
            for (int c = 0; c < t.Cols; c++)
            {
                int i = t.Index(row, c);
                var r = CellRect(row, c);
                dc.DrawRectangle(Heat(_v[i]), GridPen, r);
                bool ch = i < _changed.Length && _changed[i];
                if (ch)
                {
                    var g = new StreamGeometry();
                    using (var ctx = g.Open())
                    {
                        ctx.BeginFigure(r.TopLeft, true, true);
                        ctx.LineTo(new Point(r.X + 9, r.Y), false, false);
                        ctx.LineTo(new Point(r.X, r.Y + 9), false, false);
                    }
                    g.Freeze();
                    dc.DrawGeometry(ChangedMark, null, g);
                }
                DrawCentered(dc, t.Codec.Format(_v[i]), r, Brushes.White, ch);
            }

        // Cell tracking: shade visited cells (brighter = hit more often), then outline the current cell.
        if (_visited != null && _visitMax > 0)
            for (int row = 0; row < t.Rows; row++)
                for (int c = 0; c < t.Cols; c++)
                    if (_visited[row, c] > 0)
                    {
                        byte a = (byte)(40 + 150.0 * _visited[row, c] / _visitMax);
                        var b = new SolidColorBrush(Color.FromArgb(a, 0x22, 0xC5, 0x5E));
                        b.Freeze();
                        var cr = CellRect(row, c);
                        dc.DrawRectangle(b, null, cr);
                        if (_showHits)
                        {
                            // The sample count, small in the bottom-right corner, so the value stays readable.
                            var ft = Text(_visited[row, c].ToString(), HitCountText, false, 9.5);
                            ft.MaxLineCount = 1;
                            dc.DrawText(ft, new Point(cr.Right - ft.Width - 3, cr.Bottom - ft.Height - 1));
                        }
                    }
        if (_track is { } tc)
        {
            var r = CellRect(tc.r, tc.c);
            dc.DrawRectangle(TrackFill, null, r);
            r.Inflate(-1.5, -1.5);
            dc.DrawRectangle(null, TrackPen, r);
        }

        var sr = Rect.Union(CellRect(sel.Top, sel.Left), CellRect(sel.Bottom, sel.Right));
        if (sel.Count > 1) dc.DrawRectangle(SelFill, null, sr);
        dc.DrawRectangle(null, SelPen, sr);
        if (sel.Count > 1)
        {
            var cr = CellRect(_cursor.r, _cursor.c);
            cr.Inflate(-2, -2);
            dc.DrawRectangle(null, new Pen(Brushes.White, 1) { DashStyle = DashStyles.Dot }, cr);
        }
    }

    private (int r, int c, bool rowHeader, bool colHeader)? Hit(Point p)
    {
        if (_t == null) return null;
        int c = (int)Math.Floor((p.X - _headerW) / _cellW);
        int r = (int)Math.Floor((p.Y - HeaderH) / RowH);
        bool rowHeader = p.X < _headerW, colHeader = p.Y < HeaderH;
        c = Math.Clamp(c, 0, _t.Cols - 1);
        r = Math.Clamp(r, 0, _t.Rows - 1);
        return (r, c, rowHeader, colHeader);
    }

    private void SetSelection((int r, int c) anchor, (int r, int c) cursor)
    {
        _anchor = anchor;
        _cursor = cursor;
        Selection = new CellRange(anchor.r, anchor.c, cursor.r, cursor.c);
        InvalidateVisual();
        SelectionChanged?.Invoke();
        BringIntoView(CellRect(cursor.r, cursor.c));
    }

    public void SetSelectionPublic(int r1, int c1, int r2, int c2)
    {
        if (_t == null) return;
        SetSelection((Math.Clamp(r1, 0, _t.Rows - 1), Math.Clamp(c1, 0, _t.Cols - 1)), (Math.Clamp(r2, 0, _t.Rows - 1), Math.Clamp(c2, 0, _t.Cols - 1)));
    }

    public void SelectAll()
    {
        if (_t == null) return;
        SetSelection((0, 0), (_t.Rows - 1, _t.Cols - 1));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_edit.IsVisible) EndEdit(true);
        Focus();
        var h = Hit(e.GetPosition(this));
        if (h == null || _t == null) return;
        var (r, c, rowH, colH) = h.Value;
        if (e.ClickCount == 2 && !rowH && !colH && !ReadOnly)
        {
            BeginEdit(_t.Codec.Format(_v[_t.Index(_cursor.r, _cursor.c)]));
            e.Handled = true;
            return;
        }
        if (rowH && colH) SelectAll();
        else if (colH) SetSelection((0, c), (_t.Rows - 1, c));
        else if (rowH) SetSelection((r, 0), (r, _t.Cols - 1));
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) SetSelection(_anchor, (r, c));
        else SetSelection((r, c), (r, c));
        if (!rowH && !colH)
        {
            _dragging = true;
            CaptureMouse();
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        var h = Hit(e.GetPosition(this));
        if (h is { } x && (x.r, x.c) != _cursor) SetSelection(_anchor, (x.r, x.c));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _dragging = false;
        ReleaseMouseCapture();
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (_t == null || ReadOnly || string.IsNullOrEmpty(e.Text)) return;
        char ch = e.Text[0];
        if (char.IsDigit(ch) || ch == '.') // "-" nudges down; for a negative number use F2 or double-click
        {
            BeginEdit(e.Text);
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_t == null) return;
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        (int r, int c) to = _cursor;
        switch (e.Key)
        {
            case Key.Up: to.r--; break;
            case Key.Down: to.r++; break;
            case Key.Left: to.c--; break;
            case Key.Right: to.c++; break;
            case Key.Home: to.c = 0; break;
            case Key.End: to.c = _t.Cols - 1; break;
            case Key.A when Keyboard.Modifiers.HasFlag(ModifierKeys.Control):
                SelectAll();
                e.Handled = true;
                return;
            case Key.Add:
            case Key.OemPlus:
            case Key.Subtract:
            case Key.OemMinus:
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return; // leave Ctrl+/- alone
                if (!ReadOnly) Nudge?.Invoke(e.Key is Key.Add or Key.OemPlus ? +1 : -1);
                e.Handled = true;
                return;
            case Key.F2 when !ReadOnly:
                BeginEdit(_t.Codec.Format(_v[_t.Index(_cursor.r, _cursor.c)]));
                e.Handled = true;
                return;
            default:
                return;
        }
        to = (Math.Clamp(to.r, 0, _t.Rows - 1), Math.Clamp(to.c, 0, _t.Cols - 1));
        SetSelection(shift ? _anchor : to, to);
        e.Handled = true;
    }

    private void BeginEdit(string start)
    {
        if (_t == null) return;
        var r = Rect.Union(CellRect(Selection.Top, Selection.Left), CellRect(Selection.Top, Selection.Left));
        SetLeft(_edit, r.X);
        SetTop(_edit, r.Y);
        _edit.Width = Math.Max(_cellW, 90);
        _edit.Height = RowH;
        _edit.Text = start;
        _edit.Visibility = Visibility.Visible;
        _edit.Focus();
        _edit.CaretIndex = _edit.Text.Length;
        if (start.Length > 1) _edit.SelectAll();
    }

    private void EndEdit(bool commit)
    {
        if (!_edit.IsVisible) return;
        var text = _edit.Text;
        _edit.Visibility = Visibility.Collapsed;
        Focus();
        if (commit && !string.IsNullOrWhiteSpace(text)) ValueTyped?.Invoke(text.Trim());
    }

    private void Edit_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { EndEdit(true); e.Handled = true; }
        else if (e.Key == Key.Escape) { EndEdit(false); e.Handled = true; }
    }
}
