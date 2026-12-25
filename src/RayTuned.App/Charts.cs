using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace RayTuned.App;

/// <summary>Shared drawing bits for the chart controls.</summary>
public abstract class ChartBase : FrameworkElement
{
    protected static readonly Brush Bg = Ui.Rgb(0x0C, 0x0F, 0x14), Ink = Ui.Rgb(0xF1, 0xF5, 0xF9), Muted = Ui.Rgb(0x94, 0xA3, 0xB8), Faint = Ui.Rgb(0x64, 0x74, 0x8B);
    protected static readonly Brush Series1 = Ui.Rgb(0x3B, 0x9E, 0xFF), Series2 = Ui.Rgb(0xD9, 0x8A, 0x00), Tip = Ui.Rgb(0x1C, 0x22, 0x2E, 0xF2);
    protected static readonly Pen GridPen = new Pen(Ui.Rgb(0x1C, 0x23, 0x30), 1).Frozen(), AxisPen = new Pen(Ui.Rgb(0x33, 0x3E, 0x50), 1).Frozen(), CursorPen = new Pen(Ui.Rgb(0xF1, 0xF5, 0xF9, 0x90), 1).Frozen();
    protected static readonly Pen Pen1 = new Pen(Series1, 1.6) { LineJoin = PenLineJoin.Round }.Frozen(), Pen2 = new Pen(Series2, 1.6) { LineJoin = PenLineJoin.Round }.Frozen();
    private static readonly Typeface Face = new("Segoe UI"), Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), MonoFace = new("Cascadia Mono, Consolas");

    protected ChartBase() { ClipToBounds = true; SizeChanged += (_, _) => InvalidateVisual(); }

    protected FormattedText T(string s, Brush? ink = null, double size = 11, bool bold = false, bool mono = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, mono ? MonoFace : bold ? Bold : Face, size, ink ?? Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>Round tick values covering min..max.</summary>
    public static double[] Ticks(double min, double max, int about)
    {
        double span = max - min;
        if (!(span > 0) || about < 1) return new[] { min };
        double raw = span / about, mag = Math.Pow(10, Math.Floor(Math.Log10(raw))), n = raw / mag;
        double step = (n < 1.5 ? 1 : n < 3.5 ? 2 : n < 7.5 ? 5 : 10) * mag;
        var list = new List<double>();
        for (double v = Math.Ceiling(min / step - 1e-9) * step; v <= max + step * 1e-9; v += step) list.Add(Math.Abs(v) < step * 1e-9 ? 0 : v);
        return list.ToArray();
    }

    public static string Num(double v, double span)
    {
        double a = Math.Abs(span);
        return v.ToString(a >= 20 ? "0" : a >= 2 ? "0.#" : a >= 0.2 ? "0.##" : "0.###", CultureInfo.InvariantCulture);
    }
}

/// <summary>A 2D table as a line against its axis: the tune, the reference (dashed) and the suggested curve.</summary>
public sealed class CurveChart : ChartBase
{
    private double[] _x = Array.Empty<double>(), _y = Array.Empty<double>();
    private double[]? _ref, _sug;
    private string[]? _names;
    private string _xName = "", _yUnits = "", _refName = "Stock";
    private Func<double, string> _fmt = v => v.ToString("0.##", CultureInfo.InvariantCulture);
    private double? _mark;
    private int _hover = -1;
    private static readonly Pen RefPen = new Pen(Ui.Rgb(0x94, 0xA3, 0xB8), 1.2) { DashStyle = DashStyles.Dash }.Frozen();
    private static readonly Pen SugPen = new Pen(Ui.Rgb(0x2E, 0xD5, 0x73), 1.4).Frozen();
    private double _l, _t, _r, _b;

    public CurveChart()
    {
        MouseMove += (_, e) =>
        {
            if (_x.Length < 2) return;
            double fx = _x.Min() + (e.GetPosition(this).X - _l) / Math.Max(1, _r - _l) * (_x.Max() - _x.Min());
            int best = 0;
            for (int i = 1; i < _x.Length; i++) if (Math.Abs(_x[i] - fx) < Math.Abs(_x[best] - fx)) best = i;
            if (best != _hover) { _hover = best; InvalidateVisual(); }
        };
        MouseLeave += (_, _) => { _hover = -1; InvalidateVisual(); };
    }

