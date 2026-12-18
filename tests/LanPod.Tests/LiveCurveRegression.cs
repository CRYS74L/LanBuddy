using System.Reflection;
using System.Windows;
using System.Windows.Media;
using LanPod.Controls;
using LanPod.Models;
using LanPod.Services;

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
        // Compare the entire flank against an unsplit cubic, including both joins.
        foreach (var period in new[] { .25, 2.5, 5, 10, 20 })
        {
            var peak = new[] { new Point(0, 0), new Point(period, 100), new Point(2 * period, 0) };
            var shapeParts = SampleCurve.Build(peak);
            for (var j = 0; j <= 200; j++)
            {
                var u = j / 200d;
                var x = period * (1.35 * u * (1 - u) * (1 - 2 * u) + u * u * (3 - 2 * u));
                Require(Math.Abs(SampleCurve.ValueAt(peak, shapeParts, x) - 100 * u * u * (3 - 2 * u)) < 1e-6,
                    "A join distorted the bell-shaped peak.");
            }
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
            Require(parts.Length == 3*(values.Length - 1), "Subpixel intervals disappeared.");
            for (var j = 1; j < parts.Length; j++)
            {
                var a = parts[j - 1]; var b = parts[j];
                var left = (a.End.Y - a.Second.Y) / (a.End.X - a.Second.X);
                var right = (b.First.Y - b.Start.Y) / (b.First.X - b.Start.X);
                Require(Math.Abs(left - right) < 1e-8, "Visible kink at a sampling boundary.");
                var rising = a.End.Y - a.Start.Y;
                var falling = b.End.Y - b.Start.Y;
                Require(rising * falling > 0 ? left * rising > 0 : left == 0, "False shelf on a continuous slope.");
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
            if (drawn.Length > 0) Require(drawn[^1].End.X == points[^1].X - 1.5, "Stroke extended beyond the latest measured knot.");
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
                foreach (var point in points.SkipLast(1))
                    Require(Math.Abs(SampleCurve.ValueAt(points, actual, point.X) - point.Y) < 1e-8, "Retaining history missed a real sample.");
                foreach (var segment in actual)
                foreach (var p in new[] { segment.First, segment.Second })
                    Require(p.Y >= Math.Min(segment.Start.Y, segment.End.Y) - 1e-8 && p.Y <= Math.Max(segment.Start.Y, segment.End.Y) + 1e-8,
                        "The unseen suffix overshot its measured endpoints.");
                Require(actual.Length == 3*(points.Length - 1)-1, "A sampling interval was split into a seam.");
                var expected = SampleCurve.Build(points, true);
                for (var j = 0; j < actual.Length; j++)
                foreach (var pair in new[] { (actual[j].First, expected[j].First), (actual[j].Second, expected[j].Second) })
                    Require((pair.Item1 - pair.Item2).Length < 1e-8, "Settled path differs from the time-domain controls.");
            }
            previous = actual; oldPoints = points; oldOrigin = chartOrigin; oldEnd = end;
        }
        Require(checkedValues > 50000, "The stream did not exercise enough historical coordinates.");
        Console.WriteLine($"Live curve stability PASS: {checkedValues} settled coordinates stable over 160s; complete Bezier cubics, no subdivided seams, 4.2/5.8s arrivals, fixed grid, live edge, varying Y scale, pruning and true knots.");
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
                var frontier = at - Math.Min(period / 3, 1.5);
                Require(sampling.Live && end <= frontier + 1e-7 && end >= at - period - 2.8,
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
