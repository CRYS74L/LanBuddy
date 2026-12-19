using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LanPod.Controls;

/// <summary>Gaussian alpha mask for a CSS-style black box shadow, independent of the child visual.</summary>
internal static class CardShadow
{
    private readonly record struct Shape(int Width, int Height, int Radius, int Blur, byte Alpha, bool Inset);
    [ThreadStatic] private static Dictionary<Shape, BitmapSource[,]>? _cache;

    internal static void Draw(DrawingContext dc, Rect box, double radius, byte alpha,
        CardShadowKind kind = CardShadowKind.Card)
    {
        var (blur, offset) = kind switch
        {
            CardShadowKind.Duration => (14, 3),
            CardShadowKind.Inset or CardShadowKind.Indicator => (5, 0),
            _ => (12, 2)
        };
        var inset = kind == CardShadowKind.Inset;
        var pad = 2 * blur;
        // Beyond four standard deviations the straight edges are uniform. Stretch
        // only that region, keeping the corners and both sides of short pills intact.
        int r = (int)Math.Round(radius), cap = r + pad;
        int Limit(double length) => Math.Clamp((int)Math.Round(length), 1, cap * 2 + 2);
        var shape = new Shape(Limit(box.Width), Limit(box.Height), r, blur, alpha, inset);
        var cache = _cache ??= new();
        if (!cache.TryGetValue(shape, out var tiles))
        {
            if (cache.Count >= 96) cache.Remove(cache.Keys.First());
            cache[shape] = tiles = CreateTiles(shape);
        }

        var face = new RectangleGeometry(box, radius, radius);
        if (inset) dc.PushClip(face);
        else
        {
            var outside = new GeometryGroup { FillRule = FillRule.EvenOdd };
            outside.Children.Add(new RectangleGeometry(Rect.Inflate(box, pad + offset, pad + offset)));
            outside.Children.Add(face);
            dc.PushClip(outside);
        }
        box.Offset(0, offset);
        double[] Cuts(double start, double length, int pixels) => pixels <= 2 * cap
            ? [start - pad, start + length + pad]
            : [start - pad, start + cap, start + length - cap, start + length + pad];
        var x = Cuts(box.X, box.Width, shape.Width);
        var y = Cuts(box.Y, box.Height, shape.Height);
        dc.PushGuidelineSet(new GuidelineSet(x, y));
        for (int j = 0; j < y.Length - 1; j++)
        for (int i = 0; i < x.Length - 1; i++)
        {
            if (i == 1 && j == 1) continue;
            dc.DrawImage(tiles[i, j], new Rect(x[i], y[j], x[i + 1] - x[i], y[j + 1] - y[j]));
        }
        dc.Pop();
        dc.Pop();
    }

    private static BitmapSource[,] CreateTiles(Shape shape)
    {
        int pad = 2 * shape.Blur, cap = shape.Radius + pad;
        int width = shape.Width + 2 * pad, height = shape.Height + 2 * pad;
        double radius = Math.Min(shape.Radius, Math.Min(shape.Width, shape.Height) / 2d);
        double sigma = shape.Blur / 2d;
        var kernel = Enumerable.Range(-pad, 2 * pad + 1)
            .Select(d => Math.Exp(-0.5 * d * d / (sigma * sigma))).ToArray();
        double sum = kernel.Sum();
        for (int i = 0; i < kernel.Length; i++) kernel[i] /= sum;

        // Convolve each horizontal chord, then blur vertically. Round once at the
        // end to avoid banding from repeatedly compositing low-alpha outlines.
        var horizontal = new double[width * height];
        for (int y = pad; y < height - pad; y++)
        {
            double dy = Math.Max(0, Math.Abs(y + .5 - height / 2d) - shape.Height / 2d + radius);
            double left = pad + radius - Math.Sqrt(Math.Max(0, radius * radius - dy * dy));
            for (int x = (int)left; x < width - (int)left; x++)
            {
                double coverage = Math.Min(1, Math.Min(x + 1, width - x) - left);
                for (int k = 0; k < kernel.Length; k++)
                    horizontal[y * width + x - pad + k] += coverage * kernel[k];
            }
        }
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            double value = 0;
            for (int row = Math.Max(pad, y - pad); row <= Math.Min(height - pad - 1, y + pad); row++)
                value += horizontal[row * width + x] * kernel[row - y + pad];
            pixels[(y * width + x) * 4 + 3] = (byte)Math.Round(shape.Alpha * (shape.Inset ? 1 - value : value));
        }
        var mask = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        mask.Freeze();
        int[] Cuts(int n) => n <= 2 * cap ? [0, n + 2 * pad] : [0, pad + cap, pad + n - cap, n + 2 * pad];
        var xs = Cuts(shape.Width);
        var ys = Cuts(shape.Height);
        var tiles = new BitmapSource[xs.Length - 1, ys.Length - 1];
        for (int j = 0; j < ys.Length - 1; j++)
        for (int i = 0; i < xs.Length - 1; i++)
        {
            var tile = new CroppedBitmap(mask, new Int32Rect(xs[i], ys[j], xs[i + 1] - xs[i], ys[j + 1] - ys[j]));
            tile.Freeze();
            tiles[i, j] = tile;
        }
        return tiles;
    }
}