    /// <param name="names">What the points are called, for an axis that isn't numbers, like the gears. <paramref name="x"/> then counts them from 1.</param>
    public void Show(double[] x, double[] y, double[]? reference, double[]? suggested, string xName, string yUnits, string refName, Func<double, string> fmt, string[]? names = null)
    {
        _names = names;
        (_x, _y, _ref, _sug, _xName, _yUnits, _refName, _fmt) = (x, y, reference, suggested, xName, yUnits, refName, fmt);
        InvalidateVisual();
    }

    /// <summary>Where the engine is on the axis now.</summary>
    public void SetMark(double? x) { if (x != _mark) { _mark = x; InvalidateVisual(); } }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Bg, null, new Rect(RenderSize));
        if (_y.Length < 2 || _x.Length != _y.Length) return;
        bool refDiffers = _ref != null && !_ref.SequenceEqual(_y);
        // The key wraps onto more lines when the chart is narrow.
        var keys = new List<(Pen Pen, FormattedText Text, Point At)>();
        double kx = 62, ky = 5;
        void Key(Pen pen, string s) { var ft = T(s, Muted); if (kx > 62 && kx + 23 + ft.Width > RenderSize.Width - 8) { kx = 62; ky += 16; } keys.Add((pen, ft, new(kx, ky))); kx += 39 + ft.Width; }
        Key(Pen1, _yUnits.Length > 0 ? $"This tune ({_yUnits})" : "This tune");
        if (refDiffers) Key(RefPen, _refName);
        if (_sug != null) Key(SugPen, "Suggested");
        (_l, _t, _r, _b) = (62, ky + 21, RenderSize.Width - 18, RenderSize.Height - 36);
        if (_r <= _l + 20 || _b <= _t + 20) return;
        double xmin = _x.Min(), xmax = _x.Max();
        var all = _y.Concat(_ref ?? _y).Concat(_sug ?? _y).Where(double.IsFinite).ToArray();
        if (all.Length == 0) return;
        double ymin = all.Min(), ymax = all.Max();
        if (xmax == xmin) xmax = xmin + 1;
        if (ymax == ymin) { ymax++; ymin--; }
        double pad = (ymax - ymin) * 0.06; ymin -= pad; ymax += pad;
        Point P(double x, double y) => new(_l + (x - xmin) / (xmax - xmin) * (_r - _l), _b - (y - ymin) / (ymax - ymin) * (_b - _t));
        foreach (var y in Ticks(ymin, ymax, Math.Max(2, (int)((_b - _t) / (_b - _t > 300 ? 56 : 34)))))
        {
            var p = P(xmin, y);
            dc.DrawLine(GridPen, new(_l, p.Y), new(_r, p.Y));
            var ft = T(Num(y, ymax - ymin), Faint);
            dc.DrawText(ft, new(_l - ft.Width - 7, p.Y - ft.Height / 2));
        }
        // Every name if they fit, or every second or third one.
        int skip = _names == null ? 1 : Math.Max(1, (int)Math.Ceiling(_x.Length * (_names.Max(n => T(n).Width) + 10) / (_r - _l)));
        foreach (var x in _names != null ? _x.Where((_, i) => i % skip == 0) : Ticks(xmin, xmax, Math.Max(2, (int)((_r - _l) / 90))))
        {
            var p = P(x, ymin);
            var ft = T(_names != null ? _names[Array.IndexOf(_x, x)] : Num(x, xmax - xmin), Faint);
            dc.DrawText(ft, new(p.X - ft.Width / 2, _b + 4));
        }
        dc.DrawLine(AxisPen, new(_l, _b), new(_r, _b));
        var xt = T(_xName, Muted); dc.DrawText(xt, new((_l + _r - xt.Width) / 2, _b + 18));
        foreach (var (pen, text, at) in keys) { dc.DrawLine(pen, new(at.X, at.Y + 8), new(at.X + 18, at.Y + 8)); dc.DrawText(text, new(at.X + 23, at.Y)); }
        void Line(double[] v, Pen pen)
        {
            var g = new StreamGeometry();
            using (var c = g.Open()) { c.BeginFigure(P(_x[0], v[0]), false, false); for (int i = 1; i < v.Length; i++) c.LineTo(P(_x[i], v[i]), true, true); }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }
        if (refDiffers) Line(_ref!, RefPen);
        if (_sug != null) Line(_sug, SugPen);
        Line(_y, Pen1);
        if (_y.Length <= 80) for (int i = 0; i < _y.Length; i++) dc.DrawEllipse(Series1, null, P(_x[i], _y[i]), 2.2, 2.2);
        if (_mark is double m && m >= xmin && m <= xmax) { var p = P(m, ymin); dc.DrawLine(SugPen, new(p.X, _t), new(p.X, _b)); }
        if (_hover >= 0 && _hover < _y.Length)
        {
            var p = P(_x[_hover], _y[_hover]);
            dc.DrawLine(CursorPen, new(p.X, _t), new(p.X, _b));
            dc.DrawEllipse(Series1, new Pen(Bg, 2), p, 5, 5);
            var s = $"{(_names != null ? _names[_hover] : Num(_x[_hover], (xmax - xmin) / 50))}   {_fmt(_y[_hover])} {_yUnits}" + (refDiffers ? $"   {_refName.ToLowerInvariant()} {_fmt(_ref![_hover])}" : "") + (_sug != null ? $"   suggested {_fmt(_sug[_hover])}" : "");
            var ft = T(s, Ink, 11.5);
            double tx = Math.Clamp(p.X + 10, _l, Math.Max(_l, _r - ft.Width - 12));
            dc.DrawRoundedRectangle(Tip, AxisPen, new(tx - 6, _t + 2, ft.Width + 12, ft.Height + 6), 4, 4);
            dc.DrawText(ft, new(tx, _t + 5));
        }
    }
}

