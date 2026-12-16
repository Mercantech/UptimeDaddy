using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Services;

namespace UptimeDaddy.API.Operations;

public static class Maintenance
{
    internal static bool Covers(MaintenanceWindow w, long monitor, DateTime at) =>
        (w.MonitorId == monitor || w.MonitorId == null) && w.StartsAt <= at && w.EndsAt > at &&
        (w.CancelledAt == null || w.CancelledAt > at);

    public static async Task EvaluateAsync(AppDbContext db, DateTime now, CancellationToken ct)
    {
        var due = await db.MaintenanceWindows.Where(w =>
            (w.EndsAt <= now || w.CancelledAt != null) && w.RestoredAt == null &&
            (w.EvaluatedAt == null || w.WaitingForData || w.OverrunAt != null))
            .OrderBy(x => x.EndsAt).ToListAsync(ct);
        foreach (var window in due)
        {
            var end = window.CancelledAt ?? window.EndsAt;
            if (end < window.StartsAt || window.MonitorId == null) continue;
            var id = window.MonitorId.Value;
            var area = window.WorkspaceId;
            await using var tx = db.Database.IsNpgsql() && db.Database.CurrentTransaction == null
                ? await db.Database.BeginTransactionAsync(ct) : null;
            await AlertQueue.LockWorkspace(db, area, ct);
            var paths = await db.MonitorPaths.Include(p => p.Monitor).Include(p => p.MonitorIncidentState)
                .Where(p => p.MonitorId == id && p.Monitor.UserId == area &&
                    !p.Pauses.Any(a => a.EndedAt == null)).ToListAsync(ct);
            if (paths.Count == 0)
            {
                window.EvaluatedAt = window.RestoredAt = now;
                window.Version++;
                await db.SaveChangesAsync(ct);
                if (tx != null) await tx.CommitAsync(ct);
                continue;
            }
            var pathIds = paths.Select(p => p.Id).ToArray();
            var latest = await db.Measurements.AsNoTracking().Where(m => pathIds.Contains(m.MonitorPathId))
                .GroupBy(m => m.MonitorPathId).Select(g => g.OrderByDescending(m => m.CreatedAt).First())
                .ToDictionaryAsync(m => m.MonitorPathId, ct);
            var active = await AlertQueue.Complete(db).Where(i => i.WorkspaceId == area && i.RecoveredAt == null).ToListAsync(ct);
            var plan = DutyPlan.Read(await db.OperationsSettings.FindAsync([area], ct));
            var unknown = false;
            var late = false;
            var fault = false;
            foreach (var path in paths)
            {
                var state = path.MonitorIncidentState;
                if (state == null || !state.Initialized || !latest.TryGetValue(path.Id, out var sample) ||
                    (path.CheckType != "heartbeat" && sample.CreatedAt < now.AddSeconds(-Math.Max(90, path.Monitor.IntervalTime * 2d))))
                {
                    unknown = true;
                    continue;
                }
                if (state.LastIsUp) continue;
                fault = true;
                if (state.LastTransitionAt < window.StartsAt || state.LastTransitionAt >= end) continue;
                late = true;
                MonitorStatusAlertService.Open(db, active, plan, path, state.LastTransitionAt, end);
            }
            var wasWaiting = window.WaitingForData;
            window.EvaluatedAt = now;
            window.Version++;
            window.WaitingForData = unknown && !fault;
            if (window.WaitingForData && !wasWaiting && window.OverrunAt == null)
            {
                db.AlertDeliveries.Add(AlertQueue.Step(area, now, plan.Rules(plan.Severity).First(),
                    "unknown", $"Mangler måling efter vedligeholdelse · {window.Title}"));
            }
            if (late && window.OverrunAt == null)
            {
                window.OverrunAt = now;
                db.AlertDeliveries.Add(AlertQueue.Subscribers(area, [id], "Vedligeholdelsen trækker ud",
                    window.Title + " · Tjenesten er fortsat nede. Vi følger udviklingen.", $"overrun-{window.Id}"));
            }
            if (!fault && !unknown && window.OverrunAt != null)
            {
                window.RestoredAt = now;
                db.AlertDeliveries.Add(AlertQueue.Subscribers(area, [id], "Driften er genoprettet",
                    window.Title + " · Tjenesten er i drift igen.", $"restored-{window.Id}"));
            }
            await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        }
    }

    public static async Task CheckDutyAsync(AppDbContext db, DateTime now, CancellationToken ct)
    {
        var open = await AlertQueue.Complete(db).Where(x => x.RecoveredAt == null).ToListAsync(ct);
        foreach (var group in open.GroupBy(x => x.WorkspaceId))
        {
            var plan = DutyPlan.Read(await db.OperationsSettings.FindAsync([group.Key], ct));
            var members = await AlertQueue.Members(db, group.Key, ct);
            var duty = plan.At(now).Primary;
            if (!members.Contains(duty ?? 0)) duty = null;
            foreach (var issue in group)
            {
                if (issue.OwnerId.HasValue && !members.Contains(issue.OwnerId.Value))
                {
                    issue.OwnerId = null;
                    issue.HandoverTo = null;
                    issue.CancelPending(true);
                    issue.Record("Den ansvarlige har ikke længere adgang. Sagen kræver ny bemanding.");
                    issue.Deliveries.Add(AlertQueue.Step(group.Key, now, plan.Rules(issue.Severity).First(), "alarm"));
                    AlertQueue.Enqueue(issue, plan, now.AddTicks(1));
                }
                if (issue.HandoverTo.HasValue && !members.Contains(issue.HandoverTo.Value))
                {
                    issue.CancelPending(true);
                    issue.HandoverTo = null;
                    issue.Record("Overdragelsen blev annulleret, fordi modtageren ikke længere har adgang.");
                }
                if (issue.LastDutyId == duty) continue;
                issue.LastDutyId = duty;
                issue.Version++;
                if (issue.OwnerId == null)
                {
                    // Hand off unclaimed alarms immediately while keeping the original escalation deadlines.
                    if (duty.HasValue && !issue.Deliveries.Any(d => d.Kind == "alarm" && d.Channel == "step" &&
                        d.State == "pending" && d.Deadline <= now))
                    {
                        issue.Record("Ny vagt adviseret om ubesvaret alarm.");
                        var rule = plan.Rules(issue.Severity).First();
                        issue.Deliveries.Add(AlertQueue.Step(group.Key, now, new AlertStep(0, "duty", rule.Channels),
                            "alarm", "Vagtskifte · afventer ansvar"));
                    }
                    continue;
                }
                issue.CancelPending(true);
                issue.HandoverTo = duty == issue.OwnerId ? null : duty;
                if (issue.HandoverTo.HasValue)
                {
                    issue.Record("Vagtskifte · afventer bekræftet overdragelse");
                    issue.Deliveries.Add(Handover(issue, duty!.Value, now));
                }
            }
        }
        await db.SaveChangesAsync(ct);
    }

    internal static AlertDelivery Handover(Incident issue, long actorId, DateTime now) =>
        AlertQueue.Step(issue.WorkspaceId, now, new AlertStep(0, "fixed", ["email", "push"], ActorId: actorId),
            "handover", "Du er blevet bedt om at overtage sagen");
}
