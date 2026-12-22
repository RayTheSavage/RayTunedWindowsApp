using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RayTuned.Core;

namespace RayTuned.App;

/// <summary>Two pulls over each other, one lane per channel. Both lines in a lane share its scale, and every lane shares the bottom axis.</summary>
public sealed class CompareChart : ChartBase
{
    private IReadOnlyList<CompareLane> _lanes = Array.Empty<CompareLane>();
    private string _xName = "", _xFormat = "0", _a = "", _b = "";
    private int _hover = -1;
    private const double L = 210, R = 14, Top = 26, Bottom = 38;

    public CompareChart()
    {
        MouseMove += (_, e) =>
        {
            if (_lanes.Count == 0) return;
            var x = _lanes[0].X;
            double px = e.GetPosition(this).X;
            int i = px < L ? -1 : Math.Clamp((int)Math.Round((px - L) / Math.Max(1, ActualWidth - L - R) * (x.Length - 1)), 0, x.Length - 1);
            if (i != _hover) { _hover = i; InvalidateVisual(); }
        };
        MouseLeave += (_, _) => { _hover = -1; InvalidateVisual(); };
    }

    public void Show(IReadOnlyList<CompareLane> lanes, string xName, string xFormat, string a, string b)
    {
        (_lanes, _xName, _xFormat, _a, _b) = (lanes, xName, xFormat, a, b);
        _hover = -1;
        InvalidateVisual();
    }

