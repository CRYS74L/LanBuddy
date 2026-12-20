using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LanBuddy.Controls;

/// <summary>Gaussian alpha mask for a CSS-style black box shadow, independent of the child visual.</summary>
internal static class CardShadow
{
    private readonly record struct Shape(int Width, int Height, int Radius, double Blur, byte Alpha, bool Inset, double Scale)
    {
        public int Pad => (int)Math.Ceiling(2 * Blur);
        public int Cap => Radius + Pad;
    }
    [ThreadStatic] private static Dictionary<Shape, ImageBrush[,]>? _cache;

    internal static void Draw(DrawingContext dc, Rect box, double radius, byte alpha, double dpi,
        CardShadowKind kind = CardShadowKind.Card)
    {
        var (blur, offset) = kind switch
        {
            CardShadowKind.Duration => (14, 3),
            CardShadowKind.Inset or CardShadowKind.Indicator => (5, 0),
            _ => (12, 2)
        };
        // On dark Mica the overlapping lower edges read as a solid rim.
        // Keep the outer projection close to the face without changing the slider.
        if (alpha >= 32 && offset > 0)
        {
            blur -= 2;
            offset--;
        }
        var inset = kind == CardShadowKind.Inset;
        // Build the mask at display resolution. A stretched two-pixel strip would
        // turn each shade in the tail into a line spanning the entire card.
        var key = new Shape(0, 0, (int)Math.Round(radius * dpi), blur * dpi, alpha, inset, dpi);
        int Limit(double length) => Math.Clamp((int)Math.Round(length * dpi), 1, 2 * key.Cap + 64);
        var shape = key with { Width = Limit(box.Width), Height = Limit(box.Height) };
        double pad = shape.Pad / dpi, cap = shape.Cap / dpi;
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
        // A half-pixel offset resamples the dither at 150% scale, reintroducing bands.
        box.Offset(0, alpha >= 32 ? Math.Round(offset * dpi) / dpi : offset);
        double[] Cuts(double start, double length, int pixels) => pixels <= 2 * shape.Cap
            ? [start - pad, start + length + pad]
            : [start - pad, start + cap, start + length - cap, start + length + pad];
        var x = Cuts(box.X, box.Width, shape.Width);
        var y = Cuts(box.Y, box.Height, shape.Height);
        dc.PushGuidelineSet(new GuidelineSet(x, y));
        for (int j = 0; j < y.Length - 1; j++)
        for (int i = 0; i < x.Length - 1; i++)
        {
            if (i == 1 && j == 1) continue;
            dc.PushTransform(new TranslateTransform(x[i], y[j]));
            dc.DrawRectangle(tiles[i, j], null, new Rect(0, 0, x[i + 1] - x[i], y[j + 1] - y[j]));
            dc.Pop();
        }
        dc.Pop();
        dc.Pop();
    }

    private static ImageBrush[,] CreateTiles(Shape shape)
    {
        int pad = shape.Pad, cap = shape.Cap;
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
            double opacity = shape.Alpha * (shape.Inset ? 1 - value : value);
            pixels[(y * width + x) * 4 + 3] = Dither(opacity, x, y, shape.Alpha);
        }
        var mask = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        mask.Freeze();
        int[] Cuts(int n) => n <= 2 * cap ? [0, n + 2 * pad] : [0, pad + cap, pad + n - cap, n + 2 * pad];
        var xs = Cuts(shape.Width);
        var ys = Cuts(shape.Height);
        var tiles = new ImageBrush[xs.Length - 1, ys.Length - 1];
        for (int j = 0; j < ys.Length - 1; j++)
        for (int i = 0; i < xs.Length - 1; i++)
        {
            var tile = new CroppedBitmap(mask, new Int32Rect(xs[i], ys[j], xs[i + 1] - xs[i], ys[j + 1] - ys[j]));
            tile.Freeze();
            var brush = new ImageBrush(tile);
            if (i == 1 || j == 1)
            {
                // Repeat straight sections at one texel per physical pixel.
                brush.ViewportUnits = BrushMappingMode.Absolute;
                brush.Viewport = new Rect(0, 0, tile.PixelWidth / shape.Scale, tile.PixelHeight / shape.Scale);
                brush.TileMode = TileMode.FlipXY;
            }
            brush.Freeze();
            tiles[i, j] = brush;
        }
        return tiles;
    }

    // At dark desktop levels (~32–40/255), several consecutive 8-bit alpha
    // values composite to the same output shade. Distribute the two adjacent
    // shades spatially with a stable interleaved gradient, preserving the mean.
    private static byte Dither(double opacity, int x, int y, byte alpha)
    {
        if (opacity <= 0) return 0;
        double threshold = (52.982 * ((0.06711056 * x + 0.00583715 * y) % 1)) % 1;
        // Light surfaces and the 31/255 selection indicator retain fine alpha steps.
        if (alpha < 32) return (byte)Math.Floor(opacity + threshold);

        // Near zero, distribute a single visible shade. Farther in, blend
        // toward a continuous threshold range to avoid a second set of bands.
        const double step = 6;
        double discrete = step * Math.Floor(opacity / step + threshold);
        double spread = opacity + (threshold - .5) * step;
        double mix = Math.Clamp((opacity - 2 * step) / step, 0, 1);
        return (byte)Math.Round(Math.Clamp(discrete + mix * (spread - discrete), 0, alpha));
    }
}
