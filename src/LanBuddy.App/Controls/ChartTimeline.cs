namespace LanBuddy.Controls;

internal sealed class ChartTimeline
{
    private double _anchorTime;
    private double _anchorTick;
    private double _sourceTime;
    private double _interval;
    private bool _initialized;

    public double Read(double now) => !_initialized ? 0 : _anchorTime + Math.Max(0, now - _anchorTick);

    public void Observe(double sourceTime, double intervalSeconds, double now)
    {
        var target = sourceTime;
        var reset = !_initialized || intervalSeconds != _interval;
        if (reset || sourceTime != _sourceTime)
        {
            _anchorTime = reset ? target : Math.Max(target, Read(now));
            _anchorTick = now;
            _sourceTime = sourceTime;
            _interval = intervalSeconds;
        }
        _initialized = true;
    }

    public void Reset() => _initialized = false;
}