    private static double Least(string role) => role switch
    {
        "boost" or "targetBoost" => 5, "afrRatio" => 1.5, "timing" => 8, "fbkc" or "flkc" => 3, "dam" => 0.2, "load" => 0.5, "maf" => 40, "speed" => 10, "rpm" => 500, "rail" => 300, _ => 20,
    };

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Bg, null, new Rect(RenderSize));
        double w = ActualWidth - L - R, h = ActualHeight - Top - Bottom;
        if (_lanes.Count == 0 || w < 60 || h < 40) return;
        // Which line is which.
        double kx = 10;
        foreach (var (pen, name) in new[] { (Pen1, _a), (Pen2, _b) })
        {
            var ft = T(name, Ink, 11.5);
            ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis; ft.MaxTextWidth = Math.Max(60, (ActualWidth - 90) / 2);
            dc.DrawLine(pen, new(kx, 13), new(kx + 18, 13)); dc.DrawText(ft, new(kx + 24, 5));
            kx += 46 + ft.Width;
        }
        var x = _lanes[0].X;
        double x0 = x[0], x1 = x[^1], lane = h / _lanes.Count;
        double X(double v) => L + (v - x0) / (x1 - x0) * w;
        foreach (var t in Ticks(x0, x1, Math.Max(2, (int)(w / 90))))
        {
            dc.DrawLine(GridPen, new(X(t), Top), new(X(t), Top + h));
            var ft = T(Num(t, x1 - x0), Faint);
            dc.DrawText(ft, new(Math.Clamp(X(t) - ft.Width / 2, L, L + w - ft.Width), Top + h + 4));
        }
        var xt = T(_xName); dc.DrawText(xt, new(L + (w - xt.Width) / 2, Top + h + 19));
        for (int i = 0; i < _lanes.Count; i++)
        {
            var l = _lanes[i];
            double top = Top + i * lane, y0 = top + 6, y1 = top + lane - 6;
            dc.DrawLine(GridPen, new(0, top), new(L + w, top));
            var fin = l.A.Concat(l.B).Where(double.IsFinite).ToArray();
            double min = fin.Min(), max = fin.Max(), lo = min, hi = max, least = Least(l.Role);
            // Two flat lines shouldn't look like a storm: a lane never zooms in past what matters. Knock and DAM hang from their best value.
            if (hi - lo < least) { if (l.Role is "fbkc" or "flkc" or "dam") lo = hi - least; else { double mid = (lo + hi) / 2; lo = mid - least / 2; hi = mid + least / 2; } }
            double Y(double v) => y1 - (v - lo) / (hi - lo) * (y1 - y0);
            var name = T(l.Name, Muted, 11, true); name.MaxLineCount = 1; name.Trimming = TextTrimming.CharacterEllipsis; name.MaxTextWidth = L - 54;
            dc.DrawText(name, new(8, top + 5));
            string F(double v) => v.ToString(l.Format, CultureInfo.InvariantCulture);
            if (lane > 46) { var a = T(F(hi), Faint, 9.5); var b = T(F(lo), Faint, 9.5); dc.DrawText(a, new(L - a.Width - 5, y0 - 3)); dc.DrawText(b, new(L - b.Width - 5, y1 - b.Height + 3)); }
            // Both values at the pointer, or the peaks when it's away, each beside its own colour.
            double At(double[] v) => _hover >= 0 ? v[_hover] : l.Role is "fbkc" or "flkc" or "dam" ? v.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Min() : v.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Max();
            double vx = 8;
            foreach (var (brush, v) in new[] { (Series1, At(l.A)), (Series2, At(l.B)) })
            {
                var ft = T(double.IsFinite(v) ? F(v) : "–", Ink, lane > 46 ? 13 : 11.5, mono: true);
                double vy = lane > 38 ? top + 21 : top + 5;
                if (lane <= 38) break;
                dc.DrawRectangle(brush, null, new(vx, vy + ft.Height / 2 - 4, 8, 8)); dc.DrawText(ft, new(vx + 13, vy));
                vx += 24 + ft.Width;
            }
            if (lane > 38) dc.DrawText(T(l.Unit, Faint, 10.5), new(vx, top + 24));
            dc.PushClip(new RectangleGeometry(new Rect(L, top, w, lane)));
            void Line(double[] v, Pen pen)
            {
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    bool open = false;
                    for (int k = 0; k < v.Length; k++)
                    {
                        if (!double.IsFinite(v[k])) { open = false; continue; }
                        var p = new Point(X(l.X[k]), Y(v[k]));
                        if (open) c.LineTo(p, true, true); else { c.BeginFigure(p, false, false); open = true; }
                    }
                }
                g.Freeze(); dc.DrawGeometry(null, pen, g);
            }
            Line(l.A, Pen1); Line(l.B, Pen2);
            if (_hover >= 0)
                foreach (var (brush, v) in new[] { (Series1, l.A[_hover]), (Series2, l.B[_hover]) })
                    if (double.IsFinite(v)) dc.DrawEllipse(brush, new Pen(Bg, 1.5), new(X(l.X[_hover]), Y(v)), 4, 4);
            dc.Pop();
        }
        dc.DrawLine(AxisPen, new(L, Top), new(L, Top + h));
        dc.DrawLine(AxisPen, new(L, Top + h), new(L + w, Top + h));
        if (_hover >= 0)
        {
            double px = X(x[_hover]);
            dc.DrawLine(CursorPen, new(px, Top), new(px, Top + h));
            var ft = T(x[_hover].ToString(_xFormat, CultureInfo.InvariantCulture), Ink, 11.5);
            double tx = Math.Clamp(px - ft.Width / 2, L, L + w - ft.Width);
            dc.DrawRoundedRectangle(Tip, AxisPen, new(tx - 6, Top + h + 2, ft.Width + 12, ft.Height + 4), 3, 3); dc.DrawText(ft, new(tx, Top + h + 4));
        }
    }
}

/// <summary>One channel against another, a dot for each sample, coloured by a third if one is picked.</summary>
public sealed class ScatterChart : ChartBase
{
    public sealed record Axis(string Name, string Unit, double[] V) { public string Label => Unit.Length > 0 ? $"{Name} ({Unit})" : Name; }

    private Axis? _x, _y, _c;
    private int[] _rows = Array.Empty<int>();
    private bool _average;
    private double _x0, _x1, _y0, _y1, _c0, _c1;
    private int _hover = -1;
    private const double L = 62, R = 18, Top = 26, Bottom = 40;
    // One hue, dim to bright. The dimmest still stands clear of the background.
    private static readonly Brush[] Ramp = Enumerable.Range(0, 12).Select(i => (Brush)Ui.Rgb((byte)(0x2A + (0xCF - 0x2A) * i / 11), (byte)(0x5A + (0xE8 - 0x5A) * i / 11), (byte)(0x96 + (0xFF - 0x96) * i / 11), 0xD8)).ToArray();
    private static readonly Brush Dot = Ui.Rgb(0x3B, 0x9E, 0xFF, 0x96);

