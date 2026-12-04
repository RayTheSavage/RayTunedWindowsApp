// Draws the RayTuned mark (same shapes as TuneLink/website/icon.svg) and writes a multi-size icon.ico.
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

var outDir = args.Length > 0 ? args[0] : ".";
Directory.CreateDirectory(outDir);

// [path, colour] in the 108-unit Android adaptive-icon space; the icon shows the 72-unit square at (18,18).
(string Path, string Color)[] lines =
{
    ("M30,74 C42,74 46,74 52,66 S62,56 74,56", "#3B82F6"),
    ("M32,67 C44,67 48,67 54,59 S64,49 76,49", "#1FC2D0"),
    ("M34,60 C46,60 50,60 56,52 S66,42 78,42", "#F5C431"),
    ("M36,53 C48,53 52,53 58,45 S68,35 80,35", "#F2553D"),
};

BitmapSource Render(int px)
{
    var dv = new DrawingVisual();
    using (var dc = dv.RenderOpen())
    {
        double s = px / 72.0;
        dc.PushTransform(new ScaleTransform(s, s));
        dc.PushTransform(new TranslateTransform(-18, -18));
        var bg = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute, Center = new Point(48, 40), GradientOrigin = new Point(48, 40), RadiusX = 80, RadiusY = 80,
            GradientStops = { new((Color)ColorConverter.ConvertFromString("#262D3D"), 0), new((Color)ColorConverter.ConvertFromString("#121621"), .6), new((Color)ColorConverter.ConvertFromString("#090B10"), 1) },
        };
        dc.DrawRoundedRectangle(bg, null, new Rect(18, 18, 72, 72), 18, 18);
        // Small sizes get slightly thicker lines so they stay readable.
        double w = px <= 24 ? 6.2 : px <= 48 ? 5.6 : 5;
        foreach (var (path, color) in lines)
        {
            var pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawGeometry(null, pen, Geometry.Parse(path));
        }
        dc.DrawEllipse(Brushes.White, null, new Point(58, 45), px <= 24 ? 5 : 4.2, px <= 24 ? 5 : 4.2);
    }
    var bmp = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
    bmp.Render(dv);
    return bmp;
}

byte[] Png(BitmapSource b)
{
    var enc = new PngBitmapEncoder();
    enc.Frames.Add(BitmapFrame.Create(b));
    using var ms = new MemoryStream();
    enc.Save(ms);
    return ms.ToArray();
}

int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
var pngs = sizes.Select(s => Png(Render(s))).ToList();

// ICO with PNG-compressed entries (supported since Windows Vista).
using (var f = File.Create(Path.Combine(outDir, "icon.ico")))
using (var w = new BinaryWriter(f))
{
    w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
    int offset = 6 + 16 * sizes.Length;
    for (int i = 0; i < sizes.Length; i++)
    {
        w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
        w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
        w.Write((byte)0); w.Write((byte)0);
        w.Write((ushort)1); w.Write((ushort)32);
        w.Write(pngs[i].Length);
        w.Write(offset);
        offset += pngs[i].Length;
    }
    foreach (var p in pngs) w.Write(p);
}

// Preview: every size side by side on dark and light backgrounds.
var sheet = new DrawingVisual();
using (var dc = sheet.RenderOpen())
{
    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x20, 0x22, 0x28)), null, new Rect(0, 0, 900, 300));
    dc.DrawRectangle(Brushes.White, null, new Rect(0, 300, 900, 300));
    for (int row = 0; row < 2; row++)
    {
        double x = 20;
        foreach (var s in sizes)
        {
            var img = Render(s);
            dc.DrawImage(img, new Rect(x, row * 300 + 150 - s / 2.0, s, s));
            x += s + 18;
        }
    }
}
var sheetBmp = new RenderTargetBitmap(900, 600, 96, 96, PixelFormats.Pbgra32);
sheetBmp.Render(sheet);
File.WriteAllBytes(Path.Combine(outDir, "preview.png"), Png(sheetBmp));
File.WriteAllBytes(Path.Combine(outDir, "icon-512.png"), Png(Render(512)));
Console.WriteLine($"Wrote icon.ico ({string.Join(", ", sizes)} px), preview.png and icon-512.png to {Path.GetFullPath(outDir)}");
