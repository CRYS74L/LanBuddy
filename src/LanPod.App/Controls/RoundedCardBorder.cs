using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;

namespace LanPod.Controls;

public enum CardShadowKind { Card, Duration, Inset }

/// <summary>Paint the surface separately from its content so live charts and text stay sharp.</summary>
public sealed class RoundedCardBorder : Border
{
    public static readonly DependencyProperty ShadowColorProperty = DependencyProperty.Register(
        nameof(ShadowColor), typeof(Color), typeof(RoundedCardBorder),
        new FrameworkPropertyMetadata(Colors.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ShadowKindProperty = DependencyProperty.Register(
        nameof(ShadowKind), typeof(CardShadowKind), typeof(RoundedCardBorder),
        new FrameworkPropertyMetadata(CardShadowKind.Card, FrameworkPropertyMetadataOptions.AffectsRender));
    public Color ShadowColor { get => (Color)GetValue(ShadowColorProperty); set => SetValue(ShadowColorProperty, value); }
    public CardShadowKind ShadowKind { get => (CardShadowKind)GetValue(ShadowKindProperty); set => SetValue(ShadowKindProperty, value); }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hit) =>
        new Rect(RenderSize).Contains(hit.HitPoint) ? base.HitTestCore(hit) : null;

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (BorderThickness.Left != BorderThickness.Right ||
            BorderThickness.Left != BorderThickness.Top ||
            BorderThickness.Left != BorderThickness.Bottom ||
            CornerRadius.TopLeft != CornerRadius.TopRight ||
            CornerRadius.TopLeft != CornerRadius.BottomLeft ||
            CornerRadius.TopLeft != CornerRadius.BottomRight)
        {
            base.OnRender(drawingContext);
            return;
        }
        var size = RenderSize;
        if (size.Width <= 0 || size.Height <= 0) return;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var stroke = Math.Round(BorderThickness.Left * dpi) / dpi;
        var radius = Math.Min(CornerRadius.TopLeft, Math.Min(size.Width, size.Height) / 2);
        if (ShadowColor.A > 0)
        {
            var bounds = new Rect(size);
            if (ShadowKind == CardShadowKind.Inset)
            {
                drawingContext.DrawRoundedRectangle(Background, null, bounds, radius, radius);
                drawingContext.PushClip(new RectangleGeometry(bounds, radius, radius));
                for (var i = 1; i <= 5; i++)
                {
                    var alpha = (byte)Math.Round(ShadowColor.A * (6 - i) / 30d);
                    if (alpha > 0)
                        drawingContext.DrawRoundedRectangle(null, new Pen(ShadowInk[alpha], 2 * i), bounds, radius, radius);
                }
                drawingContext.Pop();
            }
            else
            {
                DrawShadow(drawingContext, bounds, radius, ShadowColor.A, ShadowKind == CardShadowKind.Duration);
                drawingContext.DrawRoundedRectangle(Background, null, bounds, radius, radius);
            }
            return;
        }
        // Centered MaxWidth containers can position a card at a fractional
        // device pixel. Snap both edges of the stroke, not just its centerline;
        // otherwise a side becomes two half-opacity pixels while the top is one.
        var guidelines = new GuidelineSet();
        foreach (var x in new[] { 0, stroke, size.Width - stroke, size.Width }) guidelines.GuidelinesX.Add(x);
        foreach (var y in new[] { 0, stroke, size.Height - stroke, size.Height }) guidelines.GuidelinesY.Add(y);
        drawingContext.PushGuidelineSet(guidelines);
        if (stroke <= 0)
        {
            drawingContext.DrawRoundedRectangle(Background, null, new Rect(size), radius, radius);
        }
        else
        {
            // Keep fill and outline disjoint. Painting a translucent outline on
            // top of the fill increases its alpha and creates a bright edge.
            var inner = new Rect(stroke, stroke, Math.Max(0, size.Width - 2 * stroke), Math.Max(0, size.Height - 2 * stroke));
            var innerRadius = Math.Max(0, radius - stroke);
            drawingContext.DrawRoundedRectangle(Background, null, inner, innerRadius, innerRadius);
            if (BorderBrush is not null)
            {
                var ring = new GeometryGroup { FillRule = FillRule.EvenOdd };
                ring.Children.Add(new RectangleGeometry(new Rect(size), radius, radius));
                ring.Children.Add(new RectangleGeometry(inner, innerRadius, innerRadius));
                drawingContext.DrawGeometry(BorderBrush, null, ring);
            }
        }
        drawingContext.Pop();
    }

    private static readonly SolidColorBrush[] ShadowInk = Enumerable.Range(0, 256).Select(alpha =>
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)alpha, 0, 0, 0));
        brush.Freeze();
        return brush;
    }).ToArray();

    // Approximate the CSS blur with nested Gaussian samples. Exclude the entire
    // face, including for translucent fills. No bitmap of the child tree is needed.
    internal static void DrawShadow(DrawingContext dc, Rect box, double radius, byte opacity, bool duration = false)
    {
        var offset = duration ? 3 : 2;
        var sigma = duration ? 7 : 6;
        var reach = sigma * 3;
        var outside = new GeometryGroup { FillRule = FillRule.EvenOdd };
        outside.Children.Add(new RectangleGeometry(Rect.Inflate(box, reach + offset, reach + offset)));
        outside.Children.Add(new RectangleGeometry(box, radius, radius));
        dc.PushClip(outside);
        box.Offset(0, offset);
        double cumulative = 0;
        for (var i = -offset; i <= reach; i++)
        {
            var target = opacity * Math.Exp(-0.5 * i * i / (sigma * sigma)) / (sigma * Math.Sqrt(2 * Math.PI));
            var alpha = (int)Math.Round(cumulative + target);
            cumulative += target - alpha;
            if (alpha == 0 || box.Width <= -2 * i || box.Height <= -2 * i) continue;
            var r = Math.Max(0, radius + i);
            dc.DrawRoundedRectangle(ShadowInk[alpha], null, Rect.Inflate(box, i, i), r, r);
        }
        dc.Pop();
    }
}
