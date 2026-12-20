using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LanBuddy;
using LanBuddy.Controls;
using LanBuddy.Models;
using LanBuddy.Services;
using LanBuddy.ViewModels;

internal static class ChartTimelineRegression
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<string> Failures = [];

    internal static int Run()
    {
        var clock = new ChartTimeline();
        clock.Observe(1000, 5, 50);
        Check(clock.Read(50) == 1000, "First display enters the current live window without replaying history");
        clock.Observe(1300, 5, 350);
        Check(clock.Read(350) == 1300, "A five-minute rendering pause resumes at the current live time");
        var resumed = clock.Read(350);
        Check(Math.Abs(clock.Read(351) - resumed - 1) < .001, "Resumed time advances at one second per second");
        var currentTime = WholeSecond(DateTimeOffset.Now);
        var oldSamples = new[] { new TrafficSample(currentTime.AddHours(-8), 10, 100), new TrafficSample(currentTime.AddHours(-8).AddSeconds(5), 10, 100) };
        var visible = (IReadOnlyList<TrafficSample>)typeof(TrafficChart).GetMethod("GetVisibleSamples", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [oldSamples, 1, currentTime])!;
        Check(visible.Count == 0, "Expired history does not create a long sequence of artificial time slots");
        var curve = new[] { new System.Windows.Point(0,100), new System.Windows.Point(5,100), new System.Windows.Point(10,1000000), new System.Windows.Point(15,100) };
        var segments = SampleCurve.Build(curve);
        Check(SampleCurve.VisibleBounds(curve, segments, -60, 1.5)?.Maximum == 100, "A wholly hidden peak cannot enlarge the Y axis");
        var entering = SampleCurve.VisibleBounds(curve, segments, -54, 6)!.Value;
        Check(Math.Abs(entering.Maximum - 182032.463298) < .001, "The visible rise is measured at the exact right clipping boundary");
        Check(SampleCurve.VisibleBounds(curve, segments, -50, 10)?.Maximum == 1000000, "The full peak contributes when it enters the viewport");

        var beforePeak = SampleCurve.VisibleBounds(curve, segments, -50, 9.999, easeEntry: true)!.Value;
        Check(beforePeak.Maximum is > 999990 and <= 1000000, "Incoming raw peak does not cause a one-frame scale change");
        var split = SampleCurve.Build(curve[..2]).Concat(SampleCurve.Build(curve[2..])).ToArray();
        Check(SampleCurve.VisibleBounds(curve, split, -50, 9.999, easeEntry: true)?.Maximum == 100,
            "An interrupted series must not reserve a future peak");
        foreach (var flat in new[] { 0d, 10000d })
        {
            var narrow = new TrafficChart.TrafficScale(flat + 20.48, flat);
            var target = new TrafficChart.TrafficScale(flat == 0 ? 1024 : 12000, 0);
            var transition = new TrafficChart.ChartScaleMotion(narrow, narrow, 0).Retarget(target, 1, 1.8, flat);
            Check(transition.Read(1, 1.8) == narrow && transition.Read(1.9, 1.8).Span > narrow.Span &&
                transition.Read(1.9, 1.8).Span < target.Span && transition.Read(2.9, 1.8) == target,
                "Returning to the default scale after a flat tail is continuous");
        }

        Exception? error = null;
        var thread = new Thread(() =>
        {
            App? app = null;
            MainWindow? window = null;
            try
            {
                app = TestAppFactory.Create(); app.InitializeComponent();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                ThemeService.Apply(ThemeService.LightMode);
                window = new MainWindow(new NotificationService())
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -10000, Top = -10000, Width = 1180, Height = 850,
                    ShowActivated = false, ShowInTaskbar = false
                };
                typeof(MainWindow).GetField("_isPopulatingAppSettings", Private)!.SetValue(window, true);
                var now = WholeSecond(DateTimeOffset.Now);
                var first = Device("02:00:00:00:78:01", "A 图表测试设备", now);
                var second = Device("02:00:00:00:78:02", "B 图表测试设备", now);
                var getHistory = typeof(MainWindow).GetMethod("GetTrafficHistory", Private)!;
                var firstHistory = (TrafficHistoryBuffer)getHistory.Invoke(window, [first.Profile.MacAddress])!;
                var secondHistory = (TrafficHistoryBuffer)getHistory.Invoke(window, [second.Profile.MacAddress])!;
                firstHistory.Append(new(now.AddSeconds(-5), 10, 100)); firstHistory.Append(new(now, 20, 120));
                for (var i = 0; i <= 24; i++)
                    secondHistory.Append(new(now.AddSeconds((i - 24) * 5), 20, i == 24 ? 100 : i == 21 ? 200000 : 100));
                typeof(MainWindow).GetMethod("ReplaceDevices", Private)!.Invoke(window, [new[] { first, second }, false, false]);
                window.Show(); window.UpdateLayout(); Pump(650);
                var secondView = window.DeviceList.Items.Cast<DeviceItemViewModel>().Single(d => d.MacAddress == second.Profile.MacAddress);
                // The unselected view still holds its previous visit's snapshot.
                secondView.Update(secondView.Data, [new(now.AddMinutes(-3), 10, 100), new(now.AddMinutes(-3).AddSeconds(5), 10, 100)]);
                window.DeviceList.SelectedItem = secondView;
                Pump(240);
                var chart = Descendants<TrafficChart>(window).Single();
                var displayed = (IReadOnlyList<TrafficSample>)typeof(TrafficChart).GetField("_renderSamples", Private)!.GetValue(chart)!;
                var top = (TrafficChart.ChartScaleMotion?)typeof(TrafficChart).GetField("_scaleMotion", Private)!.GetValue(chart);
                Check(window.SelectedDevice == secondView && displayed.Count > 0 && displayed[^1].Timestamp == now,
                    "The entrance animation starts with the selected device's fresh history");
                Check((bool)typeof(MainWindow).GetField("_deviceDetailAnimationCacheActive", Private)!.GetValue(window)!,
                    "The selected-device checks run before its entrance animation completes");
                Check(top?.From.TopValue is > 200000 and < 240000 && top?.To.TopValue is > 200000 and < 240000,
                    "The new device's visible peak sets its Y axis during entrance; including its confirmed peak");
                Capture(window, "device-entry");
                Pump(650);
                var presentation = (DateTimeOffset)typeof(TrafficChart).GetField("_presentationTime", Private)!.GetValue(chart)!;
                Check((DateTimeOffset.Now - presentation).TotalSeconds is > 8.8 and < 9.2,
                    "Switching devices does not fast-forward through the old cached window");

                chart.DeviceKey = "peak-fixture";
                var peakAt = DateTimeOffset.Now.AddSeconds(-15);
                chart.Samples = [new(peakAt.AddSeconds(-30), 100, 100), new(peakAt.AddSeconds(-4), 100, 100), new(peakAt, 100, 900000), new(peakAt.AddSeconds(5), 100, 100), new(peakAt.AddSeconds(10), 100, 100), new(peakAt.AddSeconds(15), 100, 100)];
                Pump(80);
                top = (TrafficChart.ChartScaleMotion?)typeof(TrafficChart).GetField("_scaleMotion", Private)!.GetValue(chart);
                Check(top?.To.TopValue is > 900000 and < 1000000, "The first frame includes the confirmed peak");
                Capture(chart, "peak-arrival");
                Pump(100);
                top = (TrafficChart.ChartScaleMotion?)typeof(TrafficChart).GetField("_scaleMotion", Private)!.GetValue(chart);
                Check(top?.To.TopValue is > 900000 and < 1000000, "The peak remains visible during the refresh transition");
                Capture(chart, "peak-entering");
                var transform = (MatrixTransform)typeof(TrafficChart).GetField("_plotTransform", Private)!.GetValue(chart)!;
                var origin = (DateTimeOffset)typeof(TrafficChart).GetField("_sampleOrigin", Private)!.GetValue(chart)!;
                var peak = transform.Transform(new System.Windows.Point((peakAt - origin).TotalSeconds, -900000 / 1024d));
                Check(peak.X >= TrafficChart.GetPlotLeftInset() && peak.X <= chart.ActualWidth - 16,
                    "The live peak reaches the viewport at its displayed time");
                Check(peak.Y >= 23 && peak.Y <= chart.ActualHeight - 32,
                    "The full peak and its Y scale are visible in the same frame");
                Capture(chart, "peak-visible");
                window.Hide(); Pump(120); window.Show(); Pump(45);
                presentation = (DateTimeOffset)typeof(TrafficChart).GetField("_presentationTime", Private)!.GetValue(chart)!;
                Check((DateTimeOffset.Now - presentation).TotalSeconds is > 8.8 and < 9.2,
                    "Resuming a hidden window does not replay buffered time");

                chart.DeviceKey = "zero";
                var zeroAt = DateTimeOffset.Now;
                chart.Samples = [new(zeroAt.AddSeconds(-15), 0, 0) { HasUploadSample = false }, new(zeroAt.AddSeconds(-10), 0, 0) { HasUploadSample = false }, new(zeroAt.AddSeconds(-5), 0, 0) { HasUploadSample = false }, new(zeroAt, 0, 0) { HasUploadSample = false }];
                chart.GridBrush = Brushes.Transparent; chart.LabelBrush = Brushes.Transparent; chart.DownloadBrush = Brushes.Lime;
                Pump(350);
                var bitmap = new RenderTargetBitmap((int)chart.ActualWidth, (int)chart.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(chart);
                var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
                bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
                var x = (int)(chart.ActualWidth - 40);
                var y = (int)(chart.ActualHeight - 32);
                var offset = (y * bitmap.PixelWidth + x) * 4;
                Check(pixels[offset + 1] > 100 && pixels[offset + 3] > 100,
                    "The zero-valued stroke remains visible below the baseline center");
                chart.DeviceKey = "active";
                var liveAt = DateTimeOffset.Now.AddSeconds(-4);
                chart.Samples = [new(liveAt.AddSeconds(-15), 0, 1024) { HasUploadSample = false }, new(liveAt.AddSeconds(-10), 0, 1024) { HasUploadSample = false }, new(liveAt.AddSeconds(-5), 0, 1024) { HasUploadSample = false }, new(liveAt, 0, 1024) { HasUploadSample = false }];
                foreach (var range in new[] { 1, 5, 10 })
                {
                    chart.RangeMinutes = range; Pump(300);
                    var endpoint = transform.Transform(new System.Windows.Point(5, -1));
                    Check(HasGreenAtRight(chart, 1024, (int)endpoint.X) && HasGreenAtRight(chart, 1024),
                        $"The {range}-minute curve reaches the edge on a measured interval");
                }
                Check(chart.Samples.Count == 4, "Buffered presentation does not add fabricated samples");
                Capture(chart, "measured-edge");
                chart.DeviceKey = "offset-right-edge";
                var receivedAt = DateTimeOffset.Now.AddSeconds(-4.8);
                chart.Samples = Enumerable.Range(0, 15).Select(i => new TrafficSample(receivedAt.AddSeconds((i - 14) * 5 - 4), 0, 1024)
                    { ReceivedAt = receivedAt.AddSeconds((i - 14) * 5), IntervalSeconds = 5, HasUploadSample = false }).ToArray();
                Pump(120);
                Check(HasGreenAtRight(chart, 1024), "A sampling phase offset cannot open a gap");
                var phasePresentation = (DateTimeOffset)typeof(TrafficChart).GetField("_presentationTime", Private)!.GetValue(chart)!;
                Check((DateTimeOffset.Now - phasePresentation).TotalSeconds is > 12.8 and < 13.2,
                    "The viewport applies the four-second coordinate phase without losing coverage");
                Capture(chart, "sampling-phase-right-edge");
                chart.DeviceKey = "smooth-shoulders";
                chart.RangeMinutes = 1;
                chart.DownloadBrush = Brushes.CornflowerBlue;
                var rates = new long[] { 5, 8, 130, 6, 62, 38, 49, 58, 70, 26, 121, 72, 30, 119, 110, 22 };
                chart.Samples = rates.Select((v,i) => new TrafficSample(liveAt.AddSeconds(5*(i-rates.Length+1)),0,v*1024)).ToArray();
                Pump(300);
                Capture(chart, "smooth-shoulders");
                chart.DeviceKey = "raised-baseline";
                chart.UploadBrush = Brushes.Coral;
                chart.GridBrush = Brushes.LightGray;
                var high = new long[] { 42, 44, 43, 48, 54, 43, 49, 51, 45, 49, 39, 50, 51, 50, 47 };
                var low = new long[] { 32, 30, 29, 31, 36, 31, 29, 33, 34, 36, 31, 31, 33, 31, 29 };
                chart.Samples = high.Select((v,i) => new TrafficSample(liveAt.AddSeconds(5*(i-high.Length+1)),v*1024,low[i]*1024)).ToArray();
                Pump(300);
                Capture(chart, "raised-baseline");
                chart.DeviceKey = "bell";
                var peaks = new long[] { 2, 2, 1, 3, 24, 1, 5, 10, 1, 0, 136, 7, 2, 1, 3 };
                chart.Samples = peaks.Select((v,i) => new TrafficSample(liveAt.AddSeconds(5*(i-peaks.Length+1)),0,v*1024)).ToArray();
                Pump(300);
                Capture(chart, "bell");
                chart.LabelBrush = Brushes.SlateGray;
                var savedDuration = chart.AnimationMilliseconds;
                chart.AnimationMilliseconds = 0;
                foreach (var expired in new[] { false, true })
                {
                    chart.DeviceKey = expired ? "expired-tail" : "visible-tail";
                    var lastTime = DateTimeOffset.Now;
                    chart.Samples = Enumerable.Range(0, 20).Select(i =>
                        new TrafficSample(lastTime.AddSeconds(5 * (i - 19)), 0, i == (expired ? 3 : 4) ? 128 : 0)
                        { IntervalSeconds = 5 }).ToArray();
                    Pump(100);
                    var labels = ((string, string, string))typeof(TrafficChart).GetField("_axisKey", Private)!.GetValue(chart)!;
                    var expected = expired ? 1024d : .02 * 1024;
                    Check(labels == (TrafficChart.FormatRate(expected), TrafficChart.FormatRate(expected / 2), TrafficChart.FormatRate(0)),
                        expired ? "Fully expired peak restores the idle scale" : "Visible tail retains three distinct KB labels");
                    Check(Math.Abs(transform.Matrix.M22 * expected / 1024 - (chart.ActualHeight - 55)) < .001,
                        "The curve uses the same vertical domain as the labels");
                    var layer = (DrawingGroup)typeof(TrafficChart).GetField("_seriesDrawing", Private)!.GetValue(chart)!;
                    Check(layer.Bounds.Height <= chart.ActualHeight + .01, "Expired peaks stay outside the cached bitmap");
                    Capture(chart, chart.DeviceKey);
                }
                chart.AnimationMilliseconds = savedDuration;
                chart.LabelBrush = Brushes.Transparent;
                chart.GridBrush = Brushes.Transparent;
                chart.DownloadBrush = Brushes.Lime;
                chart.DeviceKey = "sampling-interruption";
                chart.Samples = [new(liveAt.AddSeconds(-40), 0, 1024) { HasUploadSample = false }, new(liveAt.AddSeconds(-30), 0, 1024) { HasUploadSample = false }];
                Pump(40);
                Check(!HasGreenAtRight(chart, 1024), "A sampling interruption is not replaced with a horizontal tail");
                chart.RangeMinutes = 1;
                chart.Samples = [new(liveAt.AddMinutes(-2), 0, 1024) { HasUploadSample = false }];
                Pump(300);
                Check(!HasGreenAtRight(chart, 1024), "Expired history does not produce a curve across an empty window");
                chart.Samples = [new(WholeSecond(DateTimeOffset.Now).AddSeconds(-4), 0, 1024) { HasUploadSample = false }];
                Pump(300);
                Check(HasGreenAtRight(chart, 1024) && !HasGreenAtRight(chart, 1024, (int)chart.ActualWidth - 30), "A first sample is a single real dot, never an extrapolated line");
                chart.Samples = []; Pump(80);
                var emptyStart = (DateTimeOffset)typeof(TrafficChart).GetField("_presentationTime", Private)!.GetValue(chart)!;
                Pump(150);
                var emptyEnd = (DateTimeOffset)typeof(TrafficChart).GetField("_presentationTime", Private)!.GetValue(chart)!;
                Check((emptyEnd - emptyStart).TotalSeconds > .08, "The visible time axis keeps moving even when no samples are available");
            }
            catch (Exception exception) { error = exception; }
            finally { window?.PrepareForExit(); window?.Close(); app?.Shutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(40))) { Console.Error.WriteLine("Chart timeline regression timed out."); Environment.Exit(1); }
        if (error is not null) { Console.Error.WriteLine(error); return 1; }
        return Failures.Count == 0 ? 0 : 1;
    }

    private static void Check(bool condition, string label)
    { Console.WriteLine($"{(condition ? "PASS" : "FAIL")}: {label}"); if (!condition) Failures.Add(label); }

    private static DateTimeOffset WholeSecond(DateTimeOffset time) => time.AddTicks(-(time.Ticks % TimeSpan.TicksPerSecond));

    private static bool HasGreenAtRight(TrafficChart chart, long value, int? column = null)
    {
        var transform = (MatrixTransform)typeof(TrafficChart).GetField("_plotTransform", Private)!.GetValue(chart)!;
        var y = transform.Transform(new System.Windows.Point(0, -value / 1024d)).Y;
        var bitmap = new RenderTargetBitmap((int)chart.ActualWidth, (int)chart.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(chart);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        var x = column ?? (int)(chart.ActualWidth - 17);
        for (var row = Math.Max(0, (int)y - 2); row <= Math.Min(bitmap.PixelHeight - 1, (int)y + 2); row++)
        {
            var index = (row * bitmap.PixelWidth + x) * 4;
            if (pixels[index + 1] > 100 && pixels[index + 3] > 100) return true;
        }
        return false;
    }

    private static void Capture(FrameworkElement element, string name)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var folder = System.IO.Path.Combine(Environment.CurrentDirectory, "runtime-data", "chart-timeline-v0.1.10");
        System.IO.Directory.CreateDirectory(folder);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = System.IO.File.Create(System.IO.Path.Combine(folder, name + ".png")); encoder.Save(file);
    }

    private static DeviceViewData Device(string mac, string name, DateTimeOffset time) => new()
    {
        Profile = new DeviceProfile { MacAddress = mac, LastRouterName = name, HasObservedState = true, LastKnownOnline = true,
            LastIpAddress = "192.0.2.78", FirstSeenAt = time, LastSeenAt = time },
        Identity = new DeviceIdentity("笔记本电脑", "\uE770", name), Sessions = []
    };

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is T match) yield return match; foreach (var item in Descendants<T>(child)) yield return item; }
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame(); var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; }; timer.Start(); Dispatcher.PushFrame(frame);
    }
}
