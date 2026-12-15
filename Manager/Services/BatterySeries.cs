namespace Relay.Manager.Services;

public sealed record BatteryPoint(DateTimeOffset Time, int Percent, bool Charging);

internal static class BatterySeries
{
    internal static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(45);

    internal static bool Add(List<BatteryPoint> points, BatteryPoint sample, DateTimeOffset now)
    {
        if (sample.Percent is < 0 or > 100 || sample.Time > now.AddSeconds(5) || sample.Time < now.AddDays(-30)) return false;
        if (points.Count > 0)
        {
            var last = points[^1];
            if (sample.Time <= last.Time) return false;
            if (sample.Percent == last.Percent && sample.Charging == last.Charging &&
                sample.Time - last.Time < TimeSpan.FromMinutes(20)) return false;
        }
        points.Add(sample);
        points.RemoveAll(p => p.Time < now.AddDays(-30));
        if (points.Count > 5000) points.RemoveRange(0, points.Count - 5000);
        return true;
    }

    // Only the most recent uninterrupted discharge is useful for a runtime estimate.
    internal static double? HoursLeft(IReadOnlyList<BatteryPoint> points, DateTimeOffset now)
    {
        if (points.Count < 2) return null;
        var last = points[^1];
        if (last.Charging || now - last.Time > MaxGap || last.Time > now.AddSeconds(5)) return null;
        int start = points.Count - 1;
        while (start > 0)
        {
            var earlier = points[start - 1];
            var next = points[start];
            if (earlier.Charging || earlier.Percent < next.Percent || next.Time - earlier.Time > MaxGap) break;
            --start;
        }
        double hours = (last.Time - points[start].Time).TotalHours;
        int drop = points[start].Percent - last.Percent;
        return hours >= 1 && drop >= 3 ? last.Percent * hours / drop : null;
    }
}