/// <summary>A 3D table as a shaded surface with labelled axes. Drag to turn, scroll to zoom, double-click to reset.</summary>
public sealed class SurfaceChart : ChartBase
{
    private double[] _v = Array.Empty<double>();
    private int _rows, _cols;
    private string[] _xl = Array.Empty<string>(), _yl = Array.Empty<string>();
    private string _xName = "", _yName = "", _units = "";
    private bool _diff;
    private double _yaw = -40, _pitch = 28, _zoom = 1;
    private Point? _drag;
    private Rayon _sel;
    private (int R, int C)? _mark;
    private record struct Rayon(int Top, int Left, int Bottom, int Right);
    private static readonly Pen Mesh = new Pen(Ui.Rgb(0x09, 0x0B, 0x0E, 0x90), 0.7).Frozen(), SelMesh = new Pen(Ui.Rgb(0xFF, 0xFF, 0xFF), 1.3).Frozen();

    public SurfaceChart()
    {
        MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { (_yaw, _pitch, _zoom) = (-40, 28, 1); InvalidateVisual(); return; } _drag = e.GetPosition(this); CaptureMouse(); };
        MouseLeftButtonUp += (_, _) => { _drag = null; ReleaseMouseCapture(); };
        MouseMove += (_, e) =>
        {
            if (_drag is not { } p) return;
            var n = e.GetPosition(this);
            _yaw += (n.X - p.X) * 0.5;
            _pitch = Math.Clamp(_pitch + (n.Y - p.Y) * 0.4, 5, 85);
            _drag = n;
            InvalidateVisual();
        };
        MouseWheel += (_, e) => { _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.1 : 1 / 1.1), 0.6, 3); InvalidateVisual(); e.Handled = true; };
        ToolTip = null;
    }

    public void Show(double[] v, int rows, int cols, string[] xl, string[] yl, string xName, string yName, string units, bool difference = false)
    {
        (_v, _rows, _cols, _xl, _yl, _xName, _yName, _units, _diff) = (v, rows, cols, xl, yl, xName, yName, units, difference);
        InvalidateVisual();
    }

    public void SetSelection(int top, int left, int bottom, int right) { var s = new Rayon(top, left, bottom, right); if (s != _sel) { _sel = s; InvalidateVisual(); } }
    public void SetMark((int, int)? cell) { if (cell != _mark) { _mark = cell; InvalidateVisual(); } }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Bg, null, new Rect(RenderSize));
        if (_rows < 2 || _cols < 2 || _v.Length < _rows * _cols) return;
        var fin = _v.Where(double.IsFinite).ToArray();
        if (fin.Length == 0) return;
        double min = fin.Min(), max = fin.Max(), span = max > min ? max - min : 1;
        double w = RenderSize.Width, h = RenderSize.Height;
        double scale = Math.Min(w / 1.75, (h - 34) / 1.2), wide = Math.Clamp(w / (1.9 * scale), 1, 1.7) * _zoom;
        scale *= _zoom;
        double ya = _yaw * Math.PI / 180, pa = _pitch * Math.PI / 180;
        (double cy, double sy, double cp, double sp) = (Math.Cos(ya), Math.Sin(ya), Math.Cos(pa), Math.Sin(pa));
        const double H = 0.5;
        // x: columns -0.6..0.6, z: rows, y: height. Orthographic, so equal steps look equal.
        (Point P, double Depth) Proj(double x, double y, double z)
        {
            double rx = x * cy - z * sy, rz = x * sy + z * cy;
            return (new(w / 2 + rx * scale * wide / _zoom, (h - 22) / 2 + (rz * sp - (y - H / 2) * cp) * scale), rz * cp + y * sp);
        }
        double X(double c) => (c / (_cols - 1) - 0.5) * 1.15;
        double Z(double r) => (r / (_rows - 1) - 0.5) * 0.95;
        double Y(double v) => double.IsFinite(v) ? (v - min) / span * H : 0;
        var pts = new (Point P, double Depth)[_rows * _cols];
        for (int r = 0; r < _rows; r++) for (int c = 0; c < _cols; c++) pts[r * _cols + c] = Proj(X(c), Y(_v[r * _cols + c]), Z(r));

        // Floor and the axis labels along its two front edges.
        Point F(double c, double r) => Proj(X(c), 0, Z(r)).P;
        var floor = new StreamGeometry();
        using (var g = floor.Open()) { g.BeginFigure(F(0, 0), true, true); g.LineTo(F(_cols - 1, 0), true, false); g.LineTo(F(_cols - 1, _rows - 1), true, false); g.LineTo(F(0, _rows - 1), true, false); }
        floor.Freeze();
        dc.DrawGeometry(null, AxisPen, floor);
        double frontR = Proj(0, 0, Z(0)).Depth > Proj(0, 0, Z(_rows - 1)).Depth ? 0 : _rows - 1;
        double frontC = Proj(X(0), 0, 0).Depth > Proj(X(_cols - 1), 0, 0).Depth ? 0 : _cols - 1;
        void AxisText(int count, string[] labels, string name, Func<int, Point> edge, Point centre, double skip)
        {
            Point Out(Point p, double d) { var v = p - centre; if (v.Length > 0) v.Normalize(); return p + v * d; }
            // As many numbers as fit, and none at the corner the two axes share.
            double fit = Math.Clamp((edge(count - 1) - edge(0)).Length / 34, 2, 7);
            int step = Math.Max(1, (int)Math.Ceiling(count / fit));
            for (int i = 0; i < count; i += step)
            {
                if (i == skip) continue;
                var ft = T(i < labels.Length ? labels[i] : "", Faint, 10);
                var p = Out(edge(i), 16);
                dc.DrawText(ft, new(p.X - ft.Width / 2, p.Y - ft.Height / 2));
            }
            var nt = T(name, Muted, 11);
            // Beside the edge's middle, clear of the numbers along it.
            var q = new Point((edge(0).X + edge(count - 1).X) / 2, (edge(0).Y + edge(count - 1).Y) / 2);
            double tx = q.X < centre.X ? q.X - 44 - nt.Width : q.X + 44;
            dc.DrawText(nt, new(Math.Clamp(tx, 6, Math.Max(6, w - nt.Width - 6)), Math.Clamp(q.Y + 14, 4, Math.Max(4, h - nt.Height - 4))));
        }
        var mid = F((_cols - 1) / 2.0, (_rows - 1) / 2.0);
        AxisText(_cols, _xl, _xName, i => F(i, frontR), mid, frontC);
        AxisText(_rows, _yl, _yName, i => F(frontC, i), mid, frontR);

        var quads = new List<(double D, int R, int C)>((_rows - 1) * (_cols - 1));
        for (int r = 0; r < _rows - 1; r++) for (int c = 0; c < _cols - 1; c++)
            quads.Add((pts[r * _cols + c].Depth + pts[r * _cols + c + 1].Depth + pts[(r + 1) * _cols + c].Depth + pts[(r + 1) * _cols + c + 1].Depth, r, c));
        quads.Sort((a, b) => a.D.CompareTo(b.D));
        double most = Math.Max(Math.Abs(min), Math.Abs(max));
        foreach (var (_, r, c) in quads)
        {
            int a = r * _cols + c;
            double mean = (_v[a] + _v[a + 1] + _v[a + _cols] + _v[a + _cols + 1]) / 4;
            bool sel = r >= _sel.Top && r < _sel.Bottom && c >= _sel.Left && c < _sel.Right;
            var g = new StreamGeometry();
            using (var x = g.Open()) { x.BeginFigure(pts[a].P, true, true); x.LineTo(pts[a + 1].P, true, false); x.LineTo(pts[a + _cols + 1].P, true, false); x.LineTo(pts[a + _cols].P, true, false); }
            g.Freeze();
            dc.DrawGeometry(_diff ? Heat.Diverging(most > 0 ? mean / most : 0) : Heat.Brush((mean - min) / span), sel ? SelMesh : Mesh, g);
        }
        if (_mark is { } m && m.R < _rows && m.C < _cols) dc.DrawEllipse(Ui.B("Ok"), new Pen(Bg, 2), pts[m.R * _cols + m.C].P, 6, 6);
        dc.DrawText(T($"{Num(min, span)} to {Num(max, span)} {_units}", Muted), new(10, 7));
    }
}