    /// <summary>A dot was clicked: its row in the log.</summary>
    public event Action<int>? Picked;

    public ScatterChart()
    {
        MouseMove += (_, e) => { int i = Near(e.GetPosition(this)); if (i != _hover) { _hover = i; Cursor = i >= 0 ? Cursors.Hand : null; InvalidateVisual(); } };
        MouseLeave += (_, _) => { _hover = -1; InvalidateVisual(); };
        MouseLeftButtonUp += (_, e) => { int i = Near(e.GetPosition(this)); if (i >= 0) Picked?.Invoke(i); };
    }

    public void Show(Axis? x, Axis? y, Axis? colour, Func<int, bool> include, bool average)
    {
        (_x, _y, _c, _average, _hover) = (x, y, colour, average, -1);
        _rows = x == null || y == null ? Array.Empty<int>() : Enumerable.Range(0, x.V.Length).Where(r => double.IsFinite(x.V[r]) && double.IsFinite(y.V[r]) && (colour == null || double.IsFinite(colour.V[r])) && include(r)).ToArray();
        if (_rows.Length > 40_000) { int step = _rows.Length / 40_000 + 1; _rows = _rows.Where((_, i) => i % step == 0).ToArray(); }
        if (_rows.Length > 0)
        {
            (double, double) Range(double[] v, double room) { double a = double.PositiveInfinity, b = double.NegativeInfinity; foreach (var r in _rows) { a = Math.Min(a, v[r]); b = Math.Max(b, v[r]); } double p = b > a ? (b - a) * room : Math.Max(0.5, Math.Abs(a) * 0.05); return (a - p, b + p); }
            (_x0, _x1) = Range(x!.V, 0.03); (_y0, _y1) = Range(y!.V, 0.05);
            if (colour != null) (_c0, _c1) = Range(colour.V, 0);
        }
        InvalidateVisual();
    }

    public int Count => _rows.Length;

    private double W => Math.Max(1, ActualWidth - L - R);
    private double H => Math.Max(1, ActualHeight - Top - Bottom);
    private Point P(double x, double y) => new(L + (x - _x0) / (_x1 - _x0) * W, Top + H - (y - _y0) / (_y1 - _y0) * H);

    private int Near(Point m)
    {
        int best = -1; double d = 13 * 13;
        foreach (var r in _rows) { var v = P(_x!.V[r], _y!.V[r]) - m; double q = v.LengthSquared; if (q < d) { d = q; best = r; } }
        return best;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Bg, null, new Rect(RenderSize));
        if (_rows.Length == 0 || _x == null || _y == null || ActualWidth < 160 || ActualHeight < 120) return;
        foreach (var y in Ticks(_y0, _y1, Math.Max(2, (int)(H / 50)))) { var p = P(_x0, y); dc.DrawLine(GridPen, p, new(L + W, p.Y)); var ft = T(Num(y, _y1 - _y0), Faint); dc.DrawText(ft, new(L - ft.Width - 7, p.Y - ft.Height / 2)); }
        foreach (var x in Ticks(_x0, _x1, Math.Max(2, (int)(W / 90)))) { var p = P(x, _y0); dc.DrawLine(GridPen, new(p.X, Top), p); var ft = T(Num(x, _x1 - _x0), Faint); dc.DrawText(ft, new(p.X - ft.Width / 2, Top + H + 4)); }
        dc.DrawLine(AxisPen, new(L, Top), new(L, Top + H)); dc.DrawLine(AxisPen, new(L, Top + H), new(L + W, Top + H));
        var xt = T(_x.Label); dc.DrawText(xt, new(L + (W - xt.Width) / 2, Top + H + 21));
        dc.DrawText(T(_y.Label), new(10, 6));

