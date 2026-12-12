using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using UptimeDaddy.API.Services;

namespace UptimeDaddy.API.Operations;

public sealed partial class OperationsController
{
    [HttpGet("duty")]
    public async Task<IActionResult> Duty([FromQuery] DateTimeOffset? at, [FromQuery] int? severity, CancellationToken ct)
    {
        var settings = await db.OperationsSettings.FindAsync([Area], ct);
        var plan = DutyPlan.Read(settings);
        var people = await People([Area], ct);
        var upcoming = at?.UtcDateTime ?? DateTime.UtcNow;
        var active = await AlertQueue.Members(db, Area, ct);
        var (primary, secondary) = plan.At(upcoming);
        var tests = await db.AlertDeliveries.AsNoTracking().Where(d => d.WorkspaceId == Area && d.Kind == "test" &&
            d.State != "expanded" && d.Channel != "step").OrderByDescending(d => d.Id).Take(12).ToListAsync(ct);
        var results = plan.Rules(severity ?? plan.Severity).Select(r =>
        {
            var when = upcoming.AddMinutes(r.Minutes);
            return new { when, r.Channels, recipients = plan.Recipients(r, when, active) };
        });
        var week = Enumerable.Range(0, 7).Select(day =>
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(plan.TimeZone);
            var local = TimeZoneInfo.ConvertTimeFromUtc(upcoming, zone).Date.AddDays(day).Add(plan.Start.ToTimeSpan());
            var skipped = zone.IsInvalidTime(local);
            while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
            var instant = TimeZoneInfo.ConvertTimeToUtc(local, zone);
            var member = plan.At(instant).Primary;
            return new { instant, member = active.Contains(member ?? 0) ? member : null, skipped };
        }).ToArray();
        return Ok(new
        {
            plan, people, settingsVersion = settings?.Version ?? 0, results, week,
            primary = active.Contains(primary ?? 0) ? primary : null, secondary = active.Contains(secondary ?? 0) ? secondary : null,
            webhookEnabled = !string.IsNullOrEmpty(settings?.ProtectedWebhook),
            publicKey = delivery.PublicKey, tests = tests.Select(d => DeliveryView(d, people)),
            devices = await db.PushDevices.CountAsync(p => p.ActorId == Actor, ct),
            monitors = await db.Monitors.AsNoTracking().Where(m => m.UserId == Area)
                .Select(m => new { m.Id, name = m.BaseUrl }).ToListAsync(ct)
        });
    }

    [HttpPut("duty")]
    public async Task<IActionResult> ChangeDuty(SettingsUpdate input, CancellationToken ct)
    {
        if (!User.Manager()) return Forbid();
        var members = await AlertQueue.Members(db, Area, ct);
        var monitors = await db.Monitors.Where(m => m.UserId == Area).Select(m => m.Id).ToListAsync(ct);
        var error = input.Plan.Validate(members.ToHashSet(), monitors.ToHashSet());
        if (error != null) return BadRequest(error);
        var entity = await db.OperationsSettings.FindAsync([Area], ct);
        if (input.Version != (entity?.Version ?? 0)) return Conflict("Vagtplanen er ændret. Hent den seneste version.");
        if (entity == null)
        {
            entity = new OperationsSettings { WorkspaceId = Area };
            db.OperationsSettings.Add(entity);
        }
        if (input.ClearWebhook) entity.ProtectedWebhook = null;
        if (!string.IsNullOrWhiteSpace(input.Webhook))
        {
            if (input.Webhook.Length > 2048 || !OperationsDelivery.ValidHttps(input.Webhook))
                return BadRequest("Brug en offentlig HTTPS-adresse på standardporten til din webhook.");
            entity.ProtectedWebhook = delivery.Protector.Protect(input.Webhook);
        }
        entity.Policy = JsonSerializer.Serialize(input.Plan, DutyPlan.Json);
        entity.Version++;
        return await Save(ct);
    }

    [HttpPost("device")]
    public async Task<IActionResult> RegisterDevice(PushInput input, CancellationToken ct)
    {
        if (!OperationsDelivery.ValidPushEndpoint(input.Endpoint) || input.Endpoint.Length > 4096 ||
            input.P256dh.Length > 256 || input.Auth.Length > 128) return BadRequest("Ugyldig enhed.");
        var fingerprint = WorkspaceAccess.Digest(input.Endpoint);
        var device = await db.PushDevices.SingleOrDefaultAsync(d => d.Fingerprint == fingerprint, ct);
        if (device != null && device.ActorId != Actor) return Conflict("Enheden er knyttet til en anden profil.");
        if (input.Remove)
        {
            if (device != null) db.PushDevices.Remove(device);
        }
        else
        {
            if (delivery.PublicKey == null || string.IsNullOrWhiteSpace(input.P256dh) || string.IsNullOrWhiteSpace(input.Auth))
                return BadRequest("Web Push er ikke konfigureret.");
            if (device == null)
            {
                device = new PushDevice { ActorId = Actor, Fingerprint = fingerprint };
                db.PushDevices.Add(device);
            }
            device.ProtectedSubscription = delivery.Protector.Protect(JsonSerializer.Serialize(
                new DeviceSubscription(input.Endpoint, input.P256dh, input.Auth)));
        }
        return await Save(ct);
    }

    [HttpPost("trial")]
    public async Task<IActionResult> TryChannel(Trial input, CancellationToken ct)
    {
        if (input.Channel is not ("email" or "discord" or "webhook" or "push")) return BadRequest();
        if (!User.Manager() && input.Channel is not ("push" or "email")) return Forbid();
        if (input.Channel == "push" && !await db.PushDevices.AnyAsync(d => d.ActorId == Actor, ct))
            return BadRequest("Tilmeld en enhed først.");
        if (input.Channel == "discord" && !await db.DiscordIntegrations.AnyAsync(d => d.UserId == Area && d.Enabled, ct))
            return BadRequest("Slå Discord til under Indstillinger først.");
        if (input.Channel == "webhook" && !await db.OperationsSettings.AnyAsync(d => d.WorkspaceId == Area && d.ProtectedWebhook != null, ct))
            return BadRequest("Gem først en webhook.");
        var now = DateTime.UtcNow;
        var step = AlertQueue.Step(Area, now, new AlertStep(0, "fixed", [input.Channel], ActorId: Actor),
            "test", "Prøvebesked fra UptimeDaddy");
        db.AlertDeliveries.Add(step);
        return await Save(ct);
    }
}