/// <summary>Low to high colours for table cells and surfaces: blue, teal, amber, red, all dark enough for white numbers.</summary>
public static class Heat
{
    private static readonly Color[] Stops = { Color.FromRgb(0x1B, 0x35, 0x60), Color.FromRgb(0x1F, 0x5C, 0x99), Color.FromRgb(0x1B, 0x76, 0x72), Color.FromRgb(0x8E, 0x68, 0x1C), Color.FromRgb(0x9C, 0x35, 0x39) };
    private static readonly Brush[] Cache = Enumerable.Range(0, 65).Select(i => (Brush)new SolidColorBrush(Mix(Stops, i / 64.0)).Frozen()).ToArray();
    // Difference: blue below, neutral at zero, red above.
    private static readonly Color[] Div = { Color.FromRgb(0x1F, 0x6F, 0xC4), Color.FromRgb(0x20, 0x27, 0x33), Color.FromRgb(0xB5, 0x3A, 0x40) };
    private static readonly Brush[] DivCache = Enumerable.Range(0, 65).Select(i => (Brush)new SolidColorBrush(Mix(Div, i / 64.0)).Frozen()).ToArray();

    public static Brush Brush(double f) => Cache[double.IsFinite(f) ? (int)Math.Round(Math.Clamp(f, 0, 1) * 64) : 32];
    /// <summary>-1 to 1.</summary>
    public static Brush Diverging(double f) => DivCache[double.IsFinite(f) ? (int)Math.Round((Math.Clamp(f, -1, 1) + 1) * 32) : 32];

