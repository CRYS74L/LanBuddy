using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace LanPod.Controls;

/// <summary>Reveals older rows without rebuilding the virtualized history tree.</summary>
public sealed class HistoryDisclosure : Decorator
{
    public static readonly DependencyProperty VisibleCountProperty = DependencyProperty.Register(nameof(VisibleCount),typeof(int),typeof(HistoryDisclosure),new FrameworkPropertyMetadata(0,FrameworkPropertyMetadataOptions.AffectsMeasure,CountChanged));
    public static readonly DependencyProperty TotalCountProperty = DependencyProperty.Register(nameof(TotalCount),typeof(int),typeof(HistoryDisclosure),new FrameworkPropertyMetadata(0,FrameworkPropertyMetadataOptions.AffectsMeasure));
    private static readonly DependencyProperty DisplayedCountProperty = DependencyProperty.Register("DisplayedCount",typeof(double),typeof(HistoryDisclosure),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsMeasure));
    public int VisibleCount {get=>(int)GetValue(VisibleCountProperty);set=>SetValue(VisibleCountProperty,value);}
    public int TotalCount {get=>(int)GetValue(TotalCountProperty);set=>SetValue(TotalCountProperty,value);}
    private double _fullHeight;
    private int _generation;
    private bool _resetPending;
    // The next (hidden) row begins after an 8 DIP gap. Keep its face outside the reveal.
    protected override Geometry GetLayoutClip(Size layoutSlotSize) =>
        RenderSize.Height <= 0 ? Geometry.Empty :
        new RectangleGeometry(new Rect(-16, -12, RenderSize.Width + 32, RenderSize.Height + 19));

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (!sizeInfo.HeightChanged) return;
        // With collapsed rows, the next row casts a shadow into the gap too.
        // Fade only the gap, leaving the displayed content fully opaque.
        var edge = RenderSize.Height;
        var fade = new LinearGradientBrush(Colors.Black, Colors.Transparent,
            new Point(0, edge), new Point(0, edge + 7)) { MappingMode = BrushMappingMode.Absolute };
        fade.Freeze();
        OpacityMask = fade;
    }

    // Blend into a gentler start as the moving edge travels farther.
    private sealed class HistoryEase(bool opening, double weight) : IEasingFunction
    {
        private readonly IEasingFunction _short = opening
            ? new QuinticEase { EasingMode = EasingMode.EaseOut }
            : new CubicEase { EasingMode = EasingMode.EaseInOut };

        public double Ease(double t)
        {
            var gentle = (1 - Math.Cos(Math.PI * t)) / 2;
            return (1 - weight) * _short.Ease(t) + weight * gentle;
        }
    }

    private static void CountChanged(DependencyObject source,DependencyPropertyChangedEventArgs args)
    {
        var host=(HistoryDisclosure)source;
        var current=(double)host.GetValue(DisplayedCountProperty);
        var target=(double)(int)args.NewValue;
        var generation=++host._generation;
        host.BeginAnimation(DisplayedCountProperty,null);host.SetValue(DisplayedCountProperty,target);
        if(host._resetPending || !host.IsLoaded || !SystemParameters.ClientAreaAnimation)return;
        var distance = Math.Abs(target - current);
        var weight = Math.Clamp((distance - 3) / 12, 0, 1);
        var opening = target > current;
        var duration = (opening ? 420 : 320) + (opening ? 240 : 320) * weight
            + Math.Clamp((distance - 15) * 7, 0, 240);
        var animation = new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(duration))
        {
            EasingFunction = new HistoryEase(opening, weight)
        };
        animation.Completed+=(_,_)=>{if(generation==host._generation)host.BeginAnimation(DisplayedCountProperty,null);};
        host.BeginAnimation(DisplayedCountProperty,animation,HandoffBehavior.SnapshotAndReplace);
    }
    public void Reset()
    {
        ++_generation;BeginAnimation(DisplayedCountProperty,null);
        _resetPending=true;InvalidateMeasure();
    }
    protected override Size MeasureOverride(Size available)
    {
        if(Child is null)return new Size();
        Child.Measure(new Size(available.Width,double.PositiveInfinity));
        _fullHeight=Child.DesiredSize.Height;
        if(_resetPending){_resetPending=false;SetValue(DisplayedCountProperty,(double)VisibleCount);}
        var displayed=(double)GetValue(DisplayedCountProperty);
        var panel=FindHistoryPanel(Child);
        var height=panel is not null ? panel.HeightForCount(displayed) : TotalCount>0 ? _fullHeight*Math.Clamp(displayed/TotalCount,0,1) : 0;
        // Clip the final row's trailing gap; the card owns the action spacing.
        return new Size(Child.DesiredSize.Width,Math.Max(0,height-8));
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(0,0,finalSize.Width,_fullHeight));
        return finalSize;
    }
    private static SessionHistoryPanel? FindHistoryPanel(DependencyObject root)
    {
        if(root is SessionHistoryPanel panel)return panel;
        for(var i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++)
            if(FindHistoryPanel(System.Windows.Media.VisualTreeHelper.GetChild(root,i)) is {} found)return found;
        return null;
    }
}
