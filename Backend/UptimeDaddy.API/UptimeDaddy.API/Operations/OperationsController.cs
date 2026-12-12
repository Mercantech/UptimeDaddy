using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Services;

namespace UptimeDaddy.API.Operations;

public record IncidentAction(string Action, int Version, string? Message = null, long? TargetId = null,
    int? Severity = null, string? Prevention = null);
public record SettingsUpdate(DutyPlan Plan, int Version, string? Webhook = null, bool ClearWebhook = false);
public record WindowInput(string Title, string Description, DateTimeOffset StartsAt, DateTimeOffset EndsAt, long[] MonitorIds, string TimeZone);
public record PushInput(string Endpoint, string P256dh, string Auth, bool Remove = false);
public record Trial(string Channel);

[ApiController, Authorize, Route("api/operations")]
public sealed partial class OperationsController(AppDbContext db, OperationsDelivery delivery) : ControllerBase
{
    private long Area => User.WorkspaceId();
    private long Actor => User.ActorId();
    private bool Operator => User.FindFirst("role")?.Value is "owner" or "admin" or "operator";

    private async Task<IActionResult> Save(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return NoContent(); }
        catch (DbUpdateConcurrencyException) { return Conflict("Sagen eller planen er ændret af en kollega. Gennemgå den seneste status."); }
    }

    private async Task<Dictionary<long,string>> People(long[] areas, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => db.Memberships.Any(m => m.ActorId == u.Id &&
            areas.Contains(m.WorkspaceId) && m.Role != "viewer"))
            .ToDictionaryAsync(u => u.Id, u => u.Fullname, ct);

    private static object DeliveryView(AlertDelivery d, IReadOnlyDictionary<long,string> names)
    {
        string? who = null;
        string[] channels = [d.Channel];
        if (d.Channel == "step")
        {
            var step = JsonSerializer.Deserialize<AlertStep>(d.Recipient, DutyPlan.Json)!;
            who = step.Target switch {
                "team" => "Hele teamet", "fixed" => names.GetValueOrDefault(step.ActorId ?? 0, "Medlem"),
                "secondary" => "Anden vagt", _ => "Vagthavende"
            };
            channels = step.Channels;
        }
        else if (d.Channel is "email" or "push" && long.TryParse(d.Recipient.Split('/')[0], out var user))
            who = names.GetValueOrDefault(user, "Tidligere medlem");
        return new { d.Id, d.Kind, d.Channel, channels, who, d.State, d.Failure, d.Deadline, d.DueAt, d.Attempts, d.SentAt };
    }

    [HttpGet("overview")]
    public async Task<IActionResult> Overview(CancellationToken ct)
    {
        var areas = await (from m in db.Memberships.AsNoTracking() join w in db.Workspaces on m.WorkspaceId equals w.Id
            where m.ActorId == Actor && w.ClosedAt == null select new { w.Id, w.Name, m.Role }).ToDictionaryAsync(x => x.Id, ct);
        var ids = areas.Keys.ToArray();
        var people = await People(ids, ct);
        var now = DateTime.UtcNow;
        var policies = await db.OperationsSettings.AsNoTracking().Where(s => ids.Contains(s.WorkspaceId))
            .ToDictionaryAsync(s => s.WorkspaceId, ct);
        var duty = DutyPlan.Read(policies.GetValueOrDefault(Area)).At(now);
        var work = await db.Incidents.AsNoTracking().Include(i => i.Impacts)
            .Include(i => i.Deliveries.Where(d => d.State == "pending" && d.Channel == "step"))
            .AsSplitQuery().Where(i => ids.Contains(i.WorkspaceId) && i.ClosedAt == null)
            .OrderBy(i => i.Severity).ThenBy(i => i.StartedAt).ToListAsync(ct);
        var members = await db.Memberships.AsNoTracking().Where(m => ids.Contains(m.WorkspaceId) && m.Role != "viewer")
            .OrderBy(m => m.Role == "owner" ? 0 : m.Role == "admin" ? 1 : 2).ThenBy(m => m.ActorId).ToListAsync(ct);
        var rows = work.Select(i =>
        {
            var area = areas[i.WorkspaceId];
            var plan = DutyPlan.Read(policies.GetValueOrDefault(area.Id));
            var candidates = members.Where(m => m.WorkspaceId == area.Id).Select(m => m.ActorId).ToList();
            var requested = i.HandoverTo == Actor;
            var ready = i.RecoveredAt == null && i.OwnerId == null;
            var intended = plan.Rules(i.Severity).Any(s => i.AlertAt.AddMinutes(s.Minutes) <= now &&
                plan.Recipients(s, now, candidates).Contains(Actor));
            var mine = area.Role != "viewer" && (requested || i.OwnerId == Actor || ready && intended);
            var next = i.Deliveries.OrderBy(x => x.Deadline).FirstOrDefault();
            var nextNames = next == null ? null : plan.Recipients(JsonSerializer.Deserialize<AlertStep>(next.Recipient, DutyPlan.Json)!,
                next.Deadline, candidates).Select(id => people.GetValueOrDefault(id)).ToArray();
            return new
            {
                i.Id, i.WorkspaceId, workspace = area.Name, i.Title, i.Version, i.StartedAt, i.RecoveredAt, i.Severity,
                i.OwnerId, owner = people.GetValueOrDefault(i.OwnerId ?? 0), i.HandoverTo, requested,
                handover = people.GetValueOrDefault(i.HandoverTo ?? 0), ready, mine, canEdit = area.Role != "viewer",
                impactCount = i.Impacts.Count, affected = i.Impacts.Where(x => x.RecoveredAt == null).Select(x => x.Label),
                nextAt = next?.Deadline, nextNames
            };
        }).ToArray();
        var team = rows.Where(x => x.WorkspaceId == Area).ToArray();
        var inbox = rows.Where(x => x.mine).ToArray();
        var admins = areas.Values.Where(w => w.Role is "admin" or "owner").Select(w => w.Id).ToArray();
        var transfers = await db.Handovers.AsNoTracking()
            .Where(x => admins.Contains(x.TargetId) && x.Status == "pending")
            .Select(x => new { x.Id, x.TargetId, x.RequestedAt, count = x.MonitorIds.Length }).ToListAsync(ct);
        return Ok(new { alerts = team.Where(i => i.RecoveredAt == null), cases = team, inbox, transfers,
            inboxCount = inbox.Count(i => i.requested || i.ready) + transfers.Count,
            handovers = inbox.Where(i => i.requested),
            onCall = members.Any(m => m.ActorId == duty.Primary && m.WorkspaceId == Area)
                ? people.GetValueOrDefault(duty.Primary ?? 0) : null, updatedAt = now });
    }

    [HttpGet("cases")]
    public async Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] string? status = null,
        [FromQuery] string? q = null, CancellationToken ct = default)
    {
        var query = db.Incidents.AsNoTracking().Where(i => i.WorkspaceId == Area);
        if (status == "closed") query = query.Where(i => i.ClosedAt != null);
        if (status == "open") query = query.Where(i => i.ClosedAt == null);
        if (status == "active") query = query.Where(i => i.RecoveredAt == null);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            query = query.Where(i => i.Title.ToLower().Contains(term) || i.Impacts.Any(p => p.Label.ToLower().Contains(term)));
        }
        var count = await query.CountAsync(ct);
        var items = await query.OrderByDescending(i => i.StartedAt).ThenByDescending(i => i.Id)
            .Skip((Math.Clamp(page, 1, 100000) - 1) * 25).Take(25)
            .Select(i => new { i.Id, i.Title, i.StartedAt, i.RecoveredAt, i.ClosedAt, i.Severity, i.OwnerId,
                count = i.Impacts.Count, affected = i.Impacts.Count(x => x.RecoveredAt == null) }).ToListAsync(ct);
        return Ok(new { count, items, people = await People([Area], ct) });
    }

    [HttpGet("cases/{id:long}")]
    public async Task<IActionResult> Case(long id, CancellationToken ct)
    {
        var issue = await AlertQueue.Complete(db).AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.WorkspaceId == Area, ct);
        if (issue == null) return NotFound("Sagen findes ikke i dette arbejdsområde.");
        var people = await People([Area], ct);
        return Ok(new { issue, people, deliveries = issue.Deliveries.Where(d => d.State != "expanded")
            .OrderByDescending(d => d.Deadline).Select(d => DeliveryView(d, people)) });
    }

    [HttpPost("cases/{id:long}")]
    public async Task<IActionResult> Update(long id, IncidentAction input, CancellationToken ct)
    {
        if (!Operator) return Forbid();
        var issue = await AlertQueue.Complete(db).SingleOrDefaultAsync(i => i.Id == id && i.WorkspaceId == Area, ct);
        if (issue == null) return NotFound();
        if (input.Version != issue.Version) return Conflict("Sagen er opdateret. Kontrollér seneste status og prøv igen.");
        if (issue.ClosedAt != null && input.Action is not ("analysis" or "comment")) return Conflict("Sagen er allerede afsluttet.");
        var active = issue.RecoveredAt == null;
        var text = input.Message?.Trim() ?? "";
        if (text.Length > 6000 || input.Prevention?.Length > 6000) return BadRequest("Skriv højst 6.000 tegn.");
        var plan = DutyPlan.Read(await db.OperationsSettings.FindAsync([Area], ct));
        var now = DateTime.UtcNow;
        switch (input.Action)
        {
            case "claim" when active && issue.OwnerId == null:
            case "accept" when active && issue.HandoverTo == Actor:
                issue.OwnerId = Actor;
                issue.HandoverTo = null;
                issue.CancelPending(true);
                issue.Record(input.Action == "claim" ? "Tog ansvar for sagen" : "Overtog ansvaret", Actor);
                break;
            case "handover" when active && issue.OwnerId == Actor && input.TargetId != Actor:
                if (!await db.Memberships.AnyAsync(m => m.WorkspaceId == Area && m.ActorId == input.TargetId && m.Role != "viewer", ct))
                    return BadRequest("Modtageren skal være en aktiv driftsmedarbejder.");
                issue.CancelPending(true);
                issue.HandoverTo = input.TargetId;
                issue.Record("Bad en kollega om at overtage. Afventer accept.", Actor);
                issue.Deliveries.Add(Maintenance.Handover(issue, input.TargetId!.Value, now));
                break;
            case "decline" when issue.HandoverTo == Actor || issue.OwnerId == Actor:
                issue.HandoverTo = null;
                issue.CancelPending(true);
                issue.Record("Anmodningen om overdragelse er annulleret", Actor);
                break;
            case "comment" when text.Length > 0:
                issue.Record(text, Actor);
                break;
            case "publish" when text.Length > 0:
                if (User.FindFirst("canPublish")?.Value != "true") return Forbid();
                issue.Record(text, Actor, true);
                issue.Deliveries.Add(AlertQueue.Subscribers(Area, issue.Impacts.Select(x => x.MonitorId),
                    "Opdatering fra driftsteamet", text, $"update-{id}-{issue.Version}"));
                break;
            case "analysis":
                issue.Cause = text;
                issue.Prevention = input.Prevention?.Trim() ?? "";
                issue.Record("Opdaterede årsag og forebyggelse", Actor);
                break;
            case "close" when !active:
                issue.ClosedAt = now;
                issue.Record("Afsluttede sagen", Actor);
                break;
            case "severity" when input.Severity is >= 1 and <= 3:
                var sent = issue.Deliveries.Any(d => d.Kind == "alarm" && d.State is "sent" or "waiting" or "sending");
                issue.Severity = input.Severity.Value;
                issue.CancelPending();
                AlertQueue.Enqueue(issue, plan, now);
                if (!sent && active && issue.OwnerId == null && issue.AlertAt < now)
                    foreach (var first in plan.Rules(issue.Severity).Where(rule => rule.Minutes == 0))
                        issue.Deliveries.Add(AlertQueue.Step(Area, now, first, "alarm"));
                issue.Record("Ændrede alvorlighed til P" + issue.Severity, Actor);
                break;
            case "split" when active:
                var parts = issue.Impacts.Where(x => x.PathId == input.TargetId).ToList();
                if (parts.Count == 0 || parts.Count == issue.Impacts.Count) return BadRequest("Vælg en sti, der kan skilles ud.");
                var split = OperationsTransfer.Split(db, issue, parts, false);
                AlertQueue.Enqueue(split, plan);
                break;
            case "merge" when active && input.TargetId != id:
                var source = await AlertQueue.Complete(db).SingleOrDefaultAsync(i => i.WorkspaceId == Area &&
                    i.Id == input.TargetId && i.RecoveredAt == null, ct);
                if (source == null) return Conflict("Vælg en anden aktiv sag.");
                if (issue.OwnerId.HasValue && source.OwnerId.HasValue && issue.OwnerId != source.OwnerId)
                    return Conflict("Overdrag sagerne til samme ansvarlige først.");
                issue.OwnerId ??= source.OwnerId;
                issue.Published |= source.Published;
                if (source.StartedAt < issue.StartedAt) issue.StartedAt = source.StartedAt;
                foreach (var part in source.Impacts.ToArray()) { source.Impacts.Remove(part); issue.Impacts.Add(part); }
                foreach (var log in source.Entries.ToArray()) { source.Entries.Remove(log); issue.Entries.Add(log); }
                if (source.Cause != "" || source.Prevention != "") issue.Record(source.Cause + "\n" + source.Prevention);
                source.CancelPending(true);
                source.ClosedAt = source.RecoveredAt = now;
                source.Record($"Samlet med sag #{issue.Id}", Actor);
                if (issue.OwnerId.HasValue) issue.CancelPending();
                issue.Record($"Samlet med sag #{source.Id}", Actor);
                break;
            default:
                return Conflict("Handlingen er ikke længere mulig.");
        }
        return await Save(ct);
    }

    [HttpGet("maintenance")]
    public async Task<IActionResult> Windows(CancellationToken ct) => Ok(new
    {
        windows = await db.MaintenanceWindows.AsNoTracking().Where(w => w.WorkspaceId == Area)
            .OrderByDescending(w => w.StartsAt).Take(250).ToListAsync(ct),
        monitors = await db.Monitors.AsNoTracking().Where(m => m.UserId == Area)
            .Select(m => new { m.Id, name = m.BaseUrl }).ToListAsync(ct)
    });

    [HttpPost("maintenance")]
    public async Task<IActionResult> Schedule(WindowInput input, CancellationToken ct)
    {
        if (!User.Manager()) return Forbid();
        var ids = input.MonitorIds.Distinct().ToArray();
        var start = input.StartsAt.UtcDateTime;
        var end = input.EndsAt.UtcDateTime;
        if (start >= end || start < DateTime.UtcNow.AddMinutes(-1) || end <= DateTime.UtcNow ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(input.TimeZone, out _) ||
            string.IsNullOrWhiteSpace(input.Title) || input.Title.Length > 160 || input.Description.Length > 2500 ||
            ids.Length is < 1 or > 200 ||
            await db.Monitors.CountAsync(m => m.UserId == Area && ids.Contains(m.Id), ct) != ids.Length)
            return BadRequest("Vælg tjenester i området og et gyldigt fremtidigt tidsrum med en kort titel.");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await AlertQueue.LockWorkspace(db, Area, ct);
        if (await db.MaintenanceWindows.AnyAsync(w => w.WorkspaceId == Area && ids.Contains(w.MonitorId!.Value) &&
            w.CancelledAt == null && w.StartsAt < end && w.EndsAt > start, ct))
            return Conflict("En valgt tjeneste har allerede vedligeholdelse i tidsrummet.");
        foreach (var id in ids)
            db.MaintenanceWindows.Add(new MaintenanceWindow
            {
                WorkspaceId = Area, MonitorId = id, Title = input.Title.Trim(), Description = input.Description.Trim(),
                TimeZone = input.TimeZone, StartsAt = start, EndsAt = end
            });
        db.AlertDeliveries.Add(AlertQueue.Subscribers(Area, ids, "Planlagt vedligeholdelse",
            $"{input.Title.Trim()} · {TimeZoneInfo.ConvertTimeFromUtc(start, TimeZoneInfo.FindSystemTimeZoneById(input.TimeZone)):dd.MM.yyyy HH:mm} – " +
            $"{TimeZoneInfo.ConvertTimeFromUtc(end, TimeZoneInfo.FindSystemTimeZoneById(input.TimeZone)):dd.MM.yyyy HH:mm} ({input.TimeZone})\n{input.Description.Trim()}",
            "maintenance-" + Guid.NewGuid().ToString("N")));
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return NoContent();
    }

    [HttpDelete("maintenance/{id:long}")]
    public async Task<IActionResult> Cancel(long id, CancellationToken ct)
    {
        if (!User.Manager()) return Forbid();
        var item = await db.MaintenanceWindows.SingleOrDefaultAsync(w => w.Id == id && w.WorkspaceId == Area, ct);
        if (item == null) return NotFound();
        if (item.EndsAt <= DateTime.UtcNow || item.CancelledAt != null) return Conflict("Vinduet er allerede afsluttet.");
        item.CancelledAt = DateTime.UtcNow;
        item.Version++;
        if (item.StartsAt > item.CancelledAt) item.EvaluatedAt = item.CancelledAt;
        db.AlertDeliveries.Add(AlertQueue.Subscribers(Area, [item.MonitorId!.Value], "Vedligeholdelse aflyst",
            item.Title, $"cancel-{item.Id}"));
        return await Save(ct);
    }
}
