using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Models;
using UptimeDaddy.API.Operations;

namespace UptimeDaddy.API.Services;

// Keep path history independent of the team's groups, discussion and closure time.
public sealed class MonitorStatusAlertService
{
    public async Task ProcessNewMeasurementsAsync(AppDbContext db, IReadOnlyList<Measurement> measurements,
        CancellationToken cancellationToken = default)
    {
        if (measurements.Count == 0) return;
        var ids = measurements.Select(m => m.MonitorPathId).Distinct().ToArray();
        var paths = await db.MonitorPaths.Include(p => p.Monitor).Include(p => p.MonitorIncidentState)
            .Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);
        // Existing installations can have a current path outage but no workspace incident yet.
        // A fresh failed check confirms the outage before we notify the current team.
        var oldDown = paths.Values.Where(p => p.MonitorIncidentState?.LastIsUp == false).Select(p => p.Id).ToArray();
        var withoutIncident = oldDown.ToHashSet();
        if (oldDown.Length != 0)
            withoutIncident.ExceptWith(await db.IncidentImpacts.Where(x => oldDown.Contains(x.PathId) && x.RecoveredAt == null)
                .Select(x => x.PathId).ToListAsync(cancellationToken));
        var changed = new List<(MonitorPath Path, Measurement Sample, bool Up, DateTime Start)>();
        foreach (var m in measurements.OrderBy(m => m.CreatedAt))
        {
            if (!paths.TryGetValue(m.MonitorPathId, out var path)) continue;
            var up = MonitorStatusEvaluator.IsMeasurementUp(m);
            var state = path.MonitorIncidentState;
            if (state != null && state.LastTransitionAt > m.CreatedAt) continue;
            var transitioned = state == null || !state.Initialized ? !up : state.LastIsUp != up;
            if (state == null)
            {
                state = new MonitorIncidentState { MonitorPathId = path.Id, LastTransitionAt = m.CreatedAt, Initialized = true };
                path.MonitorIncidentState = state;
                db.MonitorIncidentStates.Add(state);
            }
            if (!state.Initialized)
            {
                state.Initialized = true;
                state.LastTransitionAt = m.CreatedAt;
            }
            state.LastStatusCode = m.StatusCode;
            state.LastIsUp = up;
            if (!transitioned)
            {
                if (!up && withoutIncident.Remove(path.Id))
                    changed.Add((path,m,false,state.LastTransitionAt));
                continue;
            }
            withoutIncident.Remove(path.Id);
            db.MonitorIncidentEvents.Add(new MonitorIncidentEvent
            {
                MonitorPathId = path.Id, OccurredAt = m.CreatedAt, IsUp = up, StatusCode = m.StatusCode,
                TotalTimeMs = m.TotalTimeMs, DowntimeDurationMs = up ? (m.CreatedAt - state.LastTransitionAt).TotalMilliseconds : null
            });
            state.LastTransitionAt = m.CreatedAt;
            changed.Add((path,m,up,state.LastTransitionAt));
        }

