using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;

namespace UptimeDaddy.API.Operations;

public static class OperationsTransfer
{
    // Called inside the same transaction as the change of monitor ownership.
    public static async Task MoveAsync(AppDbContext db, long sourceWorkspaceId, long targetWorkspaceId,
        long[] monitorIds, CancellationToken ct = default)
    {
        await AlertQueue.LockWorkspace(db, Math.Min(sourceWorkspaceId, targetWorkspaceId), ct);
        await AlertQueue.LockWorkspace(db, Math.Max(sourceWorkspaceId, targetWorkspaceId), ct);
        var incidents = await AlertQueue.Complete(db).Where(i => i.WorkspaceId == sourceWorkspaceId &&
            i.Impacts.Any(x => monitorIds.Contains(x.MonitorId))).ToListAsync(ct);
        var plan = DutyPlan.Read(await db.OperationsSettings.FindAsync([targetWorkspaceId], ct));
        var members = await AlertQueue.Members(db, targetWorkspaceId, ct);
        var now = DateTime.UtcNow;
        foreach (var old in incidents)
        {
            var moving = old.Impacts.Where(p => monitorIds.Contains(p.MonitorId)).ToList();
            var entire = moving.Count == old.Impacts.Count;
            var deadlines = old.Deliveries.Where(x => x.Kind == "alarm" && x.State == "pending")
                .Select(x => x.Deadline).Distinct().Order().ToArray();
            var shifted = entire ? old : Split(db, old, moving, true);
            if (entire)
            {
                foreach (var d in old.Deliveries)
                {
                    if (d.State is "pending" or "waiting" or "sending") d.State = "cancelled";
                    // Keep the original team's delivery audit private.
                    d.IncidentId = null;
                    d.Version++;
                }
                old.Deliveries.Clear();
            }
            shifted.WorkspaceId = targetWorkspaceId;
            shifted.HandoverTo = null;
            shifted.LastDutyId = plan.At(now).Primary;
            if (!members.Contains(shifted.OwnerId ?? 0)) shifted.OwnerId = null;
            shifted.Record("Overdragelsen til det nye arbejdsområde er godkendt.");
            if (shifted.RecoveredAt != null) continue;
            var rules = plan.Rules(shifted.Severity);
            if (shifted.OwnerId == null)
            {
                foreach (var due in deadlines)
                {
                    var rule = rules.LastOrDefault(r => shifted.AlertAt.AddMinutes(r.Minutes) <= due) ?? rules.First();
                    shifted.Deliveries.Add(AlertQueue.Step(targetWorkspaceId, due, rule, "alarm"));
                }
                if (deadlines.Length == 0) AlertQueue.Enqueue(shifted, plan, now);
            }
            if (!deadlines.Any(t => t <= now))
                shifted.Deliveries.Add(AlertQueue.Step(targetWorkspaceId, now, rules.First(), "moved",
                    "Aktivt nedbrud overdraget til dit arbejdsområde"));
        }

        var windows = await db.MaintenanceWindows.Where(w => w.WorkspaceId == sourceWorkspaceId &&
            w.MonitorId.HasValue && monitorIds.Contains(w.MonitorId.Value)).ToListAsync(ct);
        foreach (var item in windows) { item.WorkspaceId = targetWorkspaceId; item.Version++; }
        var original = await db.OperationsSettings.FindAsync([sourceWorkspaceId], ct);
        if (original != null)
        {
            var settings = DutyPlan.Read(original);
            settings.Dependencies = settings.Dependencies.Where(d =>
                !monitorIds.Contains(d.MonitorId) && !monitorIds.Contains(d.DependsOn)).ToArray();
            original.Policy = System.Text.Json.JsonSerializer.Serialize(settings, DutyPlan.Json);
            original.Version++;
        }
    }

    public static Incident Split(AppDbContext db, Incident old, List<IncidentImpact> moving, bool crossWorkspace)
    {
        var newCase = new Incident
        {
            WorkspaceId = old.WorkspaceId, StartedAt = moving.Min(x => x.StartedAt), AlertAt = old.AlertAt,
            Title = moving[0].Label, Severity = old.Severity, LastDutyId = old.LastDutyId
        };
        var paths = moving.Select(i => i.PathId).ToHashSet();
        foreach (var item in moving)
        {
            old.Impacts.Remove(item);
            newCase.Impacts.Add(item);
        }
        foreach (var entry in old.Entries.Where(x => paths.Contains(x.PathId ?? 0)).ToList())
        {
            old.Entries.Remove(entry);
            newCase.Entries.Add(entry);
        }
        foreach (var entry in old.Entries.Where(x => x.PathId == null && (x.IsPublic || !crossWorkspace)))
            newCase.Record(entry.Message, entry.ActorId, entry.IsPublic, entry.CreatedAt);
        if (crossWorkspace) old.Title = old.Impacts[0].Label;
        old.StartedAt = old.Impacts.Min(x => x.StartedAt);
        foreach (var part in new[] { old, newCase })
            if (part.Impacts.All(x => x.RecoveredAt != null))
            {
                part.RecoveredAt = part.Impacts.Max(x => x.RecoveredAt);
                part.CancelPending(true);
                if (part.OwnerId == null && !part.Published) part.ClosedAt ??= part.RecoveredAt;
            }
        old.Record("Berørte tjenester blev delt i to sager.");
        newCase.Record("Fejlforløbet blev flyttet til en selvstændig sag.");
        db.Incidents.Add(newCase);
        return newCase;
    }
}
