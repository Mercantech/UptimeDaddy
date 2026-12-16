using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.DTOs;
using UptimeDaddy.API.Models;
using UptimeDaddy.API.Operations;

namespace UptimeDaddy.API.Services;

public sealed class MonitorDashboardService(AppDbContext db)
{
    public async Task<List<object>> GetDashboardMonitorsAsync(long userId,
        CancellationToken cancellationToken = default, int hours = 24, long? id = null)
    {
        var monitors = await db.Monitors.AsNoTracking().Where(m => m.UserId == userId &&
            (!id.HasValue || m.Id == id)).Include(m => m.Paths).ThenInclude(p => p.Pauses).OrderBy(m => m.BaseUrl)
            .AsSplitQuery().ToListAsync(cancellationToken);
        var mapped = await MapAsync(monitors, hours, false, cancellationToken);
        return monitors.Select(m => mapped[m.Id]).ToList();
    }

    public async Task<IReadOnlyDictionary<long, object>> GetDashboardMonitorsByIdsLookupAsync(
        IReadOnlyList<long> monitorIds, CancellationToken cancellationToken = default, int hours = 24)
    {
        if (monitorIds.Count == 0) return new Dictionary<long, object>();
        var monitors = await db.Monitors.AsNoTracking().Where(m => monitorIds.Contains(m.Id))
            .Include(m => m.Paths).ThenInclude(p => p.Pauses).AsSplitQuery().ToListAsync(cancellationToken);
        return await MapAsync(monitors, hours, true, cancellationToken);
    }

    public async Task<List<object>> GetDashboardMonitorsByIdsAsync(
        IReadOnlyList<long> monitorIds, CancellationToken cancellationToken = default, int hours = 24)
    {
        var mapped = await GetDashboardMonitorsByIdsLookupAsync(monitorIds, cancellationToken, hours);
        return monitorIds.Where(mapped.ContainsKey).Select(id => mapped[id]).ToList();
    }

    private async Task<Dictionary<long, object>> MapAsync(List<SiteMonitor> monitors, int hours,
        bool forPublication, CancellationToken ct)
    {
        var result = new Dictionary<long, object>();
        if (monitors.Count == 0) return result;
        var to = DateTime.UtcNow;
        var from = to.AddHours(-Math.Clamp(hours, 1, 744));
        var workspaceIds = monitors.Select(x => x.UserId).Distinct().ToList();
        var windows = await db.MaintenanceWindows.AsNoTracking().Where(w => workspaceIds.Contains(w.WorkspaceId) &&
            w.StartsAt <= to && w.EndsAt > from && (w.CancelledAt == null || w.CancelledAt > from)).ToListAsync(ct);
        var pathIds = monitors.SelectMany(m => m.Paths).Select(p => p.Id).ToList();
        var samples = db.Measurements.AsNoTracking().Where(m => pathIds.Contains(m.MonitorPathId) && m.CreatedAt <= to);
        // Keep the state at the left boundary, without counting an extra check.
        var seed = await samples.Where(m => m.CreatedAt < from).GroupBy(m => m.MonitorPathId)
            .Select(g => g.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).First()).ToListAsync(ct);
        var recent = await samples.Where(m => m.CreatedAt >= from).ToListAsync(ct);
        var grouped = seed.Concat(recent).ToLookup(m => m.MonitorPathId);
        foreach (var monitor in monitors)
        {
            var paths = monitor.Paths.OrderBy(p => p.Path).ThenBy(p => p.Id).ToList();
            var active = windows.Where(w => w.WorkspaceId == monitor.UserId &&
                (w.MonitorId == null || w.MonitorId == monitor.Id)).ToList();
            foreach (var path in paths)
            {
                path.Monitor = monitor;
                path.Measurements = grouped[path.Id].ToList();
            }
            var summary = MonitorRollupService.Calculate(paths, active, from, to);
            // Keep lower-case properties for existing server-side consumers.
            var rollup = new
            {
                isUp = summary.IsUp, uptimePercent = summary.UptimePercent,
                adjustedUptimePercent = summary.AdjustedUptimePercent, coveragePercent = summary.CoveragePercent,
                unknownSeconds = summary.UnknownSeconds, downtimeSeconds = summary.DowntimeSeconds,
                maintenanceNow = summary.MaintenanceNow, maintenanceSeconds = summary.MaintenanceSeconds,
                pausedNow = summary.PausedNow, pausedSeconds = summary.PausedSeconds,
                segments = summary.Segments, totalChecks = summary.TotalChecks, latestAt = summary.LatestAt,
                latestStatusCode = summary.LatestStatusCode, latestTotalTimeMs = summary.LatestTotalTimeMs
            };
            if (forPublication)
            {
                result[monitor.Id] = new { id = monitor.Id, rollup };
                continue;
            }
            result[monitor.Id] = new
            {
                id = monitor.Id, baseUrl = monitor.BaseUrl, intervalTime = monitor.IntervalTime,
                userId = monitor.UserId, sslExpiresAt = monitor.SslExpiresAt, hours,
                hasFavicon = !string.IsNullOrEmpty(monitor.FaviconBase64),
                sslWarning = SslExpiryAlertService.Warn(monitor, to),
                paths = paths.Select(p => MapPath(p, active, from, to)).ToList(), rollup
            };
        }
        return result;
    }

    private static object MapPath(MonitorPath path, List<MaintenanceWindow> windows, DateTime from, DateTime to)
    {
        var stats = MonitorRollupService.Calculate([path], windows, from, to);
        var latest = stats.LatestAt == null ? null :
            path.Measurements.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).FirstOrDefault();
        return new
        {
            path.Id, path.MonitorId, path.Path, path.DisplayLabel, path.Keyword, path.KeywordMustContain,
            path.CheckType, path.ConfigVersion, options = CheckOptions.Read(path),
            path.LastHeartbeatAt, path.HeartbeatDueAt, heartbeatDeadlineAt = HeartbeatService.Deadline(path),
            hasHeartbeatKey = path.HeartbeatHash != null,
            displayUrl = MonitorUrlParser.DisplayUrl(path.Monitor.BaseUrl, path.Path),
            stats.LatestStatusCode, stats.LatestTotalTimeMs, stats.LatestAt, stats.IsUp,
            stats.PausedNow, stats.PausedSeconds,
            stats.UptimePercent, stats.AdjustedUptimePercent, stats.CoveragePercent,
            stats.UnknownSeconds, stats.DowntimeSeconds, stats.Segments, measurementCount = stats.TotalChecks,
            latestMeasurement = latest == null ? null : new
            {
                latest.Id, latest.MonitorPathId, latest.StatusCode, latest.DnsLookupMs, latest.ConnectMs,
                latest.TlsHandshakeMs, latest.TimeToFirstByteMs, latest.TotalTimeMs, latest.CreatedAt,
                latest.KeywordMatched, latest.ErrorReason, latest.Observation,
                succeeded = MonitorStatusEvaluator.IsMeasurementUp(latest)
            }
        };
    }
}
