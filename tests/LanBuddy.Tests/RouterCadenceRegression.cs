using LanBuddy.Models;
using LanBuddy.Services;

internal static class RouterCadenceRegression
{
    public static async Task<int> RunAsync()
    {
        var points = new[] { new System.Windows.Point(0,0), new System.Windows.Point(5,30), new System.Windows.Point(10,0) };
        var segments = LanBuddy.Controls.SampleCurve.Build(points);
        double Value(int i, double t)
        {
            return LanBuddy.Controls.SampleCurve.ValueAt(points, segments, (i+t)*5);
        }
        for(var i=0;i<=100;i++)
        {
            var t=i/100d;
            Require(Math.Abs(Value(0,t)-Value(1,1-t)) < 1e-9, "Equal-time 0,30,0 curve is asymmetric.");
            Require(Value(0,t)>=0 && Value(0,t)<=30, "Curve overshot measured values.");
        }
        Require(Math.Abs(segments[9].Second.Y-25.6175689183652)<1e-9 && Math.Abs(segments[9].Second.Y-segments[10].First.Y)<1e-9, "Peak does not have a continuous tangent.");
        var timeline = new LanBuddy.Controls.ChartTimeline();
        timeline.Observe(10, 5, 100);
        Require(timeline.Read(100) == 10 && timeline.Read(102.5) == 12.5 && timeline.Read(106) == 16,
            "The live viewport should keep a real-time cadence.");
        timeline.Observe(15, 5, 105);
        Require(timeline.Read(105) == 15 && timeline.Read(107.5) == 17.5 && timeline.Read(200) == 110,
            "Cached samples delayed the viewport or caused historical playback.");
        var observed = new TrafficRateTracker();
        var values = new long[] { 0, 30, 0, 0 };
        for (var i = 0; i < values.Length; i++)
        {
            var sample = observed.Observe(DateTimeOffset.UnixEpoch.AddSeconds(5 * i), values[i], 100,
                0, i == 0 ? 0 : values[i - 1], TimeSpan.FromSeconds(5), newFrame: true);
            Require(sample.IsFresh && sample.GraphSpeed == values[i], "A confirmed router frame was skipped or its zero delayed.");
        }
        var origin = DateTimeOffset.UnixEpoch.AddDays(1);
        DeviceSnapshot Sample(long total, long online) => new("02:00:00:00:79:01", "测试设备", "test", true,
            "192.0.2.30", 0, online, 1000, 1000, total, total);
        foreach (var period in new[] { 1d, 2, 2.5, 3, 5, 10, 20 })
        {
            var detector = new RouterSamplingCadence();
            for (var second = 0; second <= period * 8; second++)
                detector.Observe([Sample((long)(second / period) * 10000, second)], origin.AddSeconds(second));
            Require(detector.IntervalSeconds == period, $"Expected {period}s, detected {detector.IntervalSeconds}s.");
            detector.Reset();
            Require(detector.IntervalSeconds is null, "Reconnection kept a previous router's cadence.");
        }
        var idle = new RouterSamplingCadence();
        for (var second = 0; second < 90; second++)
            idle.Observe([Sample(1000, second)], origin.AddSeconds(second));
        Require(idle.IntervalSeconds is null, "Online duration or idle cached traffic was mistaken for a source clock.");

        var directory = Path.Combine(Path.GetTempPath(), "LanBuddy.Tests", $"batch-cadence-{Guid.NewGuid():N}");
        try
        {
            var repository = new DeviceRepository(Path.Combine(directory, "state.json"));
            for (var second = 0; second < 185; second++)
            {
                var batch = second / 5;
                var busy = Sample(100000 + batch * 5000, second) with { HasNewTrafficFrame = second % 5 == 0 };
                var quiet = busy with { MacAddress = "02:00:00:00:79:02", UploadSpeedBytes = 0, DownloadSpeedBytes = 0,
                    TotalUploadBytes = 1000 + batch / 8 * 100, TotalDownloadBytes = 1000 + batch / 8 * 100 };
                var update = await repository.ApplyPollAsync([busy, quiet], origin.AddSeconds(second));
                if (second < 35 || second % 5 != 0) continue;
                foreach (var device in update.Devices)
                    Require(device.Profile.ObservedTrafficIntervalSeconds == 5,
                        $"A device's idle duration was mistaken for the batch period: {device.Profile.ObservedTrafficIntervalSeconds?.ToString() ?? "unknown"} seconds at t={second}.");
                Require(update.Devices.All(d => d.Profile.HasFreshUploadGraphSample && d.Profile.HasFreshDownloadGraphSample),
                    "A confirmed batch lost a valid idle or active observation.");
            }
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }

        var staggered = new RouterSamplingCadence();
        for (var second = 0; second < 40; second++)
            staggered.Observe([Sample(second / 5 * 10000, second) with { DownloadSpeedBytes = second * 100 }], origin.AddSeconds(second));
        Require(staggered.IntervalSeconds == 5, "Asynchronous speed fields disguised a cached counter source as faster sampling.");

        var interval = TimeSpan.FromMilliseconds(30);
        var stamps = new List<long>();
        using var cancellation = new CancellationTokenSource();
        var loop = new MonitoringLoop(() => interval, token =>
        {
            stamps.Add(System.Diagnostics.Stopwatch.GetTimestamp());
            if (stamps.Count == 2) interval = TimeSpan.FromMilliseconds(150);
            if (stamps.Count == 5) cancellation.Cancel();
            return Task.CompletedTask;
        });
        try { await loop.RunAsync(cancellation.Token); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        var gaps = stamps.Zip(stamps.Skip(1), (a, b) => System.Diagnostics.Stopwatch.GetElapsedTime(a, b).TotalMilliseconds).ToArray();
        Require(gaps.Length == 4 && gaps.Skip(1).All(g => g >= 130), "Detected cadence did not update the running loop.");
        Require(typeof(LanBuddy.MainWindow).GetField("RefreshIntervalCombo",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public) is null,
            "Settings still expose a manual refresh control.");
        Console.WriteLine("Router cadence PASS: 1/2/2.5/3/5/10/20-second sources, duplicate idle frames, continuously moving live clock, reconnect reset, dynamic polling and no manual setting.");
        return 0;
    }

    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
