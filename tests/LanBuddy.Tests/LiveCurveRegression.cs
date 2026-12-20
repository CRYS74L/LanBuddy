using System.Reflection;
using System.Windows;
using System.Windows.Media;
using LanBuddy.Controls;
using LanBuddy.Models;
using LanBuddy.Services;

internal static class LiveCurveRegression
{
    internal static int Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { Verify(); } catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) throw failure;
        return 0;
    }

    private static void Verify()
    {
        VerifySamplingClock();
        // The trend rounds the turn across the measurement. Check the
        // actual derivatives at every join, including the flat approach.
        static double Curvature(Point a, Point b, Point c)
        {
            var dx = b.X - a.X;
            return 2 * ((c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) / dx) / (3 * dx * dx);
        }
        foreach (var period in new[] { .25, 2.5, 5, 10, 20 })
        {
            var peak = new[] { new Point(0, 0), new Point(period, 100), new Point(2 * period, 0) };
            var parts = SampleCurve.Build(peak);
            for (var j = 1; j < parts.Length; j++)
            {
                var a = parts[j-1]; var b = parts[j];
                var left = Curvature(a.End,a.Second,a.First);
                var right = Curvature(b.Start,b.First,b.Second);
                Require(Math.Abs(left-right) < 1e-6, "Curvature jumped at an internal join.");
            }
            for (var j = 0; j <= 200; j++)
            {
                var x = period * j / 200;
                var value = SampleCurve.ValueAt(peak, parts, x);
                Require(Math.Abs(value - SampleCurve.ValueAt(peak, parts, 2*period-x)) < 1e-6,
                    "Rise and fall do not mirror one another.");
            }
            Require(Math.Abs(SampleCurve.ValueAt(peak, parts, period) - 85.39189639455) < 1e-7, "Wrong peak weight.");
        }
        var shape = new[] { 0, 4, 13, 5, 0, 8, 0 };
        var baseWave = SampleCurve.Build(shape.Select((y, i) => new Point(i * 5, y)).ToArray());
        var raised = SampleCurve.Build(shape.Select((y, i) => new Point(i * 5, 500 + y)).ToArray());
        for (var i = 0; i < raised.Length; i++)
        {
            var a = baseWave[i]; var b = raised[i];
            Require(Math.Abs(a.First.Y + 500 - b.First.Y) < 1e-9 &&
                Math.Abs(a.Second.Y + 500 - b.Second.Y) < 1e-9 &&
                a.First.X == b.First.X && a.Second.X == b.Second.X,
                "Raising the baseline sharpened an unchanged turn.");
        }
        foreach (var values in new[] { new[] {0,1,6,9,6,1,0}, new[] {7,2,8,1,8,2,7}, new[] {8,8,0,8,8} })
        {
            var wave = values.Select((v,i) => new Point(i * .25, v)).ToArray();
            var parts = SampleCurve.Build(wave);
            Require(parts.Length == 10*(values.Length - 1), "Subpixel intervals disappeared.");
            for (var j = 1; j < parts.Length; j++)
            {
                var a = parts[j - 1]; var b = parts[j];
                var left = (a.End.Y - a.Second.Y) / (a.End.X - a.Second.X);
                var right = (b.First.Y - b.Start.Y) / (b.First.X - b.Start.X);
                Require(Math.Abs(left - right) < 1e-8, "Visible kink at a sampling boundary.");
                var rising = a.End.Y - a.Start.Y;
                var falling = b.End.Y - b.Start.Y;
                if (rising * falling > 0) Require(left * rising > 0, "False shelf on a continuous slope.");
            }
            for (var i = 0; i <= 1000; i++)
            {
                var x = wave[^1].X * i / 1000;
                Require(Math.Abs(SampleCurve.ValueAt(wave, parts, x) -
                    SampleCurve.ValueAt(wave, parts, wave[^1].X - x)) < 1e-8, "Wave lost mirror symmetry.");
            }
        }
        var origin = DateTimeOffset.UnixEpoch;
        var history = new TrafficHistoryBuffer();
        var remembered = new Dictionary<DateTimeOffset, DateTimeOffset>();
        var series = new TrafficSeriesDrawing(false, new MatrixTransform());
        var clock = new ChartTimeline();
        EChartsCurve.Segment[] previous = [];
        Point[] oldPoints = [];
        var oldOrigin = origin;
        var oldEnd = double.NegativeInfinity;
        var checkedValues = 0;
        for (var i = 0; i < 160; i++)
        {
            var now = origin.AddSeconds(i + 1);
            if (i % 5 == 0)
                history.Append(new(origin.AddSeconds(i + (i % 10 == 0 ? .9 : .1)), 10, 100 + i * 193 % 997) { IntervalSeconds = 5 });
            var projected = history.ChartSnapshot(now);
            foreach (var sample in projected)
            {
                var raw = sample.ReceivedAt!.Value;
                if (remembered.TryGetValue(raw, out var oldTime)) Require(oldTime == sample.Timestamp, "Arrival jitter moved a historical sampling slot.");
                remembered[raw] = sample.Timestamp;
            }
            var samples = projected.TakeLast(20).ToArray();
            var chartOrigin = samples[0].Timestamp;
            var points = samples.Select(s => new Point((s.Timestamp - chartOrigin).TotalSeconds, -s.DownloadBytesPerSecond / 1024d)).ToArray();
            clock.Observe(i + 1, 5, i);
            Require(clock.Read(i) == i + 1, "A fresh sample was delayed.");
            var end = (origin.AddSeconds(clock.Read(i)) - chartOrigin).TotalSeconds;
            series.SetSamples(samples, chartOrigin, true);
            series.VisibleBounds(end - 60, end);
            var drawn = (EChartsCurve.Segment[])typeof(TrafficSeriesDrawing).GetField("_drawnSegments", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(series)!;
            if (drawn.Length > 0) Require(drawn[^1].End.X == points[^1].X - 3.5, "Stroke extended beyond the latest measured knot.");
            var actual = (EChartsCurve.Segment[])typeof(TrafficSeriesDrawing).GetField("_currentSegments", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(series)!;
            if (previous.Length > 0)
            {
                var shift = (oldOrigin - chartOrigin).TotalSeconds;
                var left = Math.Max(oldEnd - 60, Math.Max(oldPoints[0].X, points[0].X - shift));
                var right = previous[^1].End.X;
                for (var x = left; x <= right; x += .071)
                {
                    Require(Math.Abs(SampleCurve.ValueAt(oldPoints, previous, x) - SampleCurve.ValueAt(points, actual, x + shift)) < 1e-8,
                        $"Settled history changed at wall={i}s, point={x}s.");
                    checkedValues++;
                }
            }
            if (actual.Length > 0)
            {
                var rawPoints = (Point[])typeof(TrafficSeriesDrawing).GetField("_points", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(series)!;
                Require(points.SequenceEqual(rawPoints), "Trend changed the raw readings.");
                for (var j = 1; j < points.Length - 1; j++)
                {
                    var y = .8539189639455065 * points[j].Y + .0730405180272468 * (points[j-1].Y + points[j+1].Y);
                    Require(Math.Abs(SampleCurve.ValueAt(points, actual, points[j].X) - y) < 1e-8, "Wrong local trend.");
                }
                for (var j = 0; j < actual.Length; j++)
                {
                    var k = j / 10;
                    var local = points.Skip(Math.Max(0, k-1)).Take(k == 0 ? 3 : 4);
                    foreach (var p in new[] { actual[j].First, actual[j].Second })
                        Require(p.Y >= local.Min(v => v.Y) - 1e-8 &&
                            p.Y <= local.Max(v => v.Y) + 1e-8, "Control outside Gaussian support.");
                }
                Require(actual.Length == 10*(points.Length - 1)-7, "A sampling interval was split into a seam.");
                var expected = SampleCurve.Build(points, true);
                for (var j = 0; j < actual.Length; j++)
                foreach (var pair in new[] { (actual[j].First, expected[j].First), (actual[j].Second, expected[j].Second) })
                    Require((pair.Item1 - pair.Item2).Length < 1e-8, "Settled path differs from the time-domain controls.");
            }
            previous = actual; oldPoints = points; oldOrigin = chartOrigin; oldEnd = end;
        }
        Require(checkedValues > 50000, "The stream did not exercise enough historical coordinates.");
        Console.WriteLine($"Live curve stability PASS: {checkedValues} settled coordinates stable over 160s; complete Bezier cubics, no subdivided seams, 4.2/5.8s arrivals, fixed grid, live edge, varying Y scale, pruning and raw measurements.");
    }

    private static void VerifySamplingClock()
    {
        foreach (var period in new[] { 2.5, 5, 10 })
        {
            var timeline = new ChartTimeline(); var sampling = new ChartSamplingClock();
            var samples = new List<TrafficSample>(); var next = -20;
            double? previous = null; var minimumCoverage = double.PositiveInfinity;
            for (var i = 0; i < 36000; i++)
            {
                var wall = i / 10d;
                double Receive(int index) => index * (period + .02) + (index % 2 == 0 ? .25 : -.25);
                while (Receive(next) <= wall)
                {
                    samples.Add(new(DateTimeOffset.UnixEpoch.AddSeconds(next * period - 4), 123, 456)
                        { ReceivedAt = DateTimeOffset.UnixEpoch.AddSeconds(Receive(next)), IntervalSeconds = period });
                    next++;
                }
                timeline.Observe(wall, period, wall);
                var latest = samples[^1]; var at = (latest.Timestamp - DateTimeOffset.UnixEpoch).TotalSeconds;
                var end = (sampling.Read(samples, timeline.Read(wall), wall, period) - DateTimeOffset.UnixEpoch).TotalSeconds;
                var frontier = at - .7 * period;
                Require(sampling.Live && end <= frontier + 1e-7 && end >= at - 1.7 * period - 1.3,
                    "Playback ran beyond the confirmed curve or accumulated delay.");
                minimumCoverage = Math.Min(minimumCoverage, frontier - end);
                if (previous is { } old) Require(end - old is >= .09799 and <= .10201, "The visible window paused or jumped.");
                previous = end;
            }
            Require(minimumCoverage >= -1e-8, $"Latest point was clipped after cadence drift at {period}s: {minimumCoverage}.");
        }
        Console.WriteLine("Sampling clock PASS: 3 simulated hours at 2.5/5/10s, receive jitter and slow drift; confirmed curve continuously covers the plot, live display, monotonic motion.");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
