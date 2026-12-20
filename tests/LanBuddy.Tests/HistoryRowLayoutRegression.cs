using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LanBuddy;
using LanBuddy.Models;
using LanBuddy.Controls;
using LanBuddy.Services;

internal static class HistoryRowLayoutRegression
{
    internal static int Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            App? app = null; MainWindow? window = null;
            try
            {
                app = TestAppFactory.Create(); app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                window = new MainWindow(new NotificationService())
                { WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000, Width = 500, Height = 1000, ShowActivated = false, ShowInTaskbar = false };
                typeof(MainWindow).GetField("_isPopulatingAppSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
                var now = DateTimeOffset.Now;
                var device = new DeviceViewData
                {
                    Profile = new DeviceProfile { MacAddress = "02:00:00:00:68:01", LastRouterName = "历史布局测试", LastKnownOnline = true, FirstSeenAt = now.AddDays(-400), LastSeenAt = now },
                    Identity = new DeviceIdentity("手机", "\uE8EA", "历史布局测试"),
                    Sessions = new[]
                    {
                        new DeviceSession { MacAddress = "02:00:00:00:68:01", OnlineAt = now.AddMinutes(-103) },
                        new DeviceSession { MacAddress = "02:00:00:00:68:01", OnlineAt = now.AddHours(-3), OfflineAt = now.AddHours(-3) },
                        new DeviceSession { MacAddress = "02:00:00:00:68:01", OnlineAt = now.AddYears(-2000).AddDays(-123), OfflineAt = now.AddDays(-3) },
                        new DeviceSession { MacAddress = "02:00:00:00:68:01", OnlineAt = now.AddDays(-500), OfflineAt = now.AddDays(-450) }
                    }.Concat(Enumerable.Range(0, 42).Select(i => new DeviceSession
                    {
                        MacAddress = "02:00:00:00:68:01",
                        OnlineAt = now.AddDays(-600 - i * 130),
                        OfflineAt = now.AddDays(-600 - i * 130).AddHours(i % 2 == 0 ? 2 : 2999)
                    })).ToArray()
                };
                typeof(MainWindow).GetMethod("ReplaceDevices", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [new[] { device }, false, false]);
                window.Show(); Pump();
                VerifyLayeredShadow(app);
                var deepChecked = false;
                foreach (var mode in new[] { ThemeService.LightMode, ThemeService.DarkMode })
                foreach (var width in new[] { 500d, 380d, 600d, 1180d, 500d })
                {
                    ThemeService.Apply(mode);
                    if (width == 500) VerifyShadowProfile(app, mode);
                    window.Width = width; Pump();
                    typeof(MainWindow).GetMethod("ShowDevicesPanel", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [false, false]); Pump(700);
                    window.SessionHistoryTitleText.BringIntoView(); Pump();
                    var badges = Descendants<Border>(window.SessionHistoryItems).Where(b => b.Style == app.FindResource("TimelineDurationBadgeStyle")).ToArray();
                    Require(badges.Length >= 3, "History fixture did not realize three rows.");
                    foreach (var badge in badges.Take(3))
                    {
                        var row = (Panel)VisualTreeHelper.GetParent(badge);
                        VerifyRow(row, badge, $"window={width}");
                        var card = (FrameworkElement)VisualTreeHelper.GetParent(row);
                        Require(badge.TranslatePoint(new Point(0, badge.ActualHeight), card).Y <= card.ActualHeight - 9,
                            "Duration is clipped by an underestimated history row height.");
                    }
                    Require(ToolTipService.GetToolTip(window.OlderHistoryToggle) is null, "History action still has a hover tooltip.");
                    var panel = (FrameworkElement)window.SessionHistoryCard.Child;
                    var clip = VisualTreeHelper.GetClip(panel);
                    var origin = window.SessionHistoryDisclosure.TranslatePoint(new Point(), panel);
                    Require(clip == null || clip.Bounds.Contains(new Rect(origin.X - 12, origin.Y - 8,
                        window.SessionHistoryDisclosure.ActualWidth + 24, window.SessionHistoryDisclosure.ActualHeight + 14)),
                        "History layout clips the shadow at fractional DPI.");
                    var reveal = window.SessionHistoryDisclosure;
                    var revealClip = VisualTreeHelper.GetClip(reveal)?.Bounds;
                    Require(reveal.OpacityMask == null && revealClip.HasValue &&
                            revealClip.Value.Bottom >= reveal.ActualHeight + 18,
                        "The last row must have room for its full shadow.");
                    if (window.SessionHistoryItems.ItemContainerGenerator.ContainerFromIndex(3) is UIElement next)
                        Require(next.Clip?.IsEmpty() == true, "A collapsed row still casts a shadow above the button.");
                    var toggle = window.OlderHistoryToggle;
                    var shadow = (RoundedCardBorder)toggle.Template.FindName("CircleShadow", toggle);
                    Require(shadow.ShadowColor.A == (mode == ThemeService.DarkMode ? 34 : 15) &&
                            shadow.ShadowColor == window.SessionHistoryCard.ShadowColor &&
                            badges.All(b => b is RoundedCardBorder { ShadowKind: CardShadowKind.Duration } badge &&
                                badge.ShadowColor.A == (mode == ThemeService.DarkMode ? 42 : 20)),
                        "History action, card or duration shadow does not follow the theme.");
                    for (var i = 1; i < badges.Take(3).Count(); i++)
                    {
                        var previous = (FrameworkElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(badges[i - 1]));
                        var current = (FrameworkElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(badges[i]));
                        var previousBottom = previous.TranslatePoint(new Point(0, previous.ActualHeight), window.SessionHistoryItems).Y;
                        Require(current.TranslatePoint(new Point(), window.SessionHistoryItems).Y >= previousBottom - .5, "Mixed history rows overlap.");
                    }
                    var lastCard = (FrameworkElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(badges[2]));
                    Require(window.SessionHistoryDisclosure.ActualHeight >= lastCard.TranslatePoint(new Point(0, lastCard.ActualHeight), window.SessionHistoryItems).Y - 1,
                        "Collapsed reveal clips its third record.");
                    if (width == 380) VerifyFullDateFixture(app, ((FrameworkElement)VisualTreeHelper.GetParent(badges[0])).ActualWidth);
                    if (width is 380 or 500)
                    {
                        var section = window.SessionHistoryCard;
                        var viewer = window.DetailPanel;
                        viewer.ScrollToVerticalOffset(viewer.VerticalOffset + section.TranslatePoint(new Point(), viewer).Y - 60);
                        Pump();
                        Capture(section, mode, width);
                    }
                    if (width == 500 && !deepChecked) { VerifyDeepHistory(window); deepChecked = true; }
                }
                Console.WriteLine("History layout PASS: every duration stays alongside complete dates; light/dark 380/500/600/1180, mixed date lengths, themed shadows and no hover tooltip.");
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.PrepareForExit(); window?.Close(); app?.Shutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(45))) { Console.Error.WriteLine("History layout regression timed out."); Environment.Exit(1); }
        if (failure is null) return 0; Console.Error.WriteLine(failure); return 1;
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is T match) yield return match; foreach (var item in Descendants<T>(child)) yield return item; }
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void VerifyRow(Panel row, Border badge, string context)
    {
        Require(badge.Padding == new Thickness(17, 0, 17, 0),
            $"Duration capsule lost its original padding: {context}.");
        var details = (FrameworkElement)row.Children[1];
        var badgeBounds = badge.TransformToAncestor(row).TransformBounds(new Rect(badge.RenderSize));
        var detailsBounds = details.TransformToAncestor(row).TransformBounds(new Rect(details.RenderSize));
        Require(badgeBounds.Top < detailsBounds.Bottom && badgeBounds.Bottom > detailsBounds.Top,
            $"Duration moved below its dates: {context}, row={row.ActualWidth}, badge={badgeBounds}, details={detailsBounds}.");
        Require(Math.Abs(badgeBounds.Top + badgeBounds.Height / 2 - detailsBounds.Top - detailsBounds.Height / 2) <= .5,
            $"Duration is not centered beside its dates: {context}.");
        Require(badgeBounds.Left >= detailsBounds.Right - .5 && badgeBounds.Right <= row.ActualWidth + .5,
            $"Duration overlaps dates or extends outside its row: {context}, row={row.ActualWidth}.");
        var textBounds = new List<(TextBlock Text, Rect Bounds)>();
        foreach (var text in Descendants<TextBlock>(row))
        {
            var bounds = text.TransformToAncestor(row).TransformBounds(new Rect(text.RenderSize));
            Require(bounds.Left >= -.5 && bounds.Right <= row.ActualWidth + .5 && bounds.Bottom <= row.ActualHeight + .5,
                $"History text leaves its row: {context}, text={text.Text}, bounds={bounds}, row={row.RenderSize}.");
            Require(text.FontSize >= 12 && text.TextTrimming == TextTrimming.None && text.LayoutTransform.Value.IsIdentity,
                $"History text is too small, truncated or distorted: {context}.");
            // Text uses its measured width and full measured height, including wrapped dates.
            Require(text.DesiredSize.Width <= text.ActualWidth + .5 && text.DesiredSize.Height <= text.ActualHeight + .5,
                $"History text is clipped: {context}, text={text.Text}, desired={text.DesiredSize}, actual={text.RenderSize}.");
            if (text.ActualWidth > 0 && text.ActualHeight > 0) textBounds.Add((text, bounds));
        }
        for (var first = 0; first < textBounds.Count; first++)
        for (var second = first + 1; second < textBounds.Count; second++)
        {
            var intersection = Rect.Intersect(textBounds[first].Bounds, textBounds[second].Bounds);
            Require(intersection.IsEmpty || intersection.Width < .5 || intersection.Height < .5,
                $"History texts overlap: {context}, {textBounds[first].Text.Text} / {textBounds[second].Text.Text}.");
        }
    }
    private static void VerifyFullDateFixture(App app, double minimumRowWidth)
    {
        var details = new LanBuddy.Controls.SessionHistoryDetails();
        foreach (var dateText in new[] { "9999\u2009年\u200912\u2009月\u200931\u2009日", "0001\u2009年\u200901\u2009月\u200901\u2009日" })
        {
            details.Children.Add(new TextBlock { Text = details.Children.Count == 0 ? "离线时间" : "上线时间" });
            details.Children.Add(new LanBuddy.Controls.HistoryDateTextBlock { DateText = dateText });
            details.Children.Add(new TextBlock { Text = "23:59" });
        }
        var badge = new RoundedCardBorder
        {
            Style = (Style)app.FindResource("TimelineDurationBadgeStyle"),
            Child = new TextBlock { Text = "3652058\u2009天\u200923\u2009小时", FontSize = 14 }
        };
        var row = new LanBuddy.Controls.SessionHistoryRow();
        row.Children.Add(new Grid { Width = 12 }); row.Children.Add(details); row.Children.Add(badge);
        foreach (var width in new[] { minimumRowWidth, 600, minimumRowWidth })
        {
            row.Measure(new Size(width, double.PositiveInfinity)); row.Arrange(new Rect(0, 0, width, row.DesiredSize.Height));
            VerifyRow(row, badge, $"full dates and maximum legal duration, row={width}");
            if (width == 600)
            {
                var label = (FrameworkElement)details.Children[0]; var date = (FrameworkElement)details.Children[1];
                Require(badge.Padding == new Thickness(17, 0, 17, 0) && details.TranslatePoint(new Point(), row).X == 24
                    && date.TranslatePoint(new Point(), details).X == 72
                    && Math.Abs(date.TranslatePoint(new Point(), details).Y - label.TranslatePoint(new Point(), details).Y) < .5,
                    "Expanding the row did not restore its wide spacing and date layout.");
            }
            foreach (var date in details.Children.OfType<LanBuddy.Controls.HistoryDateTextBlock>())
            {
                var spaces = date.Inlines.OfType<System.Windows.Documents.Run>().Where(run => run.Text == " ").ToArray();
                Require(spaces.Length == 5 && spaces.All(run => Math.Abs(run.FontSize - date.FontSize / 5) < .001),
                    "Reflow changed the one-fifth date spaces.");
            }
        }
    }
    // A single-pixel jump can be visible across a whole dark row. Exercise
    // premultiplied compositing over the shell and card before adding the backdrop.
    private static void VerifyLayeredShadow(App app)
    {
        ThemeService.Apply(ThemeService.DarkMode);
        foreach (var scale in new[] { 1d, 1.25, 1.5, 2d })
        foreach (var backdrop in new[] { Color.FromRgb(52, 38, 19), Color.FromRgb(28, 28, 29) })
        {
            const int width = 480, height = 240;
            var area = new Rect(0, 0, width, height);
            var card = new Rect(40, 40, 400, 160);
            var overlay = new DrawingVisual();
            using (var dc = overlay.RenderOpen())
            {
                foreach (var key in new[] { "MicaPanelBrush", "ShellPanelBrush", "MicaCardBrush" })
                    dc.DrawRectangle((Brush)app.FindResource(key), null, area);
                CardShadow.Draw(dc, card, 18, ((Color)app.FindResource("CardShadowColor")).A, scale);
                dc.DrawRoundedRectangle((Brush)app.FindResource("TimelineItemBrush"), null, card, 18, 18);
            }
            var w = (int)(width * scale);
            var h = (int)(height * scale);
            RenderTargetBitmap Render(Visual v)
            {
                var target = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                target.Render(v);
                return target;
            }
            var composite = new DrawingVisual();
            using (var dc = composite.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(backdrop), null, area);
                dc.DrawImage(Render(overlay), area);
            }
            var pixels = new byte[w * h * 4];
            Render(composite).CopyPixels(pixels, w * 4, 0);
            double Brightness(int x, int y)
            {
                int index = (y * w + x) * 4;
                return (pixels[index] + pixels[index + 1] + pixels[index + 2]) / 3d;
            }
            foreach (var bottom in new[] { true, false })
            {
                int start = (int)(80 * scale);
                int length = (int)((bottom ? 320 : 80) * scale);
                double Mean(int distance) => Enumerable.Range(start, length).Average(p => bottom
                    ? Brightness(p, (int)(card.Bottom * scale) + distance)
                    : Brightness((int)(card.Left * scale) - distance - 1, p));
                int tail = (int)((bottom ? 8 : 6) * scale);
                double background = Mean((int)(28 * scale));
                double peak = 0;
                for (int i = tail; i < 22 * scale; i++)
                    peak = Math.Max(peak, Math.Abs(Mean(i) - Mean(i + 1)));
                var depth = background - Mean(0);
                var total = Enumerable.Range(0, (int)(22 * scale)).Sum(i => background - Mean(i)) / scale;
                Console.WriteLine($"Shadow {backdrop} DPI={scale} bottom={bottom} max tail step={peak:F3}, depth={depth:F2}, total={total:F2}");
                Require(depth <= 3.5 && total < (bottom ? 22 : 15),
                    $"Excessive dark halo at {scale}: bottom={bottom}, depth={depth:F2}, total={total:F2}");
                Require(background - Mean(0) >= 1.5 && background - Mean(tail) > .35 &&
                        Math.Abs(background - Mean((int)(22 * scale))) < .1 && peak < .85,
                    $"Abrupt or missing layered shadow at {scale}: bottom={bottom}, step={peak:F3}");
            }
        }
    }

    // Match the web card and segmented-control geometry on a tinted backdrop.
    private static void VerifyShadowProfile(App app, string mode)
    {
        var dark = mode == ThemeService.DarkMode;
        var backdrop = dark ? Color.FromRgb(40, 37, 34) : Color.FromRgb(244, 232, 216);
        var canvas = new Canvas { Width = 480, Height = 240, Background = new SolidColorBrush(backdrop) };
        var card = new RoundedCardBorder { Width = 400, Height = 96, Style = (Style)app.FindResource("CardStyle") };
        var segments = new SegmentedControl { Width = 400, Height = 40, SelectedIndex = 0 };
        segments.Items.Add(new SegmentItem());
        segments.Items.Add(new SegmentItem());
        segments.SelectedIndex = 0;
        if (dark)
        {
            // Compare interior pixels on the same backdrop, away from the shadows.
            var levels = new Canvas();
            card.Child = levels;
            foreach (var (key, left, width) in new[] { ("PlotSurfaceBrush", 0, 70), ("TimelineItemBrush", 230, 125) })
            {
                var layer = new Border { Width = width, Height = 50, Background = (Brush)app.FindResource(key) };
                Canvas.SetLeft(layer, left);
                levels.Children.Add(layer);
                if (key == "TimelineItemBrush")
                    layer.Child = new Border { Width = 55, HorizontalAlignment = HorizontalAlignment.Right,
                        Background = (Brush)app.FindResource("TimelineDurationBrush") };
            }
            var row = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18),
                Background = (Brush)app.FindResource("DeviceListItemBrush") };
            Canvas.SetTop(row, 172);
            canvas.Children.Add(row);
        }
        canvas.Children.Add(card);
        canvas.Children.Add(segments);
        Canvas.SetLeft(card, 40); Canvas.SetTop(card, 32);
        Canvas.SetLeft(segments, 40); Canvas.SetTop(segments, 170);
        canvas.Measure(new Size(480, 240)); canvas.Arrange(new Rect(0, 0, 480, 240)); canvas.UpdateLayout();
        var indicator = (RoundedCardBorder)segments.Template.FindName("PART_Indicator", segments);
        Require(indicator.ShadowKind == CardShadowKind.Indicator && indicator.ShadowColor.A == 31 &&
                indicator.ActualHeight == 36 && indicator.Effect == null, "Indicator must use the centered 5px web shadow.");
        var image = new RenderTargetBitmap(480, 240, 96, 96, PixelFormats.Pbgra32);
        image.Render(canvas);
        var pixels = new byte[480 * 240 * 4];
        image.CopyPixels(pixels, 480 * 4, 0);
        int Red(int x, int y) => pixels[(y * 480 + x) * 4 + 2];
        // Render the same controls over two different backdrops. The foreground
        // must follow the desktop alpha, including a selection over its track.
        static int Blend(int bottom, int top, int alpha) =>
            (int)Math.Round((bottom * (255 - alpha) + top * alpha) / 255d);
        void VerifyBlend(int background)
        {
            int face = dark ? Blend(background, 36, 0xA4) : Blend(background, 255, 0x70);
            int track = dark ? Blend(background, 48, 0x90) : Blend(background, 0, 0x08);
            if (dark)
                Require(Red(320, 190) == Red(18, 190), "The idle track must match the device capsule over either backdrop.");
            int selected = dark ? Blend(track, 62, 0xCC) : Blend(track, 255, 0xEE);
            Require(Math.Abs(Red(200, 60) - face) <= 1 && Math.Abs(Red(320, 190) - track) <= 1 &&
                    Math.Abs(Red(140, 190) - selected) <= 2, $"Desktop material lost transparency in {mode}.");
        }
        VerifyBlend(backdrop.R);
        if (dark)
        {
            int outer = Red(200, 75), plot = Red(90, 75), row = Red(320, 75), duration = Red(390, 75);
            Require(plot - outer is >= 3 and <= 8 && row - outer is >= 3 and <= 8 &&
                    duration - row is >= 3 and <= 8 && Math.Abs(plot - row) <= 1,
                $"Uneven dark layers: outer={outer}, plot={plot}, row={row}, duration={duration}.");
        }
        var original = Red(200, 60);
        var alternate = dark ? Colors.White : Colors.Black;
        canvas.Background = new SolidColorBrush(alternate);
        canvas.UpdateLayout();
        var comparison = new RenderTargetBitmap(480, 240, 96, 96, PixelFormats.Pbgra32);
        comparison.Render(canvas);
        comparison.CopyPixels(pixels, 480 * 4, 0);
        VerifyBlend(alternate.R);
        Require(Math.Abs(Red(200, 60) - original) > 60, "The card must transmit the backdrop.");
        image.CopyPixels(pixels, 480 * 4, 0);
        // A dithered tail includes untouched pixels. Measure the whole straight
        // edge, then check every column at the face and beyond the tail.
        double MeanRed(int y) => Enumerable.Range(80, 320).Average(x => Red(x, y));
        Console.WriteLine($"Shadow profile {mode}: {MeanRed(128):F2}, {MeanRed(135):F2}, {MeanRed(149):F2}; center={Red(200,135)}");
        Require(MeanRed(128) < MeanRed(132) && MeanRed(132) < MeanRed(135) &&
                MeanRed(135) < backdrop.R && MeanRed(149) == backdrop.R,
            "Shadow must decay to the original backdrop.");
        for (int x = 80; x < 400; x++)
            Require(Red(x, 128) < Red(x, 135) && Red(x, 135) <= backdrop.R && Red(x, 149) == backdrop.R,
                $"Shadow discontinuity at column {x}.");
        for (int y = 128; y < 150; y++)
        {
            Require(Math.Abs(Red(200, y + 1) - Red(200, y)) <= 2, "Hard shadow boundary.");
            for (int x = 80; x < 400; x++)
                Require(Math.Abs(Red(x, y) - Red(200, y)) <= 1, "Shadow seam along a straight edge.");
        }
        var folder = System.IO.Path.Combine(Environment.CurrentDirectory, "runtime-data", "history-layout-dev274");
        System.IO.Directory.CreateDirectory(folder);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = System.IO.File.Create(System.IO.Path.Combine(folder, $"shadow-{mode}.png"));
        encoder.Save(file);
    }

    private static void Capture(FrameworkElement card, string mode, double width)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bounds = new Rect(0, 0, card.ActualWidth, card.ActualHeight);
            var surface = mode == ThemeService.DarkMode ? Color.FromRgb(28, 28, 29) : Color.FromRgb(242, 242, 246);
            dc.DrawRectangle(new SolidColorBrush(surface), null, bounds);
            dc.DrawRectangle(new VisualBrush(card), null, bounds);
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(card.ActualWidth * 1.25), (int)Math.Ceiling(card.ActualHeight * 1.25), 120, 120, PixelFormats.Pbgra32);
        bitmap.Render(visual); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var folder = System.IO.Path.Combine(Environment.CurrentDirectory, "runtime-data", "history-layout-dev274");
        System.IO.Directory.CreateDirectory(folder);
        using var file = System.IO.File.Create(System.IO.Path.Combine(folder, $"history-{width}-{mode}.png")); encoder.Save(file);
    }
    private static void VerifyDeepHistory(MainWindow window)
    {
        while (window.HasOlderSessions) { window.OlderHistoryToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(500); }
        var panel = Descendants<LanBuddy.Controls.SessionHistoryPanel>(window.SessionHistoryItems).Single();
        foreach (var index in new[] { 20, 40 })
        {
            for (var pass = 0; pass < 3; pass++)
            {
                var origin = panel.TranslatePoint(new Point(), window.DetailPanel).Y + window.DetailPanel.VerticalOffset;
                window.DetailPanel.ScrollToVerticalOffset(origin + panel.HeightForCount(index)); Pump();
            }
            Require(window.SessionHistoryItems.ItemContainerGenerator.ContainerFromIndex(index) is not null, "Mixed-height middle record was not realized.");
        }
        foreach (var width in new[] { 380d, 600d, 500d })
        {
            window.Width = width; Pump(700); window.DetailPanel.ScrollToBottom(); Pump();
            Require(window.SessionHistoryItems.ItemContainerGenerator.ContainerFromIndex(window.HistorySessionCount - 1) is not null, "Mixed-height last record was not reachable after resizing.");
            var cards = Descendants<LanBuddy.Controls.SessionHistoryRow>(window.SessionHistoryItems)
                .Select(row => (FrameworkElement)VisualTreeHelper.GetParent(row)).OrderBy(card => card.TranslatePoint(new Point(), panel).Y).ToArray();
            foreach (var card in cards)
            {
                var row = Descendants<LanBuddy.Controls.SessionHistoryRow>(card).Single();
                VerifyRow(row, (Border)row.Children[2], $"deep history, window={width}");
            }
            for (var i = 1; i < cards.Length; i++)
                Require(cards[i].TranslatePoint(new Point(), panel).Y >= cards[i - 1].TranslatePoint(new Point(0, cards[i - 1].ActualHeight), panel).Y - .5, "Deep mixed-height rows overlap.");
            Require(window.OlderHistoryToggle.TranslatePoint(new Point(), window.SessionHistoryCard).Y >= window.SessionHistoryDisclosure.TranslatePoint(new Point(0, window.SessionHistoryDisclosure.ActualHeight), window.SessionHistoryCard).Y,
                "History action overlaps the last revealed record.");
        }
        window.OlderHistoryToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(500);
        Require(window.VisibleHistoryCount == 3, "Deep history did not collapse back to three records.");
        window.SessionHistoryTitleText.BringIntoView(); Pump();
        Console.WriteLine("Mixed-height history PASS: 46 records, incremental reveal, middle/end virtualization, resize and collapse.");
    }
    private static void Pump(int milliseconds = 0)
    {
        var frame = new DispatcherFrame();
        if (milliseconds == 0) Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        else
        {
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; }; timer.Start();
        }
        Dispatcher.PushFrame(frame);
    }
}
