using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RayTuned.Core;

namespace RayTuned.App;

public enum GridView { Tune, Reference, Difference }

/// <summary>Everything the grid needs to draw one table.</summary>
public sealed record GridModel(RomTable Table, double[] Values, double[] Reference, bool[] Changed, string[] X, string[] Y, string XName, string YName, string RefName, GridView View, bool ReadOnly);

/// <summary>
/// A table as a shaded grid with its axes. Row and column headers stay in view while scrolling. Each cell can carry the
/// logged value and the suggested value under its own; a one-column table shows those as extra columns instead.
/// Keys: arrows move (Shift extends), typing or E/F2 edits, Enter sets every selected cell, + and - step (Shift: ten steps).
/// </summary>
public sealed class TableGrid : Canvas
{
    private GridModel? _m;
    private RomTable? _t;
    private double _min, _max, _maxDiff;
    private (int r, int c) _anchor, _cursor;
    private bool _dragging;
    private CellGrid? _log;
    private Func<double, string>? _logFmt;
    private bool _logWorst;
    private CellChange?[,]? _sug;
    private bool _anySug;
    private (int r, int c)? _track;
    private readonly TextBox _edit;
    private readonly Border _marker;
    private ScrollViewer? _scroll;
    private double _rowH = 24, _headerW = 70, _cellW = 60;

