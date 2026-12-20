using Point = System.Windows.Point;

namespace LanBuddy.Controls;

internal static class SampleCurve
{
    // Sample the normalized Gaussian on a tenth-period grid. The last
    // nonzero weight is 1.5 periods away. Cubic B-spline reconstruction
    // adds two steps of support, so no later sample can affect this prefix.
    internal const int Steps = 10;
    private static readonly double[] Weights = Enumerable.Range(0, 16)
        .Select(i => Math.Exp(-2.5 * Math.Pow(i / (double)Steps, 2))).ToArray();

    internal static EChartsCurve.Segment[] Build(IReadOnlyList<Point> points, bool live = false)
    {
        if (points.Count < 2) return [];
        var last = points.Count - 1;
        var segments = new EChartsCurve.Segment[last * Steps - (live ? 7 : 0)];
        double Value(int j)
        {
            var start = Math.Max(0, (j - 15 + Steps - 1) / Steps);
            var end = Math.Min(last, (j + 15) / Steps);
            var origin = points[start].Y;
            var sum = 0d; var total = 0d;
            for (var i = start; i <= end; i++)
            {
                var weight = Weights[Math.Abs(j - i * Steps)];
                sum += weight * (points[i].Y - origin);
                total += weight;
            }
            return origin + sum / total;
        }
        var a = Value(-1); var b = Value(0); var c = Value(1);
        var startPoint = new Point(points[0].X, b + ((a - b) + (c - b)) / 6);
        for (var j = 0; j < segments.Length; j++)
        {
            var i = j / Steps;
            var x = points[i].X;
            var dx = (points[i + 1].X - x) / Steps;
            var endX = (j + 1) % Steps == 0 ? points[i + 1].X : x + dx * ((j + 1) % Steps);
            var next = Value(j + 2);
            var end = new Point(endX, c + ((b - c) + (next - c)) / 6);
            segments[j] = new(startPoint, new(startPoint.X + dx / 3, b + (c - b) / 3),
                new(endX - dx / 3, c + (b - c) / 3), end);
            startPoint = end; b = c; c = next;
        }
        return segments;
    }

    internal readonly record struct Bounds(double Minimum, double Maximum);

    internal static Bounds? VisibleBounds(IReadOnlyList<Point> points, IReadOnlyList<EChartsCurve.Segment> segments,
        double left, double right, bool easeEntry = false)
    {
        if (points.Count == 0 || right < points[0].X || left > points[^1].X) return null;
        var min = double.PositiveInfinity; var max = double.NegativeInfinity;
        double? edge = null;
        foreach (var segment in segments)
        {
            if (segment.End.X < left || segment.Start.X > right) continue;
            var a = SegmentValue(segment, Math.Max(left, segment.Start.X));
            var b = SegmentValue(segment, Math.Min(right, segment.End.X));
            if (segment.End.X >= right) edge = b;
            min = Math.Min(min, Math.Min(a, b)); max = Math.Max(max, Math.Max(a, b));
            // An asymmetric turn can reach its extremum before the raw peak
            // enters the viewport. Solve for a zero of the cubic derivative.
            var start = segment.First.Y - segment.Start.Y;
            var end = segment.End.Y - segment.Second.Y;
            if (start * end >= 0) continue;
            var middle = segment.Second.Y - segment.First.Y;
            var t = start / (start - middle + Math.CopySign(Math.Sqrt(middle * middle - start * end), start));
            var x = Cubic(segment.Start.X, segment.First.X, segment.Second.X, segment.End.X, t);
            if (x < left || x > right) continue;
            var y = Cubic(segment.Start.Y, segment.First.Y, segment.Second.Y, segment.End.Y, t);
            min = Math.Min(min, y); max = Math.Max(max, y);
        }
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            if (point.X < left) continue;
            if (point.X > right)
            {
                // Only reserve the difference between the visible trend and its
                // next measured vertex, on a continuous, already visible slope.
                if (!easeEntry || edge is not { } y || i == 0 || point.X - right >= .8) break;
                var lead = Math.Min(.8, (point.X - points[i - 1].X) * .2);
                if (point.X - right >= lead || !EndsAt(segments, point.X)) break;
                var t = 1 - (point.X - right) / lead;
                var reserve = y + (point.Y - y) * t * t * (3 - 2 * t);
                min = Math.Min(min, reserve); max = Math.Max(max, reserve);
                break;
            }
            min = Math.Min(min, point.Y); max = Math.Max(max, point.Y);
        }
        return double.IsFinite(min) ? new(min, max) : null;
    }

    private static bool EndsAt(IReadOnlyList<EChartsCurve.Segment> segments, double x)
    {
        for (var i = segments.Count - 1; i >= 0 && segments[i].End.X >= x; i--)
            if (segments[i].End.X == x) return true;
        return false;
    }

    internal static double ValueAt(IReadOnlyList<Point> points, IReadOnlyList<EChartsCurve.Segment> segments, double x)
    {
        const double epsilon = 1e-7; // seconds, one timestamp tick
        var lo = 0; var hi = segments.Count;
        while (lo < hi) { var mid = (lo + hi) >> 1; if (segments[mid].End.X < x - epsilon) lo = mid + 1; else hi = mid; }
        if (lo == segments.Count || segments[lo].Start.X > x + epsilon)
        {
            // An isolated reading has a dot but no segment. Never bridge a gap.
            foreach (var point in points)
                if (Math.Abs(point.X - x) <= epsilon) return point.Y;
            return double.NaN;
        }
        var segment = segments[lo];
        return SegmentValue(segment, x);
    }

    private static double SegmentValue(EChartsCurve.Segment segment, double x)
    {
        if (x <= segment.Start.X) return segment.Start.Y;
        if (x >= segment.End.X) return segment.End.Y;
        if (segment.Start.Y == segment.End.Y && segment.First.Y == segment.Start.Y && segment.Second.Y == segment.Start.Y) return segment.Start.Y;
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
