using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace RayTuned.App;

/// <summary>A 3D surface of a table, coloured like the grid. Drag to turn it, scroll to zoom.</summary>
public sealed class SurfaceGraph : Border
{
    private readonly Viewport3D _view = new() { ClipToBounds = true };
    private readonly ModelVisual3D _model = new();
    private readonly AxisAngleRotation3D _yaw = new(new Vector3D(0, 1, 0), -35);
    private readonly AxisAngleRotation3D _pitch = new(new Vector3D(1, 0, 0), 0);
    private readonly PerspectiveCamera _camera = new() { FieldOfView = 40 };
    private Point? _drag;
    private double _distance = 2.6;
    private readonly TextBlock _hint;

    public static readonly GradientStopCollection HeatStops = new()
    {
        new GradientStop(Color.FromRgb(0x2F, 0x4F, 0xC8), 0.0),
        new GradientStop(Color.FromRgb(0x22, 0xA6, 0xC8), 0.25),
        new GradientStop(Color.FromRgb(0x2F, 0xB5, 0x5A), 0.5),
        new GradientStop(Color.FromRgb(0xD8, 0xC2, 0x2A), 0.75),
        new GradientStop(Color.FromRgb(0xD8, 0x45, 0x2F), 1.0),
    };

    public SurfaceGraph()
    {
        Background = new SolidColorBrush(Color.FromRgb(0x18, 0x1B, 0x21));
        CornerRadius = new CornerRadius(8);
        var grid = new Grid();
        _view.Camera = _camera;
        var lights = new Model3DGroup();
        lights.Children.Add(new AmbientLight(Color.FromRgb(0x90, 0x90, 0x90)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0x80, 0x80, 0x80), new Vector3D(-0.4, -1, -0.6)));
        _view.Children.Add(new ModelVisual3D { Content = lights });
        var rot = new Transform3DGroup();
        rot.Children.Add(new RotateTransform3D(_yaw));
        rot.Children.Add(new RotateTransform3D(_pitch));
        _model.Transform = rot;
        _view.Children.Add(_model);
        grid.Children.Add(_view);
        _hint = new TextBlock
        {
            Text = "Drag to turn · scroll to zoom",
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA2, 0xAF)), FontSize = 11,
            Margin = new Thickness(10, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        grid.Children.Add(_hint);
        Child = grid;
        UpdateCamera();
        // WPF's field of view is horizontal: widen it on wide, short panels so the whole surface fits.
        SizeChanged += (_, _) =>
        {
            double aspect = ActualHeight > 1 ? ActualWidth / ActualHeight : 1;
            double vfov = 30 * Math.PI / 180;
            _camera.FieldOfView = Math.Clamp(2 * Math.Atan(Math.Tan(vfov / 2) * aspect) * 180 / Math.PI, 30, 130);
        };

        MouseLeftButtonDown += (_, e) => { _drag = e.GetPosition(this); CaptureMouse(); };
        MouseLeftButtonUp += (_, _) => { _drag = null; ReleaseMouseCapture(); };
        MouseMove += (_, e) =>
        {
            if (_drag is not Point p) return;
            var now = e.GetPosition(this);
            _yaw.Angle += (now.X - p.X) * 0.5;
            _pitch.Angle = Math.Clamp(_pitch.Angle + (now.Y - p.Y) * 0.3, -30, 50);
            _drag = now;
        };
        MouseWheel += (_, e) =>
        {
            _distance = Math.Clamp(_distance - e.Delta / 1200.0, 1.6, 6);
            UpdateCamera();
        };
    }

    private void UpdateCamera()
    {
        var dir = new Vector3D(0, -0.75, -1);
        dir.Normalize();
        _camera.Position = new Point3D(0, 0.12, 0) - dir * _distance;
        _camera.LookDirection = dir;
        _camera.UpDirection = new Vector3D(0, 1, 0);
    }

    /// <summary>Draws [values] (rows × cols, row by row). Rows run front to back, columns left to right.</summary>
    public void Show(double[] values, int rows, int cols)
    {
        if (rows < 2 || cols < 2) { _model.Content = null; return; }
        var finite = values.Where(double.IsFinite).DefaultIfEmpty(0).ToArray();
        double min = finite.Min(), max = finite.Max(), span = max > min ? max - min : 1;
        var mesh = new MeshGeometry3D();
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                double v = values[r * cols + c];
                double f = double.IsFinite(v) ? (v - min) / span : 0;
                mesh.Positions.Add(new Point3D((double)c / (cols - 1) - 0.5, f * 0.55, (double)r / (rows - 1) - 0.5));
                mesh.TextureCoordinates.Add(new Point(Math.Clamp(f, 0.001, 0.999), 0.5));
            }
        for (int r = 0; r < rows - 1; r++)
            for (int c = 0; c < cols - 1; c++)
            {
                int a = r * cols + c, b = a + 1, d = a + cols, e = d + 1;
                mesh.TriangleIndices.Add(a); mesh.TriangleIndices.Add(d); mesh.TriangleIndices.Add(b);
                mesh.TriangleIndices.Add(b); mesh.TriangleIndices.Add(d); mesh.TriangleIndices.Add(e);
            }
        mesh.Freeze();
        var brush = new LinearGradientBrush(HeatStops, new Point(0, 0.5), new Point(1, 0.5));
        brush.Freeze();
        var front = new MaterialGroup();
        front.Children.Add(new DiffuseMaterial(brush));
        front.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF))));
        _model.Content = new GeometryModel3D(mesh, front) { BackMaterial = new DiffuseMaterial(brush) };
    }

    public void Clear() => _model.Content = null;
}

