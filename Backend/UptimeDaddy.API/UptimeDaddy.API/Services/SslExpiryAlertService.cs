using UptimeDaddy.API.DTOs;
using UptimeDaddy.API.Operations;
using UptimeDaddy.API.Data;
using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Models;

namespace UptimeDaddy.API.Services;

// A valid certificate nearing expiry is a warning, not a downtime event.
// The dashboard can derive this without mutating incident state or publishing "down".
public sealed class SslExpiryAlertService
{
    public static async Task QueueAsync(AppDbContext db, MonitorPath path, DateTime now, CancellationToken ct)
    {
        var monitor=path.Monitor;
        if(monitor.SslExpiresAt is not DateTime expiry || expiry<=now ||
           expiry>now.AddDays(CheckOptions.Read(path).WarnDays)) return;
        var workspace=monitor.UserId;
        var key=$"tls-{workspace}-{monitor.Id}-{expiry:yyyyMMdd}";
        await AlertQueue.LockWorkspace(db,workspace,ct);
        if(await db.AlertDeliveries.AnyAsync(j=>j.DeliveryKey==key,ct) ||
           await db.MaintenanceWindows.AnyAsync(w=>w.WorkspaceId==workspace && w.CancelledAt==null &&
               (w.MonitorId==null || w.MonitorId==monitor.Id) && w.StartsAt<=now && w.EndsAt>now,ct)) return;
        var plan=DutyPlan.Read(await db.OperationsSettings.FindAsync([workspace],ct));
        var rule=plan.Steps.Length>0 ? plan.Rules(3).First() : new AlertStep(0,"duty",["discord"]);
        if(plan.Steps.Length==0 && !await db.DiscordIntegrations.AnyAsync(i=>i.UserId==workspace && i.Enabled,ct)) return;
        var warning=AlertQueue.Step(workspace,now,rule,"certificate",
            $"Certifikatet for {monitor.BaseUrl} udløber {expiry:dd.MM.yyyy} kl. {expiry:HH:mm} UTC.");
        warning.DeliveryKey=key;
        db.AlertDeliveries.Add(warning);
    }

    public static bool Warn(SiteMonitor monitor, DateTime now)
    {
        if (monitor.SslExpiresAt is not DateTime expiry || expiry <= now) return false;
        int days = monitor.Paths.Where(p => p.CheckType is "http" or "api" or "tls")
            .Select(p => CheckOptions.Read(p).WarnDays).DefaultIfEmpty(14).Max();
        return expiry <= now.AddDays(days);
    }
}
