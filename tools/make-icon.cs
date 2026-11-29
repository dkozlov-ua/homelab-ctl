// Generates the app's icon: src/HomelabCtl.App/Assets/app.ico (the window, the taskbar, the setups), the Android
// launcher icon src/HomelabCtl.Android/Resources/drawable/icon.png, and tools/app-icon-preview.png.
// Usage (from the repo root):  dotnet run tools/make-icon.cs
//
// The icon: three rack units on the accent colour of UPS Tools' palette, each with its status light.
#:package System.Drawing.Common@10.0.0
#:property TargetFramework=net10.0-windows10.0.19041.0
#:property PublishAot=false
#pragma warning disable CA1416 // Windows-only APIs; this tool only runs on Windows.

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

var root = Directory.GetCurrentDirectory();
var icoPath = Path.Combine(root, "src", "HomelabCtl.App", "Assets", "app.ico");
var androidPath = Path.Combine(root, "src", "HomelabCtl.Android", "Resources", "drawable", "icon.png");
var previewPath = Path.Combine(root, "tools", "app-icon-preview.png");
Directory.CreateDirectory(Path.GetDirectoryName(icoPath)!);
Directory.CreateDirectory(Path.GetDirectoryName(androidPath)!);

int[] sizes = [16, 20, 24, 32, 40, 48, 64, 256];
var frames = sizes.Select(s => (Size: s, Bitmap: Render(s))).ToList();
WriteIco(icoPath, frames);
using (var android = Render(192)) android.Save(androidPath, ImageFormat.Png);

using (var preview = new Bitmap(sizes.Sum() + 10 * sizes.Length + 10, 276))
using (var g = Graphics.FromImage(preview))
{
    g.Clear(Color.FromArgb(0xF3, 0xF4, 0xF6));
    var x = 10;
    foreach (var (size, bitmap) in frames)
    {
        g.DrawImageUnscaled(bitmap, x, 266 - size);
        x += size + 10;
    }
    preview.Save(previewPath, ImageFormat.Png);
}
Console.WriteLine($"Wrote {icoPath}, {androidPath} and {previewPath}");

static Bitmap Render(int size)
{
    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    g.Clear(Color.Transparent);

    float s = size;
    using (var background = Rounded(new RectangleF(0, 0, s, s), s * 0.22f))
    using (var fill = new LinearGradientBrush(new PointF(0, 0), new PointF(0, s), Color.FromArgb(0x14, 0x8C, 0xAB), Color.FromArgb(0x0E, 0x74, 0x90)))
        g.FillPath(fill, background);

    // Three rack units; at 16 px only two fit legibly.
    var units = size <= 16 ? 2 : 3;
    var margin = s * 0.18f;
    var gap = s * (size <= 24 ? 0.08f : 0.06f);
    var height = (s - 2 * margin - gap * (units - 1)) / units;
    using var white = new SolidBrush(Color.White);
    using var light = new SolidBrush(Color.FromArgb(0x4C, 0xD9, 0x64));
    for (var i = 0; i < units; i++)
    {
        var y = margin + i * (height + gap);
        using (var unit = Rounded(new RectangleF(margin, y, s - 2 * margin, height), height * 0.25f))
            g.FillPath(white, unit);
        var dot = Math.Max(2f, height * 0.36f);
        g.FillEllipse(light, s - margin - height * 0.3f - dot, y + (height - dot) / 2, dot, dot);
    }
    return bmp;
}

static GraphicsPath Rounded(RectangleF r, float radius)
{
    var path = new GraphicsPath();
    var d = radius * 2;
    path.AddArc(r.X, r.Y, d, d, 180, 90);
    path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
    path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
    path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
    path.CloseFigure();
    return path;
}

static void WriteIco(string path, List<(int Size, Bitmap Bitmap)> frames)
{
    var images = frames.Select(f =>
    {
        using var ms = new MemoryStream();
        f.Bitmap.Save(ms, ImageFormat.Png);
        return (f.Size, Data: ms.ToArray());
    }).ToList();

    using var file = File.Create(path);
    using var w = new BinaryWriter(file);
    w.Write((short)0);
    w.Write((short)1);
    w.Write((short)images.Count);
    var offset = 6 + 16 * images.Count;
    foreach (var (size, data) in images)
    {
        w.Write((byte)(size >= 256 ? 0 : size));
        w.Write((byte)(size >= 256 ? 0 : size));
        w.Write((byte)0);
        w.Write((byte)0);
        w.Write((short)1);
        w.Write((short)32);
        w.Write(data.Length);
        w.Write(offset);
        offset += data.Length;
    }
    foreach (var (_, data) in images) w.Write(data);
}