        await using var tx = changed.Count > 0 && db.Database.IsNpgsql() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        foreach (var group in changed.GroupBy(x => x.Path.Monitor.UserId).OrderBy(g => g.Key))
        {
            var ws = group.Key;
            await AlertQueue.LockWorkspace(db, ws, cancellationToken);
            var policy = DutyPlan.Read(await db.OperationsSettings.FindAsync([ws], cancellationToken));
            var active = await AlertQueue.Complete(db).Where(i => i.WorkspaceId == ws && i.RecoveredAt == null)
                .ToListAsync(cancellationToken);
            var windows = await db.MaintenanceWindows.Where(w => w.WorkspaceId == ws && w.RestoredAt == null)
                .ToListAsync(cancellationToken);
            foreach (var row in group.OrderBy(x => x.Start).ThenBy(x => x.Up))
            {
                var path = row.Path;
                var at = row.Start;
                if (!row.Up)
                {
                    if (windows.Any(w => Maintenance.Covers(w, path.MonitorId, at))) continue;
                    var issue = Open(db, active, policy, path, at, row.Sample.CreatedAt);
                    if (!string.IsNullOrEmpty(row.Sample.ErrorReason))
                        issue.Record(row.Sample.ErrorReason, at: at, pathId: path.Id);
                }
                else
                {
                    var issue = active.FirstOrDefault(i => i.Impacts.Any(x => x.PathId == path.Id && x.RecoveredAt == null));
                    if (issue != null)
                    {
                        Restore(issue, path.Id, at, policy);
                        if (issue.RecoveredAt != null)
                        {
                            if (issue.Published)
                            {
                                const string text = "Alle berørte tjenester er i drift igen.";
                                issue.Record(text, publish:true, at:at);
                                // Overrunning windows send their own recovery update once per affected service.
                                var affected = issue.Impacts.Select(i => i.MonitorId).Distinct()
                                    .Where(id => !windows.Any(w => w.MonitorId == id && w.OverrunAt != null)).ToArray();
                                if (affected.Length != 0)
                                    issue.Deliveries.Add(AlertQueue.Subscribers(ws, affected, "Driften er genoprettet",
                                        text, $"recovery-{issue.Id}-{issue.Version}"));
                            }
                            active.Remove(issue);
                        }
                    }
                }
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        if (tx != null) await tx.CommitAsync(cancellationToken);
    }

    internal static Incident Open(AppDbContext db, List<Incident> active, DutyPlan plan, MonitorPath path,
        DateTime started, DateTime alertAt)
    {
        var existing = active.FirstOrDefault(i => i.Impacts.Any(x => x.PathId == path.Id && x.RecoveredAt == null));
        if (existing != null) return existing;
        var related = plan.Related(path.MonitorId);
        var incident = active.FirstOrDefault(i => i.Impacts.Any(p => p.RecoveredAt == null && related.Contains(p.MonitorId)));
        var label = path.DisplayLabel ?? MonitorUrlParser.DisplayUrl(path.Monitor.BaseUrl, path.Path);
        var reason = "Fejl registreret";
        if (incident == null)
        {
            incident = new Incident
            {
                WorkspaceId = path.Monitor.UserId, Severity = plan.Severity,
                Title = path.Monitor.BaseUrl, StartedAt = started, AlertAt = alertAt,
                LastDutyId = plan.At(alertAt).Primary
            };
            AlertQueue.Enqueue(incident, plan);
            db.Incidents.Add(incident);
            active.Add(incident);
        }
        else
        {
            reason = incident.Impacts.Any(x => x.MonitorId == path.MonitorId)
                ? "Samtidig fejl på samme monitor" : "Samtidig fejl på en tilknyttet tjeneste";
            if (incident.StartedAt > started) incident.StartedAt = started;
        }
        incident.Impacts.Add(new IncidentImpact
            { MonitorId = path.MonitorId, PathId = path.Id, Label = label, StartedAt = started });
        incident.Record($"{reason} · {label}", at: started, pathId: path.Id);
        return incident;
    }

    internal static void Restore(Incident issue, long pathId, DateTime at, DutyPlan plan)
    {
        var part = issue.Impacts.Single(x => x.PathId == pathId && x.RecoveredAt == null);
        part.RecoveredAt = at;
        var remains = issue.Impacts.Count(x => x.RecoveredAt == null);
        issue.Record($"{part.Label} er i drift igen" + (remains > 0 ? $" · {remains} tjek fejler fortsat" : ""), at: at, pathId: pathId);
        if (remains > 0) return;
        issue.RecoveredAt = issue.Impacts.Max(x => x.RecoveredAt);
        issue.HandoverTo = null;
        issue.CancelPending(true);
        var rule = plan.Rules(issue.Severity).First();
        issue.Deliveries.Add(AlertQueue.Step(issue.WorkspaceId, at, rule, "restored", "Driften er genoprettet"));
        if (!issue.Published && issue.OwnerId == null)
        {
            issue.ClosedAt = issue.RecoveredAt;
            issue.Record("Sagen blev afsluttet automatisk", at: at);
        }
    }
}
