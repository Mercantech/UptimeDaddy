using UptimeDaddy.API.Models;
using UptimeDaddy.API.Operations;

namespace UptimeDaddy.API.Services;

public static class MonitorRollupService
{
    public record Summary(bool? IsUp, double? UptimePercent, double? AdjustedUptimePercent,
        double CoveragePercent, double UnknownSeconds, double DowntimeSeconds, double MaintenanceSeconds,
        bool MaintenanceNow, List<bool?> Segments, int TotalChecks, DateTime? LatestAt,
        int? LatestStatusCode, double? LatestTotalTimeMs, bool PausedNow = false, double PausedSeconds = 0);

    private readonly record struct Delta(DateTime At, int Up, int Down, int Planned, int Paused = 0);

    // Sweep the union of path states and maintenance windows. A known outage on
    // any path overrides missing data. Healthy requires all paths to be covered.
    public static Summary Calculate(IReadOnlyCollection<MonitorPath> paths,
        IReadOnlyCollection<MaintenanceWindow> windows, DateTime from, DateTime to)
    {
        if (to <= from) throw new ArgumentOutOfRangeException(nameof(to));
        var events = new List<Delta>();
        var latest = new List<Measurement>();
        var count = 0;
        foreach (var path in paths)
        {
            var pauses = path.Pauses.Where(p => p.StartedAt <= to).OrderBy(p => p.StartedAt).ToArray();
            foreach (var pause in pauses)
            {
                if (pause.EndedAt <= from) continue;
                events.Add(new Delta(pause.StartedAt < from ? from : pause.StartedAt, 0, 0, 0, 1));
                if (pause.EndedAt is DateTime endAt && endAt <= to)
                    events.Add(new Delta(endAt, 0, 0, 0, -1));
            }
            var samples = path.Measurements.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToArray();
            // A measurement before a pause remains historical. It must not colour the first
            // seconds after resuming, even if its normal expiry time hasn't passed yet.
            if (samples.Length > 0 && (pauses.Length == 0 || pauses[^1].EndedAt <= samples[^1].CreatedAt))
                latest.Add(samples[^1]);
            var nextPause = 0;
            for (var i = 0; i < samples.Length; i++)
            {
                var sample = samples[i];
                var start = sample.CreatedAt;
                if (start > to) continue;
                while (nextPause < pauses.Length && pauses[nextPause].EndedAt <= start) nextPause++;
                if (nextPause < pauses.Length && pauses[nextPause].StartedAt <= start) continue;
                if (start >= from) count++;
                var up = MonitorStatusEvaluator.IsMeasurementUp(sample);
                var interval = sample.IntervalSeconds ?? path.Monitor.IntervalTime;
                var end = i + 1 == samples.Length ? DateTime.MaxValue : samples[i + 1].CreatedAt;
                if (nextPause < pauses.Length && pauses[nextPause].StartedAt < end)
                    end = pauses[nextPause].StartedAt;
                if (interval > 0)
                {
                    var expires = start.AddSeconds(Math.Max(90, interval * 2d));
                    if (expires < end) end = expires;
                }
                if (end <= from || start >= end) continue;
                if (start < from) start = from;
                events.Add(new Delta(start, up ? 1 : 0, up ? 0 : 1, 0));
                if (end <= to) events.Add(new Delta(end, up ? -1 : 0, up ? 0 : -1, 0));
            }
        }

        foreach (var w in windows)
        {
            var begin = w.StartsAt < from ? from : w.StartsAt;
            var end = w.CancelledAt < w.EndsAt ? w.CancelledAt.Value : w.EndsAt;
            if (begin >= end || begin > to) continue;
            events.Add(new Delta(begin, 0, 0, 1));
            if (end <= to) events.Add(new Delta(end, 0, 0, -1));
        }

        const int buckets = 24;
        var segments = new bool?[buckets];
        var duration = (to - from).TotalSeconds;
        var elapsed = from;
        int success = 0, fail = 0, planned = 0, paused = 0;
        double known = 0, down = 0, adjustedKnown = 0, adjustedDown = 0, maintenance = 0, pausedSeconds = 0;
        bool? State() => fail > 0 ? false : success == paths.Count - paused && success > 0 ? true : null;
        events.Add(new Delta(to, 0, 0, 0));
        events.Sort((a, b) => a.At.CompareTo(b.At));
        foreach (var point in events)
        {
            if (point.At > elapsed)
            {
                var span = (point.At - elapsed).TotalSeconds;
                if (paused > 0 && paused == paths.Count) pausedSeconds += span;
                if (planned > 0) maintenance += span;
                if (State() is bool up)
                {
                    known += span;
                    if (!up) down += span;
                    if (planned == 0)
                    {
                        adjustedKnown += span;
                        if (!up) adjustedDown += span;
                    }
                    var first = (int)Math.Floor((elapsed - from).TotalSeconds / duration * buckets);
                    var limit = (int)Math.Ceiling((point.At - from).TotalSeconds / duration * buckets);
                    for (int i = first; i < Math.Min(limit, buckets); i++)
                        segments[i] = segments[i] == false ? false : up;
                }
                elapsed = point.At;
            }
            success += point.Up;
            fail += point.Down;
            planned += point.Planned;
            paused += point.Paused;
        }
        static double? Percent(double seconds, double lost) => seconds <= 0 ? null :
            Math.Round(Math.Clamp((seconds - lost) / seconds, 0, 1) * 100, 2);
        var representative = latest.OrderBy(MonitorStatusEvaluator.IsMeasurementUp)
            .ThenByDescending(m => m.TotalTimeMs).FirstOrDefault();
        var eligible = duration - pausedSeconds;
        return new Summary(State(), Percent(known, down), Percent(adjustedKnown, adjustedDown),
            eligible <= 0 ? 0 : Math.Round(Math.Min(1, known / eligible) * 100, 2), Math.Max(0, eligible - known), down,
            maintenance, planned > 0, segments.ToList(), count, latest.Max(m => (DateTime?)m.CreatedAt),
            representative?.StatusCode, representative?.TotalTimeMs, paused > 0 && paused == paths.Count, pausedSeconds);
    }
}
