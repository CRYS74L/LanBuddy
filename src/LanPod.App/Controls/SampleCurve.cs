using Point = System.Windows.Point;

namespace LanPod.Controls;

internal static class SampleCurve
{
    // The weighted harmonic slope is shared by both sides of a knot.
    // Only flat intervals and genuine extrema need a horizontal interior tangent.
    internal static EChartsCurve.Segment[] Build(IReadOnlyList<Point> points, bool live = false)
    {
        // A segment becomes immutable as soon as both knot slopes are known.
        // Keep the newest point as lookahead until the next measurement.
        var count = Math.Max(0, points.Count - (live ? 2 : 1));
        var segments = new EChartsCurve.Segment[count];
        var slope = 0d;
        for (var i = 1; i <= count; i++)
        {
            var a = points[i - 1]; var b = points[i];
            var h = b.X - a.X;
            var nextSlope = 0d;
            if (i + 1 < points.Count)
            {
                var c = points[i + 1];
                var k = c.X - b.X;
                var left = (b.Y - a.Y) / h; var right = (c.Y - b.Y) / k;
                if (left * right > 0)
                    nextSlope = 3 * (h + k) / ((h + 2 * k) / left + (2 * h + k) / right);
            }
            // Linear time parameter: the second derivative is affine, so
            // a measured interval can have at most one inflection.
            segments[i - 1] = new(a, new(a.X + h / 3, a.Y + slope * h / 3),
                new(b.X - h / 3, b.Y - nextSlope * h / 3), b);
            slope = nextSlope;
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
