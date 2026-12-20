using System.Windows.Media;
using LanBuddy.Models;
using Point = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Color = System.Windows.Media.Color;

namespace LanBuddy.Controls;

// Geometry stays in seconds/KiB. Viewport changes update its transform, while
// paths change only when their visible measured intervals change.
internal sealed class TrafficSeriesDrawing
{
    internal const double StrokeThickness = 2.5;
    private readonly bool _isUpload;
    private readonly GeometryGroup _line;
    private readonly GeometryGroup _area;
    private readonly MatrixTransform _transform;
    private readonly MatrixTransform _geometryTransform = new();
    private readonly TranslateTransform _timelineTranslation = new();
    private readonly DrawingGroup _lineDrawing = new();
    private readonly DrawingGroup _areaDrawing = new();
    private readonly DrawingGroup _drawing = new();
    private readonly DrawingGroup _dotsDrawing = new();
    private readonly bool _externalTranslation;
    internal Drawing Drawing => _drawing;
    private Point[] _points = [];
    private Point[][] _runs = [];
    private EChartsCurve.Segment[] _currentSegments = [];
    private EChartsCurve.Segment[] _drawnSegments = [];
    private bool _geometryDirty;
    private double? _baseOffset;
    private double _visibleStart = double.NegativeInfinity, _visibleEnd = double.PositiveInfinity;
    private int _firstDrawn = -1, _lastDrawn = -1;
    private Pen? _pen;
    private LinearGradientBrush? _fill;
    private Color _color;
    private double _top, _bottom;

    internal TrafficSeriesDrawing(bool isUpload, MatrixTransform transform, bool externalTranslation = false)
    {
        _isUpload = isUpload;
        _transform = transform;
        _externalTranslation = externalTranslation;
        _line = new GeometryGroup { Transform = _geometryTransform };
        _area = new GeometryGroup { Transform = _geometryTransform };
        _lineDrawing.Transform = _timelineTranslation;
        _areaDrawing.Transform = _timelineTranslation;
        _drawing.Children.Add(_areaDrawing);
        _drawing.Children.Add(_lineDrawing);
        _drawing.Children.Add(_dotsDrawing);
    }

    internal void SetSamples(IReadOnlyList<TrafficSample> samples, DateTimeOffset origin, bool live = false)
    {
        var runs = new List<Point[]>();
        var run = new List<Point>();
        foreach (var sample in samples)
        {
            var measured = _isUpload ? sample.HasUploadSample : sample.HasDownloadSample;
            if ((sample.StartsNewSegment || !measured) && run.Count > 0) { runs.Add(run.ToArray()); run.Clear(); }
            if (measured)
                run.Add(new Point((sample.Timestamp - origin).TotalSeconds,
                    -(_isUpload ? sample.UploadBytesPerSecond : sample.DownloadBytesPerSecond) / 1024d));
        }
        if (run.Count > 0) runs.Add(run.ToArray());
        _runs = runs.ToArray();
        var open = live && _runs.Length > 0 && _runs[^1].Length > 1 &&
            _runs[^1][^1].X == (samples[^1].Timestamp - origin).TotalSeconds;
        _currentSegments = _runs.SelectMany(run => SampleCurve.Build(run, open && run == _runs[^1])).ToArray();
        _points = _runs.SelectMany(run => run).ToArray();
        _geometryDirty = true;
    }