    private static Color Mix(Color[] s, double f)
    {
        f *= s.Length - 1;
        int i = Math.Min((int)f, s.Length - 2);
        double t = f - i;
        byte L(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        return Color.FromRgb(L(s[i].R, s[i + 1].R), L(s[i].G, s[i + 1].G), L(s[i].B, s[i + 1].B));
    }
}

/// <summary>One channel for <see cref="TraceChart"/>.</summary>
public sealed record Trace(string Name, string Unit, Func<int, double> Value, Func<double, string> Format);

/// <summary>
/// Logged channels over time, one lane each on a shared time axis (never two scales in one lane). Scroll to zoom at the
/// pointer, drag to pan, double-click to see everything, click to set the cursor.
/// </summary>
public sealed class TraceChart : ChartBase
{
    private IReadOnlyList<Trace> _traces = Array.Empty<Trace>();
    private Func<int, double> _time = _ => 0;
    private int _n;
    private double _from, _to, _end;
    private IReadOnlyList<(double From, double To)> _bands = Array.Empty<(double, double)>();
    private IReadOnlyList<(double At, string Text, bool Alarm)> _markers = Array.Empty<(double, string, bool)>();
    private static readonly Pen MarkPen = new Pen(Ui.Rgb(0x94, 0xA3, 0xB8, 0xB0), 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) }.Frozen(), AlarmPen = new Pen(Ui.Rgb(0xFF, 0xA5, 0x02, 0xC0), 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) }.Frozen();
    private Point? _drag;
    private bool _moved;
    private int _hover = -1;
    private const double L = 196, R = 12, Bottom = 24;
    private static readonly Brush Band = Ui.Rgb(0x3B, 0x9E, 0xFF, 0x18);

    /// <summary>Row under the pointer, or the pinned cursor; -1 for none.</summary>
    public int CursorRow { get; private set; } = -1;
    public event Action<int>? CursorMoved;
    public bool Interactive { get; init; } = true;

    public TraceChart()
    {
        MouseWheel += (_, e) =>
        {
            if (!Interactive || _n < 2) return;
            double t = TimeAt(e.GetPosition(this).X), k = e.Delta > 0 ? 0.8 : 1.25;
            double a = t - (t - _from) * k, b = t + (_to - t) * k;
            if (b - a < 0.25) return;
            Range(a, b);
            e.Handled = true;
        };
        MouseLeftButtonDown += (_, e) => { if (!Interactive) return; if (e.ClickCount == 2) { Range(_time(0), _end); return; } _drag = e.GetPosition(this); _moved = false; CaptureMouse(); };
        MouseMove += (_, e) =>
        {
            var p = e.GetPosition(this);
            if (_drag is { } d && Interactive)
            {
                if (Math.Abs(p.X - d.X) < 3 && !_moved) return;
                _moved = true;
                double dt = (d.X - p.X) / Math.Max(1, ActualWidth - L - R) * (_to - _from);
                double w = _to - _from, a = Math.Clamp(_from + dt, _time(0), Math.Max(_time(0), _end - w));
                Range(a, a + w);
                _drag = p;
                return;
            }
            int row = p.X >= L ? NearestRow(TimeAt(p.X)) : -1;
            if (row != _hover) { _hover = row; InvalidateVisual(); CursorMoved?.Invoke(row >= 0 ? row : CursorRow); }
        };
        MouseLeftButtonUp += (_, e) =>
        {
            if (_drag != null && !_moved) { CursorRow = NearestRow(TimeAt(e.GetPosition(this).X)); InvalidateVisual(); CursorMoved?.Invoke(CursorRow); }
            _drag = null;
            ReleaseMouseCapture();
        };
        MouseLeave += (_, _) => { _hover = -1; InvalidateVisual(); CursorMoved?.Invoke(CursorRow); };
    }

    public void Show(IReadOnlyList<Trace> traces, int rows, Func<int, double> time, IReadOnlyList<(double, double)>? bands = null, double? from = null, bool keepRange = false, IReadOnlyList<(double, string, bool)>? markers = null)
    {
        (_traces, _n, _time, _bands, _markers) = (traces, rows, time, bands ?? Array.Empty<(double, double)>(), markers ?? Array.Empty<(double, string, bool)>());
        _end = rows > 0 ? time(rows - 1) : 0;
        if (!keepRange) { _from = from ?? (rows > 0 ? time(0) : 0); _to = _end; CursorRow = -1; }
        InvalidateVisual();
    }

    public void Range(double from, double to)
    {
        if (_n < 1) return;
        _from = Math.Max(_time(0), from);
        _to = Math.Min(_end, to);
        InvalidateVisual();
    }

    public void SetCursor(double t) { CursorRow = NearestRow(t); InvalidateVisual(); CursorMoved?.Invoke(CursorRow); }

    private double TimeAt(double x) => _from + (x - L) / Math.Max(1, ActualWidth - L - R) * (_to - _from);

    private int NearestRow(double t)
    {
        if (_n == 0) return -1;
        int i = FirstAt(t);
        return i > 0 && (i >= _n || t - _time(i - 1) < _time(i) - t) ? i - 1 : Math.Min(i, _n - 1);
    }

    private int FirstAt(double t) { int lo = 0, hi = _n; while (lo < hi) { int m = (lo + hi) / 2; if (_time(m) < t) lo = m + 1; else hi = m; } return lo; }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Bg, null, new Rect(RenderSize));
        double w = ActualWidth - L - R, h = ActualHeight - Bottom;
        if (w < 40 || h < 20 || _n < 2 || _traces.Count == 0 || _to <= _from) return;
        double lane = h / _traces.Count, span = _to - _from;
        double X(double t) => L + (t - _from) / span * w;
        foreach (var (a, b) in _bands)
            if (b > _from && a < _to) dc.DrawRectangle(Band, null, new Rect(new Point(Math.Max(L, X(a)), 0), new Point(Math.Min(L + w, X(b)), h)));
        foreach (var t in Ticks(_from, _to, Math.Max(2, (int)(w / 100))))
        {
            dc.DrawLine(GridPen, new(X(t), 0), new(X(t), h));
            var s = _end >= 120 ? $"{(int)t / 60}:{t % 60:00.#}" : $"{Num(t, span)} s";
            var ft = T(s, Faint);
            dc.DrawText(ft, new(Math.Clamp(X(t) - ft.Width / 2, L, L + w - ft.Width), h + 5));
        }
        int first = Math.Max(0, FirstAt(_from) - 1), last = Math.Min(_n - 1, FirstAt(_to));
        int cur = _hover >= 0 ? _hover : CursorRow;
        int px = Math.Max(2, (int)w);
        for (int i = 0; i < _traces.Count; i++)
        {
            var tr = _traces[i];
            double top = i * lane, y0 = top + 5, y1 = top + lane - 5;
            if (i > 0) dc.DrawLine(GridPen, new(0, top), new(L + w, top));
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            for (int k = first; k <= last; k++) { double v = tr.Value(k); if (!double.IsFinite(v)) continue; if (v < min) min = v; if (v > max) max = v; }
            var name = T(tr.Name, Muted, 11, true);
            name.MaxLineCount = 1; name.Trimming = TextTrimming.CharacterEllipsis;
            void DrawName(double width) { name.MaxTextWidth = Math.Max(20, width); dc.DrawText(name, new(8, top + 4)); }
            if (max < min) { DrawName(L - 52); if (lane > 32) dc.DrawText(T("no data", Faint), new(8, top + 19)); continue; }
            double shown = cur >= 0 && cur < _n ? LastFinite(tr, cur) : LastFinite(tr, last);
            var val = T(double.IsFinite(shown) ? $"{tr.Format(shown)} {tr.Unit}" : "–", Ink, lane > 46 ? 14 : 12, mono: true);
            DrawName(lane > 34 ? L - 52 : L - val.Width - 26);   // a short lane puts the value beside the name
            dc.DrawText(val, lane > 34 ? new(8, top + 19) : new(L - val.Width - 10, top + 4));
            double pad = max > min ? 0 : Math.Max(1e-6, Math.Abs(max) * 0.05 + 0.5), lo = min - pad, hi = max + pad;
            double Y(double v) => y1 - (v - lo) / (hi - lo) * (y1 - y0);
            if (lane > 46)
            {
                var a = T(tr.Format(max), Faint, 9.5); var b = T(tr.Format(min), Faint, 9.5);
                dc.DrawText(a, new(L - a.Width - 5, y0 - 3)); dc.DrawText(b, new(L - b.Width - 5, y1 - b.Height + 3));
            }
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                bool open = false;
                void To(Point p) { if (!open) { c.BeginFigure(p, false, false); open = true; } else c.LineTo(p, true, true); }
                if (last - first <= px * 2)
                    for (int k = first; k <= last; k++) { double v = tr.Value(k); if (double.IsFinite(v)) To(new(X(_time(k)), Y(v))); }
                else // more rows than pixels: draw each pixel column's low and high so no spike is lost
                    for (int p = 0, k = first; p < px && k <= last; p++)
                    {
                        double until = _from + (p + 1.0) / px * span, a = double.PositiveInfinity, b = double.NegativeInfinity;
                        for (; k <= last && _time(k) <= until; k++) { double v = tr.Value(k); if (!double.IsFinite(v)) continue; if (v < a) a = v; if (v > b) b = v; }
                        if (b >= a) { To(new(L + p, Y(a))); To(new(L + p, Y(b))); }
                    }
            }
            g.Freeze();
            dc.PushClip(new RectangleGeometry(new Rect(L, top, w, lane)));
            dc.DrawGeometry(null, Pen1, g);
            if (cur >= 0 && double.IsFinite(shown)) dc.DrawEllipse(Series1, new Pen(Bg, 1.5), new(X(_time(cur)), Y(shown)), 4, 4);
            dc.Pop();
        }
        dc.DrawLine(AxisPen, new(L, 0), new(L, h));
        // Markers, each with its name if there's room before the next one.
        double free = double.NegativeInfinity;
        foreach (var m in _markers.Where(m => m.At >= _from && m.At <= _to))
        {
            double mx = X(m.At);
            dc.DrawLine(m.Alarm ? AlarmPen : MarkPen, new(mx, 0), new(mx, h));
            if (mx < free) continue;
            var ft = T(m.Text, Ink, 10.5);
            double tx = Math.Min(mx + 4, L + w - ft.Width - 4);
            dc.DrawRoundedRectangle(Tip, null, new(tx - 3, 1, ft.Width + 6, ft.Height + 2), 2, 2);
            dc.DrawText(ft, new(tx, 2));
            free = tx + ft.Width + 8;
        }
        if (cur >= 0 && _time(cur) >= _from && _time(cur) <= _to) dc.DrawLine(CursorPen, new(X(_time(cur)), 0), new(X(_time(cur)), h));
    }

    /// <summary>Some channels refresh slower than others: show the newest value at or shortly before the row.</summary>
    private static double LastFinite(Trace t, int row)
    {
        for (int k = row; k >= 0 && k > row - 50; k--) if (double.IsFinite(t.Value(k))) return t.Value(k);
        return double.NaN;
    }
}

