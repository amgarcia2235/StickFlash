using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace StickFlash.App;

/// <summary>The app icon, drawn in code like the Mac's AppIconView: blue-violet tile, white chip, yellow bolt.</summary>
static class AppIcon
{
    static readonly Dictionary<int, BitmapSource> Cache = new();

    public static BitmapSource Image(int size)
    {
        if (Cache.TryGetValue(size, out var hit)) return hit;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 1024.0, size / 1024.0));

            // Tile
            var tile = new LinearGradientBrush(Color.FromRgb(51, 107, 242), Color.FromRgb(92, 51, 204), new Point(0, 0), new Point(1, 1));
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(50, 0, 0, 0)), null, new Rect(100, 116, 824, 824), 190, 190);
            dc.DrawRoundedRectangle(tile, null, new Rect(100, 100, 824, 824), 190, 190);

            // Memory chip: body, die and pins
            var white = new SolidColorBrush(Color.FromArgb(242, 255, 255, 255));
            var pin = new Pen(white, 26) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var body = new Rect(322, 302, 380, 380);
            for (var i = 0; i < 4; i++)
            {
                var p = body.Left + 70 + i * 80;
                dc.DrawLine(pin, new Point(p, body.Top - 60), new Point(p, body.Top));
                dc.DrawLine(pin, new Point(p, body.Bottom), new Point(p, body.Bottom + 60));
                var q = body.Top + 70 + i * 80;
                dc.DrawLine(pin, new Point(body.Left - 60, q), new Point(body.Left, q));
                dc.DrawLine(pin, new Point(body.Right, q), new Point(body.Right + 60, q));
            }
            dc.DrawRoundedRectangle(white, null, body, 48, 48);
            dc.DrawRoundedRectangle(tile, null, new Rect(body.Left + 90, body.Top + 90, body.Width - 180, body.Height - 180), 22, 22);

            // Bolt
            var bolt = new StreamGeometry();
            using (var g = bolt.Open())
            {
                g.BeginFigure(new Point(790, 560), true, true);
                g.PolyLineTo(new[]
                {
                    new Point(640, 790), new Point(735, 790), new Point(700, 960),
                    new Point(870, 715), new Point(770, 715), new Point(840, 560),
                }, true, true);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)), null, Offset(bolt, 0, 10));
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(255, 209, 64)), new Pen(new SolidColorBrush(Color.FromRgb(230, 170, 30)), 8), bolt);
            dc.Pop();
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        Cache[size] = bmp;
        return bmp;
    }

    static Geometry Offset(Geometry g, double x, double y)
    {
        var copy = g.Clone();
        copy.Transform = new TranslateTransform(x, y);
        return copy;
    }
}
