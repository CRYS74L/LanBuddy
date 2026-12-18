using Point = System.Windows.Point;

namespace LanPod.Controls;

internal static class SampleCurve
{
    // The two shoulders are reflections of the same construction. Only the
    // last shoulder depends on the next measurement. Bound its duration so it
    // fits inside the existing two-second polling allowance even on slow routers.
    internal static double Shoulder(double seconds) => Math.Min(seconds / 3, 1.5);

    private readonly record struct Arc(double W, double Y, double M, double First, double Second, double Width);

    // Split a single symmetric cubic (0,0), (.45,0), (.55,1), (1,1)
    // at the two shoulder boundaries. Its middle is fixed on arrival.
    private static Arc Profile(double seconds)
    {
        const double handle = .45;
        var w = Shoulder(seconds) / seconds;
        var lo = 0d; var hi = .5;
        for (var j = 0; j < 40; j++)
        {
            var t = (lo + hi) / 2;
            var x = 3 * handle * t * (1 - t) * (1 - 2 * t) + t * t * (3 - 2 * t);
            if (x < w) lo = t; else hi = t;
        }
        var u = (lo + hi) / 2;
        var y = u * u * (3 - 2 * u);
        var a = handle * u;
        var b = 2 * a + (1 - 3 * handle) * u * u;
        var m = (y - u * u) / (w - b);
        var cross = w - y / m;
        return new(w, y, m, a / cross, (w - b) / (w - cross), (w - b) * (1 - 2 * u) / u);
    }

    internal static EChartsCurve.Segment[] Build(IReadOnlyList<Point> points, bool live = false)
    {
        if (points.Count < 2) return [];
        var segments = new EChartsCurve.Segment[3 * (points.Count - 1) - (live ? 1 : 0)];
        var slope = 0d;
        var profile = Profile(points[1].X - points[0].X);
        for (var i = 1; i < points.Count; i++)
        {
            var a = points[i - 1]; var b = points[i];
            var h = b.X - a.X; var d = b.Y - a.Y;
            var (w, y, m, firstRatio, secondRatio, width) = profile;
            var next = 0d;
            if (i + 1 < points.Count)
            {
                var c = points[i + 1];
                var k = c.X - b.X;
                var right = (c.Y - b.Y) / k;
                if (k != h) profile = Profile(k);
                if (d * right > 0)
                    next = Math.CopySign(.92 * Math.Min(Math.Abs(d / h) * y / w,
                        Math.Abs(right) * profile.Y / profile.W), d);
            }

            EChartsCurve.Segment Corner(Point p, int sign, double tangent)
            {
                var s = d == 0 ? 0 : tangent * h / d;
                // Keep the control polygon convex by placing both handles
                // between their endpoint and the intersection of the tangents.
                var cross = (w * m - y) / (m - s);
                var first = firstRatio * cross;
                var second = w - secondRatio * (w - cross);
                Point At(double x, double v) => new(p.X + sign * h * x, p.Y + sign * d * v);
                return new(p, At(first, s * first), At(second, y - m * (w - second)), At(w, y));
            }
            var left = Corner(a, 1, slope);
            var rightCorner = Corner(b, -1, next);
            var index = 3 * (i - 1);
            segments[index] = left;
            segments[index + 1] = new(left.End,
                new(left.End.X + h * width, left.End.Y + d * width * m),
                new(rightCorner.End.X - h * width, rightCorner.End.Y - d * width * m), rightCorner.End);
            if (index + 2 < segments.Length)
                segments[index + 2] = new(rightCorner.End, rightCorner.Second, rightCorner.First, b);
            slope = next;
        }
        return segments;
    }

    internal readonly record struct Bounds(double Minimum, double Maximum);

    internal static Bounds? VisibleBounds(IReadOnlyList<Point> points, IReadOnlyList<EChartsCurve.Segment> segments,
        double left, double right)
    {
        if (points.Count == 0 || right < points[0].X || left > points[^1].X) return null;
        var min = double.PositiveInfinity; var max = double.NegativeInfinity;
        foreach (var segment in segments)
        {
            if (segment.End.X < left || segment.Start.X > right) continue;
            var a = SegmentValue(segment, Math.Max(left, segment.Start.X));
            var b = SegmentValue(segment, Math.Min(right, segment.End.X));
            min = Math.Min(min, Math.Min(a, b)); max = Math.Max(max, Math.Max(a, b));
        }
        foreach (var point in points)
            if (point.X >= left && point.X <= right)
            { min = Math.Min(min, point.Y); max = Math.Max(max, point.Y); }
        return double.IsFinite(min) ? new(min, max) : null;
    }

    internal static double ValueAt(IReadOnlyList<Point> points, IReadOnlyList<EChartsCurve.Segment> segments, double x)
    {
        if (segments.Count == 0) return points[0].Y;
        var lo = 0; var hi = segments.Count;
        while (lo < hi) { var mid = (lo + hi) >> 1; if (segments[mid].End.X < x) lo = mid + 1; else hi = mid; }
        if (lo == segments.Count) return segments[^1].End.Y;
        var segment = segments[lo];
        return SegmentValue(segment, x);
    }

    private static double SegmentValue(EChartsCurve.Segment segment, double x)
    {
        if (x <= segment.Start.X) return segment.Start.Y;
        if (x >= segment.End.X) return segment.End.Y;
        if (segment.Start.Y == segment.End.Y) return segment.Start.Y;
        // Time is not the Bezier parameter when ECharts bends the x controls.
        var lower = 0d; var upper = 1d;
        for (var i = 0; i < 36; i++)
        {
            var middle = (lower + upper) / 2;
            if (Cubic(segment.Start.X, segment.First.X, segment.Second.X, segment.End.X, middle) < x) lower = middle;
            else upper = middle;
        }
        return Cubic(segment.Start.Y, segment.First.Y, segment.Second.Y, segment.End.Y, (lower + upper) / 2);
    }

    private static double Cubic(double a, double b, double c, double d, double t)
    { var u = 1 - t; return u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d; }
}