/// <summary>Virtual dyno curve: horsepower and torque against rpm. Both share one number scale, as on a dyno sheet.</summary>
public sealed class DynoChart : ChartBase
{
    private RayTuned.Core.DynoResult? _r;
    private int _hover = -1;
    private const double L = 48, Rt = 74, Tp = 14, Bt = 36;

    public DynoChart()
    {
        MouseMove += (_, e) =>
        {
            if (_r is not { HasData: true } r) return;
            double a = r.Curve[0].Rpm, b = r.Curve[^1].Rpm, rpm = a + (e.GetPosition(this).X - L) / Math.Max(1, ActualWidth - L - Rt) * (b - a);
            int best = 0;
            for (int i = 1; i < r.Curve.Count; i++) if (Math.Abs(r.Curve[i].Rpm - rpm) < Math.Abs(r.Curve[best].Rpm - rpm)) best = i;
            if (best != _hover) { _hover = best; InvalidateVisual(); }
        };
        MouseLeave += (_, _) => { _hover = -1; InvalidateVisual(); };
    }

    // Both lines are at the wheels, so they cross at 5,252 rpm as power and torque always do.
    private static double Torque(RayTuned.Core.DynoPoint p) => p.Rpm > 0 ? p.WheelHp * 5252 / p.Rpm : 0;

