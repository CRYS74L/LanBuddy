using LanBuddy.Models;

namespace LanBuddy.Services;

// Presentation-only sampling clock. Keep raw arrivals in the history buffer;
// neither reported rates nor byte-delta calculations use this projected time.
internal static class TrafficSampleGrid
{
    internal static IReadOnlyList<TrafficSample> Project(IReadOnlyList<TrafficSample> samples,
        IReadOnlyDictionary<DateTimeOffset, TrafficSample>? retained = null)
    {
        if (samples.Count == 0) return [];
        var result = new List<TrafficSample>(samples.Count);
        var start = 0;
        var period = samples.Select(s => s.IntervalSeconds).FirstOrDefault(p => p is > 0);
        period ??= Estimate(samples);
        for (var i = 1; i <= samples.Count; i++)
        {
            var next = i < samples.Count ? samples[i].IntervalSeconds : null;
            if (i < samples.Count && (next is not > 0 || Math.Abs(next.Value - period.Value) <= Math.Max(.1, period.Value * .04))) continue;
            AppendEpoch(start, i, period.Value);
            start = i;
            if (next is > 0) period = next;
        }
        return result;

        void AppendEpoch(int first, int end, double seconds)
        {
            var ticks = Math.Max(1L, (long)Math.Round(seconds * TimeSpan.TicksPerSecond));
            var slots = new long[end - first];
            var origin = (samples[first].ReceivedAt ?? samples[first].Timestamp).UtcTicks;
            for (var i = first + 1; i < end; i++)
            {
                var gap = ((samples[i].ReceivedAt ?? samples[i].Timestamp) -
                    (samples[i - 1].ReceivedAt ?? samples[i - 1].Timestamp)).Ticks;
                slots[i - first] = slots[i - first - 1] + Math.Max(1, (long)Math.Round(gap / (double)ticks));
                // Fit the initial grid to observed arrivals. A retained anchor
                // below keeps that phase fixed on subsequent updates.
                origin = Math.Min(origin, (samples[i].ReceivedAt ?? samples[i].Timestamp).UtcTicks - slots[i - first] * ticks);
            }
            // A later cadence estimate can change the proposed grid for the
            // entire buffer. Preserve every published slot and gap, anchoring
            // only the unseen suffix to the last published timestamp.
            for (var i = first; i < end; i++)
            {
                var sample = samples[i];
                var received = sample.ReceivedAt ?? sample.Timestamp;
                var offset = slots[i - first] * ticks;
                if (retained is not null && retained.TryGetValue(received, out var prior))
                {
                    result.Add(sample with { Timestamp = prior.Timestamp, ReceivedAt = received,
                        IntervalSeconds = prior.IntervalSeconds, StartsNewSegment = prior.StartsNewSegment });
                    origin = prior.Timestamp.UtcTicks - offset;
                    continue;
                }
                if (result.Count > 0 && origin + offset <= result[^1].Timestamp.UtcTicks)
                    origin += ((result[^1].Timestamp.UtcTicks - origin - offset) / ticks + 1) * ticks;
                result.Add(sample with {
                    Timestamp = new DateTimeOffset(origin + offset, TimeSpan.Zero).ToOffset(sample.Timestamp.Offset),
                    ReceivedAt = received,
                    IntervalSeconds = seconds,
                    StartsNewSegment = sample.StartsNewSegment || first > 0 && i == first ||
                        i > first && slots[i - first] - slots[i - first - 1] > 1
                });
            }
        }
    }

    private static double Estimate(IReadOnlyList<TrafficSample> samples)
    {
        var gaps = samples.Zip(samples.Skip(1), (a, b) =>
            ((b.ReceivedAt ?? b.Timestamp) - (a.ReceivedAt ?? a.Timestamp)).TotalSeconds).Where(g => g > 0).Take(12).Order().ToArray();
        if (gaps.Length == 0) return 1; // One point has no spacing yet.
        var median = gaps[gaps.Length / 2];
        var close = gaps.Where(g => Math.Abs(g - median) <= Math.Max(.2, median * .3)).ToArray();
        var value = close.Average();
        var rounded = Math.Round(value);
        return Math.Max(.001, rounded > 0 && Math.Abs(value - rounded) <= .15 ? rounded : Math.Round(value, 3));
    }
}