        // All dots of one colour are one shape, so tens of thousands still draw at once.
        var groups = new StreamGeometry[_c == null ? 1 : Ramp.Length];
        var open = groups.Select((_, i) => (groups[i] = new StreamGeometry()).Open()).ToArray();
        double s = _rows.Length > 8000 ? 1.4 : 1.9;
        foreach (var r in _rows)
        {
            int g = _c == null ? 0 : Math.Clamp((int)((_c.V[r] - _c0) / (_c1 - _c0) * Ramp.Length), 0, Ramp.Length - 1);
            var p = P(_x.V[r], _y.V[r]);
            open[g].BeginFigure(new(p.X - s, p.Y - s), true, true); open[g].LineTo(new(p.X + s, p.Y - s), false, false); open[g].LineTo(new(p.X + s, p.Y + s), false, false); open[g].LineTo(new(p.X - s, p.Y + s), false, false);
        }
        for (int i = 0; i < groups.Length; i++) { open[i].Close(); groups[i].FillRule = FillRule.Nonzero; groups[i].Freeze(); dc.DrawGeometry(_c == null ? Dot : Ramp[i], null, groups[i]); }

        double kx = ActualWidth - R;
        if (_c != null)
        {
            var hi = T(Num(_c1, _c1 - _c0), Muted, 10.5); var lo = T(Num(_c0, _c1 - _c0), Muted, 10.5); var nm = T(_c.Label);
            kx -= hi.Width; dc.DrawText(hi, new(kx, 7)); kx -= Ramp.Length * 8 + 6;
            for (int i = 0; i < Ramp.Length; i++) dc.DrawRectangle(Ramp[i], null, new(kx + i * 8, 9, 8, 9));
            kx -= lo.Width + 6; dc.DrawText(lo, new(kx, 7)); kx -= nm.Width + 10; dc.DrawText(nm, new(kx, 6)); kx -= 18;
        }
        if (_average)
        {
            // The average in each of 30 steps across, where there's enough to average.
            var sum = new double[30]; var n = new int[30];
            foreach (var r in _rows) { int b = Math.Clamp((int)((_x.V[r] - _x0) / (_x1 - _x0) * 30), 0, 29); sum[b] += _y.V[r]; n[b]++; }
            var pts = Enumerable.Range(0, 30).Where(b => n[b] >= 5).Select(b => P(_x0 + (b + 0.5) / 30 * (_x1 - _x0), sum[b] / n[b])).ToList();
            if (pts.Count > 1)
            {
                var g = new StreamGeometry(); using (var c = g.Open()) { c.BeginFigure(pts[0], false, false); c.PolyLineTo(pts.Skip(1).ToList(), true, true); } g.Freeze();
                dc.DrawGeometry(null, new Pen(Bg, 5), g); dc.DrawGeometry(null, new Pen(Series2, 2.2) { LineJoin = PenLineJoin.Round }, g);
                var ft = T("Average"); kx -= ft.Width; dc.DrawText(ft, new(kx, 6)); dc.DrawLine(new Pen(Series2, 2.2), new(kx - 24, 14), new(kx - 6, 14));
            }
        }
        if (_hover >= 0)
        {
            var p = P(_x.V[_hover], _y.V[_hover]);
            dc.DrawEllipse(Series1, new Pen(Ink, 1.5), p, 5, 5);
            string V(Axis a) => $"{Num(a.V[_hover], (a == _x ? _x1 - _x0 : a == _y ? _y1 - _y0 : _c1 - _c0) / 20)} {a.Unit}".Trim();
            var ft = T($"{V(_y)}   at {V(_x)}" + (_c != null ? $"   {_c.Name}: {V(_c)}" : ""), Ink, 11.5);
            double tx = Math.Clamp(p.X + 12, L, Math.Max(L, L + W - ft.Width - 10)), ty = Math.Clamp(p.Y - 30, Top + 2, Top + H - 24);
            dc.DrawRoundedRectangle(Tip, AxisPen, new(tx - 6, ty - 3, ft.Width + 12, ft.Height + 6), 4, 4); dc.DrawText(ft, new(tx, ty));
        }
    }
}