    public void Show(RayTuned.Core.DynoResult? r) { _r = r; _hover = -1; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Bg, null, new Rect(RenderSize));
        if (_r is not { HasData: true } r || r.Curve.Count < 2) return;
        double w = ActualWidth - L - Rt, h = ActualHeight - Tp - Bt;
        if (w < 60 || h < 40) return;
        double x0 = r.Curve[0].Rpm, x1 = r.Curve[^1].Rpm, top = Math.Max(r.Curve.Max(p => p.WheelHp), r.Curve.Max(Torque)) * 1.08;
        Point P(double rpm, double v) => new(L + (rpm - x0) / (x1 - x0) * w, Tp + h - Math.Max(0, v) / top * h);
        foreach (var y in Ticks(0, top, Math.Max(2, (int)(h / 45)))) { var p = P(x0, y); dc.DrawLine(GridPen, p, new(L + w, p.Y)); var ft = T($"{y:0}", Faint); dc.DrawText(ft, new(L - ft.Width - 7, p.Y - ft.Height / 2)); }
        foreach (var x in Ticks(x0, x1, Math.Max(2, (int)(w / 90)))) { var p = P(x, 0); var ft = T($"{x:0}", Faint); dc.DrawText(ft, new(p.X - ft.Width / 2, Tp + h + 4)); }
        var xt = T("rpm"); dc.DrawText(xt, new(L + (w - xt.Width) / 2, Tp + h + 18));
        void Line(Func<RayTuned.Core.DynoPoint, double> f, Pen pen, Brush dot, string label, double dy)
        {
            var g = new StreamGeometry();
            using (var c = g.Open()) { c.BeginFigure(P(r.Curve[0].Rpm, f(r.Curve[0])), false, false); foreach (var p in r.Curve.Skip(1)) c.LineTo(P(p.Rpm, f(p)), true, true); }
            g.Freeze(); dc.DrawGeometry(null, pen, g);
            var e = P(x1, f(r.Curve[^1]));
            dc.DrawEllipse(dot, null, new(e.X, e.Y), 3, 3);
            dc.DrawText(T(label, Ink), new(e.X + 7, e.Y - 8 + dy));
        }
        double endGap = Math.Abs(P(x1, r.Curve[^1].WheelHp).Y - P(x1, Torque(r.Curve[^1])).Y);
        double push = endGap < 14 ? 8 : 0; bool hpAbove = r.Curve[^1].WheelHp >= Torque(r.Curve[^1]);
        Line(p => p.WheelHp, Pen1, Series1, "Wheel hp", hpAbove ? -push : push);
        Line(Torque, Pen2, Series2, "Wheel lb-ft", hpAbove ? push : -push);
        if (_hover >= 0)
        {
            var c = r.Curve[_hover];
            double x = P(c.Rpm, 0).X;
            dc.DrawLine(CursorPen, new(x, Tp), new(x, Tp + h));
            var ft = T($"{c.Rpm:0} rpm   {c.WheelHp:0} wheel hp   {Torque(c):0} wheel lb-ft   about {c.CrankHp:0} hp at the crank", Ink, 11.5);
            double tx = Math.Clamp(x + 10, L, Math.Max(L, L + w - ft.Width - 12));
            dc.DrawRoundedRectangle(Tip, AxisPen, new(tx - 6, Tp, ft.Width + 12, ft.Height + 6), 4, 4);
            dc.DrawText(ft, new(tx, Tp + 3));
        }
    }
}