/// <summary>A simple line chart for 2D tables (values against the axis).</summary>
public sealed class LineChart : FrameworkElement
{
    private double[] _x = Array.Empty<double>(), _y = Array.Empty<double>();
    private string _xUnits = "", _yUnits = "";
    private Func<double, string> _fmt = v => v.ToString("0.##", CultureInfo.InvariantCulture);
    private static readonly Pen AxisPen = new(new SolidColorBrush(Color.FromRgb(0x34, 0x3A, 0x47)), 1);
    private static readonly Pen LinePen = new(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), 2);
    private static readonly Brush Dot = new SolidColorBrush(Color.FromRgb(0x93, 0xC5, 0xFD));
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x9A, 0xA2, 0xAF));

    public void Show(double[] x, double[] y, string xUnits, string yUnits, Func<double, string> fmt)
    {
        _x = x;
        _y = y;
        _xUnits = xUnits;
        _yUnits = yUnits;
        _fmt = fmt;
        InvalidateVisual();
    }

    private FormattedText T(string s) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x18, 0x1B, 0x21)), null, new Rect(RenderSize), 8, 8);
        if (_y.Length < 2) return;
        double l = 60, t = 14, r = RenderSize.Width - 16, b = RenderSize.Height - 30;
        if (r <= l || b <= t) return;
        double xmin = _x.Min(), xmax = _x.Max(), ymin = _y.Min(), ymax = _y.Max();
        if (xmax == xmin) xmax = xmin + 1;
        if (ymax == ymin) { ymax += 1; ymin -= 1; }
        double pad = (ymax - ymin) * 0.08;
        ymin -= pad; ymax += pad;
        Point P(double x, double y) => new(l + (x - xmin) / (xmax - xmin) * (r - l), b - (y - ymin) / (ymax - ymin) * (b - t));
        dc.DrawLine(AxisPen, new Point(l, b), new Point(r, b));
        dc.DrawLine(AxisPen, new Point(l, t), new Point(l, b));
        for (int k = 0; k <= 4; k++)
        {
            double y = ymin + (ymax - ymin) * k / 4;
            var p = P(xmin, y);
            dc.DrawLine(AxisPen, new Point(l, p.Y), new Point(r, p.Y));
            var ft = T(_fmt(y));
            dc.DrawText(ft, new Point(l - ft.Width - 6, p.Y - ft.Height / 2));
        }
        var lx = T($"{_fmt(xmin)}  →  {_fmt(xmax)} {_xUnits}");
        dc.DrawText(lx, new Point(l, b + 8));
        if (_yUnits.Length > 0) dc.DrawText(T(_yUnits), new Point(l + 6, t - 2));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(_x[0], _y[0]), false, false);
            for (int i = 1; i < _y.Length; i++) ctx.LineTo(P(_x[i], _y[i]), true, true);
        }
        dc.DrawGeometry(null, LinePen, g);
        for (int i = 0; i < _y.Length; i++) dc.DrawEllipse(Dot, null, P(_x[i], _y[i]), 3, 3);
    }
}