    private void UpdateVisibleGeometry()
    {
        var first = 0;
        while (first < _currentSegments.Length && _currentSegments[first].End.X < _visibleStart) first++;
        // Two complete intervals on either side keep rounded caps outside the clip.
        first = Math.Max(0, first - 2 * SampleCurve.Steps);
        var last = first;
        while (last < _currentSegments.Length && _currentSegments[last].Start.X <= _visibleEnd) last++;
        last = Math.Min(_currentSegments.Length, last + 2 * SampleCurve.Steps);
        if (!_geometryDirty && first == _firstDrawn && last == _lastDrawn) return;
        _geometryDirty = false; _firstDrawn = first; _lastDrawn = last;
        var visibleSegments = _currentSegments.AsSpan(first, last - first);
        if (visibleSegments.SequenceEqual(_drawnSegments)) return;
        _drawnSegments = visibleSegments.ToArray();
        _line.Children.Clear(); _area.Children.Clear();
        if (_drawnSegments.Length == 0) return;
        // Preserve the original controls, including neighboring segments at
        // both edges. Hidden history stays available for range/hover queries
        // without sending all ten minutes through the rasterizer each frame.
        _line.Children.Add(TrafficChart.BuildSampleGeometry(_points, 0, false, _drawnSegments));
        _area.Children.Add(TrafficChart.BuildSampleGeometry(_points, 0, true, _drawnSegments));
    }

    internal SampleCurve.Bounds? VisibleBounds(double start, double end)
    {
        _visibleStart = start; _visibleEnd = end;
        UpdateVisibleGeometry();
        return SampleCurve.VisibleBounds(_points, _currentSegments, start, end, easeEntry: true);
    }

    internal double MarkerY(double screenX)
    {
        var matrix = _transform.Matrix;
        var seconds = (screenX - matrix.OffsetX) / matrix.M11;
        return SampleCurve.ValueAt(_points, _currentSegments, seconds) * matrix.M22 + matrix.OffsetY;
    }

    internal void Draw(DrawingContext dc, Brush brush, double top, double bottom)
    {
        UpdateDrawing(brush, top, bottom);
        dc.DrawDrawing(_drawing);
    }

    internal void UpdateDrawing(Brush brush, double top, double bottom)
    {
        if (_geometryDirty) UpdateVisibleGeometry();
        if (_points.Length == 0)
        {
            if (_dotsDrawing.Children.Count > 0) _dotsDrawing.Children.Clear();
            return;
        }
        // Scrolling changes only a drawing's translation. Putting that changing
        // offset on Geometry.Transform dirties both paths and retessellates all
        // ten minutes of curves on every frame, even with unchanged samples.
        var matrix = _transform.Matrix;
        // Keep the initial pixel origin in the matrix. Translating by only
        // the scroll delta avoids extra rounding at fractional DPI.
        var origin = _baseOffset ??= _externalTranslation ? 0 : matrix.OffsetX;
        _timelineTranslation.X = _externalTranslation ? 0 : matrix.OffsetX - origin;
        matrix.OffsetX = origin;
        if (_geometryTransform.Matrix != matrix) _geometryTransform.Matrix = matrix;
        var color = ((SolidColorBrush)brush).Color;
        if (_pen is null || color != _color || top != _top || bottom != _bottom)
        {
            _color = color; _top = top; _bottom = bottom;
            var stroke = new SolidColorBrush(color) { Opacity = .9 }; stroke.Freeze();
            _pen = new Pen(stroke, StrokeThickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            _pen.Freeze();
            _fill = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(0, top), EndPoint = new Point(0, bottom)
            };
            _fill.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(color.A * .15), color.R, color.G, color.B), 0));
            _fill.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1));
            _fill.Freeze();
            _lineDrawing.Children.Clear();
            _lineDrawing.Children.Add(new GeometryDrawing(null, _pen, _line));
            _areaDrawing.Children.Clear();
            _areaDrawing.Children.Add(new GeometryDrawing(_fill, null, _area));
        }
        if (_points.Length == 1 || _runs.Any(run => run.Length == 1) || _dotsDrawing.Children.Count > 0)
        {
            var pointMatrix = _transform.Matrix;
            if (_externalTranslation) pointMatrix.OffsetX = 0;
            using var dc = _dotsDrawing.Open();
            foreach (var run in _runs.Where(run => run.Length == 1))
                dc.DrawEllipse(brush, null, pointMatrix.Transform(run[0]), 2.5, 2.5);
        }
    }
}
