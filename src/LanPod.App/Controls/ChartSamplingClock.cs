using LanPod.Models;

namespace LanPod.Controls;

// The viewport runs on the monotonic frame clock. Samples determine available
// history, not scroll speed. Correct only slow drift between the two clocks.
internal sealed class ChartSamplingClock
{
    private double _position, _tick, _period;
    private bool _initialized;
    internal bool Live { get; private set; }

    internal DateTimeOffset Read(IReadOnlyList<TrafficSample> samples, double wall, double tick, double interval)
    {
        var elapsed = tick - _tick;
        _tick = tick;
        if (samples.Count == 0)
        {
            Reset();
            return DateTimeOffset.FromUnixTimeMilliseconds((long)(wall * 1000)).ToLocalTime();
        }
        var last = samples[^1];
        var period = Math.Max(.001, last.IntervalSeconds ?? interval);
        var age = wall - ((last.ReceivedAt ?? last.Timestamp) - DateTimeOffset.UnixEpoch).TotalSeconds;
        var wasLive = Live;
        Live = age <= Math.Max(1.5 * period, period + 1);
        if (Live && (samples.Count <= 2 || last.StartsNewSegment || samples[^2].StartsNewSegment))
        {
            _initialized = false;
            return last.StartsNewSegment || samples.Count == 1 ? last.Timestamp : samples[^2].Timestamp;
        }

        // One period covers the wait for another measurement, the other
        // protects the unconfirmed tangent. Account for observed arrival jitter.
        var phase = double.PositiveInfinity;
        for (var i = samples.Count - 1; i >= Math.Max(0, samples.Count - 8); i--)
        {
            var s = samples[i];
            phase = Math.Min(phase, (s.Timestamp - (s.ReceivedAt ?? s.Timestamp)).TotalSeconds);
            if (s.StartsNewSegment) break;
        }
        var reserve = Math.Min(.8, period * .16);
        var target = wall + phase - 2 * period - reserve;
        var at = (last.Timestamp - DateTimeOffset.UnixEpoch).TotalSeconds;
        var startup = Live && (samples.Count == 3 || samples.Count > 3 && samples[^3].StartsNewSegment);
        if (startup)
        {
            // The first complete interval has no earlier history to scroll in.
            var width = (samples[^2].Timestamp - samples[^3].Timestamp).TotalSeconds;
            target = (samples[^3].Timestamp - DateTimeOffset.UnixEpoch).TotalSeconds +
                Math.Max(0, age) * width / (period + reserve);
        }
        if (!_initialized || elapsed > 1 || period != _period || !wasLive && Live || startup)
            _position = target;
        else if (elapsed > 0)
        {
            _position += elapsed;
            _position += Math.Clamp(target - _position, -elapsed * .02, elapsed * .02);
        }
        if (Live)
        {
            var frontier = (samples[^2].Timestamp - DateTimeOffset.UnixEpoch).TotalSeconds;
            _position = Math.Min(_position, frontier);
        }
        _initialized = true;
        _period = period;
        return last.Timestamp.AddSeconds(_position - at);
    }

    internal void Reset() { Live = false; _initialized = false; }
}