    private const double NameH = 20, ColH = 24, HeaderH = NameH + ColH, ExtraW = 84;
    private static readonly Typeface Face = new("Cascadia Mono, Consolas"), Bold = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), Sans = new("Segoe UI");
    private static readonly Brush HeaderBg = Ui.Rgb(0x15, 0x1A, 0x23), HeaderOn = Ui.Rgb(0x25, 0x2D, 0x3B), HeaderText = Ui.Rgb(0x94, 0xA3, 0xB8), Extra = Ui.Rgb(0x0E, 0x12, 0x18);
    private static readonly Brush Ink = Ui.Rgb(0xFF, 0xFF, 0xFF), LogInk = Ui.Rgb(0xD5, 0xE3, 0xF2), Dim = Ui.Rgb(0x64, 0x74, 0x8B), Up = Ui.Rgb(0x7D, 0xF0, 0xA8), Down = Ui.Rgb(0xFF, 0xC4, 0x5C);
    private static readonly Brush ChangedMark = Ui.Rgb(0xFF, 0xB0, 0x20), SelFill = Ui.Rgb(0xFF, 0xFF, 0xFF, 0x1E), Lane = Ui.Rgb(0x00, 0x00, 0x00, 0x48);
    private static readonly Pen GridPen = new Pen(Ui.Rgb(0x09, 0x0B, 0x0E), 1).Frozen(), SelPen = new Pen(Ui.Rgb(0xFF, 0xFF, 0xFF), 2).Frozen(), CursorPen = new Pen(Ui.Rgb(0xFF, 0xFF, 0xFF, 0xB0), 1) { DashStyle = DashStyles.Dot }.Frozen(), SugPen = new Pen(Ui.Rgb(0x2E, 0xD5, 0x73), 1.5).Frozen();

    public CellRange Selection { get; private set; }
    public event Action? SelectionChanged;
    /// <summary>The user typed a value and pressed Enter.</summary>
    public event Action<string>? ValueTyped;
    public event Action<int>? Nudge;

    public TableGrid()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _marker = new Border { BorderBrush = Ui.B("Ok"), BorderThickness = new Thickness(3), Background = Ui.Rgb(0x2E, 0xD5, 0x73, 0x55), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _edit = new TextBox { Visibility = Visibility.Collapsed, Padding = new Thickness(3, 1, 3, 1), FontFamily = Ui.Mono, FontSize = 12.5, Background = Ui.B("Panel") };
        _edit.KeyDown += Edit_KeyDown;
        _edit.LostKeyboardFocus += (_, _) => { if (_edit.IsVisible) EndEdit(false); };
        Children.Add(_marker);
        Children.Add(_edit);
        // Clicking a cell must not make the scroll viewer jump to the top of the grid.
        RequestBringIntoView += (_, e) => { if (ReferenceEquals(e.OriginalSource, this) && e.TargetRect.IsEmpty) e.Handled = true; };
        Loaded += (_, _) =>
        {
            if (_scroll != null) return;
            DependencyObject? p = VisualTreeHelper.GetParent(this);
            while (p != null && p is not ScrollViewer) p = VisualTreeHelper.GetParent(p);
            _scroll = p as ScrollViewer;
            if (_scroll != null) _scroll.ScrollChanged += (_, _) => { InvalidateVisual(); PlaceMarker(); };
        };
    }

    private bool OneColumn => _t is { Cols: 1, Rows: > 1 };

    public void Show(GridModel m)
    {
        bool same = _t != null && _t.Rows == m.Table.Rows && _t.Cols == m.Table.Cols && _t.Name == m.Table.Name;
        _m = m;
        _t = m.Table;
        var shown = m.View == GridView.Reference ? m.Reference : m.Values;
        var finite = shown.Where(double.IsFinite).ToArray();
        _min = finite.Length > 0 ? finite.Min() : 0;
        _max = finite.Length > 0 ? finite.Max() : 0;
        _maxDiff = m.Values.Zip(m.Reference, (a, b) => Math.Abs(a - b)).Where(double.IsFinite).DefaultIfEmpty(0).Max();
        if (!same)
        {
            EndEdit(false);
            _anchor = _cursor = (0, 0);
            Selection = new CellRange(0, 0, 0, 0);
            _log = null; _sug = null; _anySug = false; _track = null;
        }
        Layout();
        if (!same) SelectionChanged?.Invoke();
    }

    /// <summary>Puts logged values and suggestions under the cells. Null clears either.</summary>
    public void SetOverlay(CellGrid? log, Func<double, string>? format, bool worst, IReadOnlyList<CellChange>? suggestions)
    {
        if (_t == null) return;
        _log = log != null && log.Rows == _t.Rows && log.Cols == _t.Cols ? log : null;
        _logFmt = format;
        _logWorst = worst;
        _sug = null;
        _anySug = false;
        if (suggestions != null)
        {
            _sug = new CellChange?[_t.Rows, _t.Cols];
            foreach (var c in suggestions)
                if (c.Row >= 0 && c.Col >= 0 && c.Row < _t.Rows && c.Col < _t.Cols) { _sug[c.Row, c.Col] = c; _anySug |= c.Changed; }
        }
        Layout();
    }

    /// <summary>Logged value as shown in the cells (worst for knock, average otherwise); NaN for none.</summary>
    public double LoggedAt(int r, int c) => _log == null || _log.Count(r, c) == 0 ? double.NaN : _logWorst ? _log.Min(r, c) : _log.Mean(r, c);
    public CellChange? SuggestedAt(int r, int c) => _sug?[r, c];

    /// <summary>Marks the cell the engine is in now.</summary>
    public void SetTrack((int r, int c)? cell) { if (cell == _track) return; _track = cell; PlaceMarker(); }

    private void Layout()
    {
        if (_m == null || _t == null) return;
        string F(double v) => _t.Codec.Format(v);
        int len = _m.Values.Concat(_m.Reference).Select(v => F(v).Length).DefaultIfEmpty(3).Max();
        if (_m.View == GridView.Difference) len++;
        len = Math.Max(len, _m.X.Select(s => s.Length).DefaultIfEmpty(3).Max());
        if (_anySug && !OneColumn) len += 2;
        _cellW = Math.Clamp(len * 7.4 + 14, OneColumn ? 96 : 46, 130);
        _headerW = Math.Clamp(Math.Max(_m.Y.Select(s => s.Length).DefaultIfEmpty(3).Max() * 7.4 + 18, 76), 76, 150);
        _rowH = OneColumn ? 23 : 24 + (_log != null ? 13 : 0) + (_anySug ? 13 : 0);
        InvalidateMeasure();
        InvalidateVisual();
        PlaceMarker();
    }

    private string[] ExtraColumns()
    {
        if (!OneColumn || _m == null) return Array.Empty<string>();
        var l = new List<string> { _m.RefName, "Change" };
        if (_log != null) { l.Add("Logged"); l.Add("Samples"); }
        if (_sug != null) l.Add("Suggested");
        return l.ToArray();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        base.MeasureOverride(constraint);
        if (_t == null) return new Size(0, 0);
        return new Size(_headerW + _t.Cols * _cellW + ExtraColumns().Length * ExtraW + 1, HeaderH + _t.Rows * _rowH + 1);
    }

    private Rect CellRect(int r, int c) => new(_headerW + c * _cellW, HeaderH + r * _rowH, _cellW, _rowH);

    private double OffX => _scroll?.HorizontalOffset ?? 0;
    private double OffY => _scroll?.VerticalOffset ?? 0;

    private void PlaceMarker()
    {
        if (_track is not { } t || _t == null || t.r >= _t.Rows || t.c >= _t.Cols) { _marker.Visibility = Visibility.Collapsed; return; }
        var r = CellRect(t.r, t.c);
        // The headers stay put while the cells scroll under them, so hide the marker when its cell is covered.
        bool covered = r.Y - OffY < HeaderH - 2 || r.X - OffX < _headerW - 2;
        _marker.Visibility = covered ? Visibility.Collapsed : Visibility.Visible;
        SetLeft(_marker, r.X); SetTop(_marker, r.Y);
        _marker.Width = r.Width; _marker.Height = r.Height;
    }

    private void Center(DrawingContext dc, string s, Rect r, Brush ink, Typeface face, double size, double ppd)
    {
        if (s.Length == 0) return;
        var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, ink, ppd) { MaxTextWidth = Math.Max(4, r.Width - 4), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        dc.DrawText(ft, new Point(r.X + Math.Max(2, (r.Width - ft.Width) / 2), r.Y + (r.Height - ft.Height) / 2));
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_t is not { } t || _m is not { } m) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double ox = OffX, oy = OffY, vw = _scroll?.ViewportWidth ?? RenderSize.Width, vh = _scroll?.ViewportHeight ?? RenderSize.Height;
        if (vw <= 0) vw = RenderSize.Width;
        if (vh <= 0) vh = RenderSize.Height;
        int r0 = Math.Clamp((int)(oy / _rowH) - 1, 0, t.Rows - 1), r1 = Math.Clamp((int)((oy + vh - HeaderH) / _rowH) + 1, 0, t.Rows - 1);
        int c0 = Math.Clamp((int)(ox / _cellW) - 1, 0, t.Cols - 1), c1 = Math.Clamp((int)((ox + vw - _headerW) / _cellW) + 1, 0, t.Cols - 1);
        var extras = ExtraColumns();
        string Signed(double d) => d == 0 ? "0" : (d > 0 ? "+" : "") + t.Codec.Format(d);

        for (int r = r0; r <= r1; r++)
        {
            for (int c = c0; c <= c1; c++)
            {
                int i = t.Index(r, c);
                var rect = CellRect(r, c);
                double v = m.Values[i], rf = m.Reference[i], d = v - rf;
                Brush fill = m.View == GridView.Difference ? Heat.Diverging(_maxDiff > 0 ? d / _maxDiff : 0) : Heat.Brush(_max > _min ? ((m.View == GridView.Reference ? rf : v) - _min) / (_max - _min) : 0.25);
                dc.DrawRectangle(fill, GridPen, rect);
                bool ch = i < m.Changed.Length && m.Changed[i] && m.View != GridView.Reference;
                if (ch)
                {
                    var g = new StreamGeometry();
                    using (var x = g.Open()) { x.BeginFigure(rect.TopLeft, true, true); x.LineTo(new(rect.X + 8, rect.Y), false, false); x.LineTo(new(rect.X, rect.Y + 8), false, false); }
                    g.Freeze();
                    dc.DrawGeometry(ChangedMark, null, g);
                }
                bool stacked = _log?.Count(r, c) > 0 || _anySug && _sug![r, c] is { Changed: true };
                string s = m.View switch { GridView.Reference => t.Codec.Format(rf), GridView.Difference => Math.Abs(d) < 1e-9 ? "·" : Signed(d), _ => t.Codec.Format(v) };
                var line = new Rect(rect.X, rect.Y, rect.Width, OneColumn || !stacked ? _rowH : 23);
                Center(dc, s, line, m.View == GridView.Difference && Math.Abs(d) < 1e-9 ? Dim : Ink, ch ? Bold : Face, 12.5, ppd);
                if (OneColumn) continue;
                double y = rect.Y + 23;
                if (_log != null)
                {
                    if (_log.Count(r, c) > 0)
                    {
                        dc.DrawRectangle(Lane, null, new Rect(rect.X + 1, y - 1, rect.Width - 1.5, _rowH - 22.5));
                        double lv = LoggedAt(r, c);
                        Center(dc, _logFmt == null ? _log.Count(r, c).ToString() : double.IsFinite(lv) ? _logFmt(lv) : "", new Rect(rect.X, y - 1, rect.Width, 14), LogInk, Face, 10.5, ppd);
                    }
                    y += 13;
                }
                if (_anySug && _sug![r, c] is { Changed: true } sc)
                {
                    Center(dc, "→" + t.Codec.Format(sc.Suggested), new Rect(rect.X, y - 1, rect.Width, 14), sc.Delta > 0 ? Up : Down, Bold, 10.5, ppd);
                    var o = rect; o.Inflate(-1.5, -1.5);
                    dc.DrawRectangle(null, SugPen, o);
                }
            }
            if (extras.Length > 0)
            {
                int i = t.Index(r, 0);
                double d = m.Values[i] - m.Reference[i];
                for (int k = 0; k < extras.Length; k++)
                {
                    var rect = new Rect(_headerW + _cellW + k * ExtraW, HeaderH + r * _rowH, ExtraW, _rowH);
                    dc.DrawRectangle(Extra, GridPen, rect);
                    var sc = _sug?[r, 0];
                    (string s, Brush ink) = extras[k] switch
                    {
                        "Change" => (Math.Abs(d) < 1e-9 ? "·" : m.Reference[i] != 0 ? $"{(m.Values[i] / m.Reference[i] - 1) * 100:+0.0;-0.0}%" : Signed(d), Math.Abs(d) < 1e-9 ? Dim : ChangedMark),
                        "Logged" => (double.IsFinite(LoggedAt(r, 0)) ? _logFmt?.Invoke(LoggedAt(r, 0)) ?? "" : "", LogInk),
                        "Samples" => (_log!.Count(r, 0) > 0 ? _log.Count(r, 0).ToString() : "", HeaderText),
                        "Suggested" => (sc is { Changed: true } ? "→" + t.Codec.Format(sc.Suggested) : "", sc?.Delta > 0 ? Up : Down),
                        _ => (t.Codec.Format(m.Reference[i]), HeaderText),
                    };
                    Center(dc, s, rect, ink, Face, 12, ppd);
                }
            }
        }

        var sel = Selection;
        var sr = Rect.Union(CellRect(sel.Top, sel.Left), CellRect(sel.Bottom, sel.Right));
        if (sel.Count > 1) dc.DrawRectangle(SelFill, null, sr);
        dc.DrawRectangle(null, SelPen, sr);
        if (sel.Count > 1) { var cr = CellRect(_cursor.r, _cursor.c); cr.Inflate(-3, -3); dc.DrawRectangle(null, CursorPen, cr); }

        // Headers last, at the scroll offset, so they cover the cells sliding under them.
        dc.DrawRectangle(HeaderBg, null, new Rect(ox, oy, Math.Max(vw, 0), HeaderH));
        dc.DrawRectangle(HeaderBg, null, new Rect(ox, oy, _headerW, Math.Max(vh, 0)));
        dc.PushClip(new RectangleGeometry(new Rect(ox + _headerW, oy, Math.Max(0, vw - _headerW), HeaderH)));
        for (int c = c0; c <= c1; c++)
        {
            var r = new Rect(_headerW + c * _cellW, oy + NameH, _cellW, ColH);
            bool on = c >= sel.Left && c <= sel.Right;
            dc.DrawRectangle(on ? HeaderOn : HeaderBg, GridPen, r);
            Center(dc, c < m.X.Length ? m.X[c] : "", r, on ? Ink : HeaderText, Face, 11.5, ppd);
        }
        for (int k = 0; k < extras.Length; k++)
        {
            var r = new Rect(_headerW + _cellW + k * ExtraW, oy + NameH, ExtraW, ColH);
            dc.DrawRectangle(HeaderBg, GridPen, r);
            Center(dc, extras[k], r, HeaderText, Sans, 11.5, ppd);
        }
        dc.Pop();
        dc.PushClip(new RectangleGeometry(new Rect(ox, oy + HeaderH, _headerW, Math.Max(0, vh - HeaderH))));
        for (int r = r0; r <= r1; r++)
        {
            var rect = new Rect(ox, HeaderH + r * _rowH, _headerW, _rowH);
            bool on = r >= sel.Top && r <= sel.Bottom;
            dc.DrawRectangle(on ? HeaderOn : HeaderBg, GridPen, rect);
            Center(dc, r < m.Y.Length ? m.Y[r] : "", rect, on ? Ink : HeaderText, Face, 11.5, ppd);
        }
        dc.Pop();
        dc.DrawRectangle(HeaderBg, null, new Rect(ox, oy, _headerW, HeaderH));
        FormattedText Name(string s, double max) => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Sans, 11, HeaderText, ppd) { MaxTextWidth = Math.Max(10, max), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        if (m.XName.Length > 0) dc.DrawText(Name(m.XName + "  →", vw - _headerW - 10), new Point(ox + _headerW + 6, oy + 3));
        if (m.YName.Length > 0)
        {
            var yn = new FormattedText(m.YName + " ↓", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Sans, 10, HeaderText, ppd) { MaxTextWidth = _headerW - 8, MaxTextHeight = HeaderH - 4, TextAlignment = TextAlignment.Center, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(yn, new Point(ox + 4, oy + (HeaderH - yn.Height) / 2));
        }
    }

    private (int r, int c, bool rowHeader, bool colHeader)? Hit(Point p)
    {
        if (_t == null) return null;
        return (Math.Clamp((int)Math.Floor((p.Y - HeaderH) / _rowH), 0, _t.Rows - 1), Math.Clamp((int)Math.Floor((p.X - _headerW) / _cellW), 0, _t.Cols - 1),
            p.X - OffX < _headerW, p.Y - OffY < HeaderH);
    }

    private void SetSelection((int r, int c) anchor, (int r, int c) cursor)
    {
        _anchor = anchor;
        _cursor = cursor;
        Selection = new CellRange(anchor.r, anchor.c, cursor.r, cursor.c);
        InvalidateVisual();
        SelectionChanged?.Invoke();
        var r = CellRect(cursor.r, cursor.c);
        BringIntoView(new Rect(r.X - _headerW, r.Y - HeaderH, r.Width + _headerW, r.Height + HeaderH)); // clear of the sticky headers
    }

    public void Select(int r1, int c1, int r2, int c2)
    {
        if (_t == null) return;
        SetSelection((Math.Clamp(r1, 0, _t.Rows - 1), Math.Clamp(c1, 0, _t.Cols - 1)), (Math.Clamp(r2, 0, _t.Rows - 1), Math.Clamp(c2, 0, _t.Cols - 1)));
    }

    public void SelectAll() { if (_t != null) SetSelection((0, 0), (_t.Rows - 1, _t.Cols - 1)); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_edit.IsMouseOver) return;
        if (_edit.IsVisible) EndEdit(true);
        Focus();
        if (Hit(e.GetPosition(this)) is not { } h || _t == null) return;
        if (e.ClickCount == 2 && !h.rowHeader && !h.colHeader) { BeginEdit(); e.Handled = true; return; }
        if (h.rowHeader && h.colHeader) SelectAll();
        else if (h.colHeader) SetSelection((0, h.c), (_t.Rows - 1, h.c));
        else if (h.rowHeader) SetSelection((h.r, 0), (h.r, _t.Cols - 1));
        else
        {
            SetSelection(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? _anchor : (h.r, h.c), (h.r, h.c));
            _dragging = true;
            CaptureMouse();
        }
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        Focus();
        if (Hit(e.GetPosition(this)) is { rowHeader: false, colHeader: false } h && !Selection.Contains(h.r, h.c)) SetSelection((h.r, h.c), (h.r, h.c));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging && Hit(e.GetPosition(this)) is { } x && (x.r, x.c) != _cursor) SetSelection(_anchor, (x.r, x.c));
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
        if (_t == null || string.IsNullOrEmpty(e.Text)) return;
        if (char.IsDigit(e.Text[0]) || e.Text[0] == '.') { BeginEdit(e.Text); e.Handled = true; }   // "-" steps down; E or F2 for a negative number
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_t == null || _edit.IsVisible) return;
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var to = _cursor;
        switch (e.Key)
        {
            case Key.Up: to.r--; break;
            case Key.Down: to.r++; break;
            case Key.Left: to.c--; break;
            case Key.Right: to.c++; break;
            case Key.Home: to.c = 0; if (ctrl) to.r = 0; break;
            case Key.End: to.c = _t.Cols - 1; if (ctrl) to.r = _t.Rows - 1; break;
            case Key.PageUp: to.r -= 10; break;
            case Key.PageDown: to.r += 10; break;
            case Key.A when ctrl: SelectAll(); e.Handled = true; return;
            case Key.Add or Key.OemPlus or Key.Subtract or Key.OemMinus when !ctrl:
                // Shift is a big step. The main keyboard's "+" already needs Shift, so there "=" is the small step.
                Nudge?.Invoke((e.Key is Key.Add or Key.OemPlus ? 1 : -1) * (shift ? 10 : 1));
                e.Handled = true;
                return;
            case Key.F2 or Key.E or Key.Enter when !ctrl: BeginEdit(); e.Handled = true; return;
            default: return;
        }
        to = (Math.Clamp(to.r, 0, _t.Rows - 1), Math.Clamp(to.c, 0, _t.Cols - 1));
        SetSelection(shift ? _anchor : to, to);
        e.Handled = true;
    }

    private void BeginEdit(string? typed = null)
    {
        if (_t == null || _m == null || _m.ReadOnly) return;
        var r = CellRect(_cursor.r, _cursor.c);
        SetLeft(_edit, r.X); SetTop(_edit, r.Y);
        _edit.Width = Math.Max(_cellW, 84);
        _edit.Height = 24;
        _edit.Text = typed ?? _t.Codec.Format(_m.Values[_t.Index(_cursor.r, _cursor.c)]);
        _edit.Visibility = Visibility.Visible;
        _edit.Focus();
        if (typed == null) _edit.SelectAll(); else _edit.CaretIndex = _edit.Text.Length;
    }

    private void EndEdit(bool commit)
    {
        if (!_edit.IsVisible) return;
        var text = _edit.Text.Trim();
        _edit.Visibility = Visibility.Collapsed;
        if (_edit.IsKeyboardFocused || commit) Focus();
        if (commit && text.Length > 0) ValueTyped?.Invoke(text);
    }

    private void Edit_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { EndEdit(true); e.Handled = true; }
        else if (e.Key == Key.Escape) { EndEdit(false); Focus(); e.Handled = true; }
    }
}
