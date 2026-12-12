using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.DTOs;
using UptimeDaddy.API.Models;

namespace UptimeDaddy.API.Services;

public sealed class HeartbeatService(IServiceScopeFactory scopes, ILogger<HeartbeatService> logger) : BackgroundService
{
    internal static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    internal static DateTime? Deadline(MonitorPath path) =>
        path.HeartbeatDueAt?.AddSeconds(CheckOptions.Read(path).GraceSeconds);

    public static async Task<bool> ReceiveAsync(AppDbContext db, MonitorStatusAlertService alerts,
        string key, CancellationToken ct)
    {
        var hash = Hash(key);
        var id = await db.MonitorPaths.Where(p => p.HeartbeatHash == hash)
            .Select(p => p.Id).SingleOrDefaultAsync(ct);
        return id != 0 && await EvaluateAsync(db, alerts, id, hash, DateTime.UtcNow, ct);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var alerts = scope.ServiceProvider.GetRequiredService<MonitorStatusAlertService>();
                var now = DateTime.UtcNow;
                var ids = await db.MonitorPaths.Where(p => p.CheckType == "heartbeat" && p.HeartbeatDueAt <= now &&
                    (p.MonitorIncidentState == null || p.MonitorIncidentState.LastIsUp) &&
                    !db.Workspaces.Any(w => w.Id == p.Monitor.UserId && w.ClosedAt != null))
                    .Select(p => p.Id).ToListAsync(ct);
                foreach (var id in ids)
                {
                    await EvaluateAsync(db, alerts, id, null, now, ct);
                    db.ChangeTracker.Clear();
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError("Frister for heartbeat kunne ikke beregnes ({Failure}).", e.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    internal static async Task<bool> EvaluateAsync(AppDbContext db, MonitorStatusAlertService alerts,
        long id, string? incomingHash, DateTime now, CancellationToken ct)
    {
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM monitor_paths WHERE id = {id} FOR UPDATE", ct);
        var path = await db.MonitorPaths.Include(p => p.Monitor).Include(p => p.MonitorIncidentState)
            .SingleOrDefaultAsync(p => p.Id == id && p.CheckType == "heartbeat" &&
                !db.Workspaces.Any(w => w.Id == p.Monitor.UserId && w.ClosedAt != null), ct);
        if (path?.HeartbeatHash == null || (incomingHash != null && incomingHash != path.HeartbeatHash)) return false;

        // A report may arrive after the deadline while the scheduler was offline.
        // Persist both transitions at their actual times and under the same row lock.
        if (Deadline(path) is DateTime deadline && deadline <= now &&
            path.MonitorIncidentState?.LastIsUp != false)
            await Record(false, deadline);

        if (incomingHash != null && (path.LastHeartbeatAt == null || now > path.LastHeartbeatAt))
        {
            path.LastHeartbeatAt = now;
            path.HeartbeatDueAt = now.AddSeconds(path.Monitor.IntervalTime);
            await Record(true, now);
        }
        if (tx != null) await tx.CommitAsync(ct);
        return true;

        async Task Record(bool succeeded, DateTime at)
        {
            var sample = new Measurement
            {
                MonitorPathId = id, CreatedAt = at, SampleId = Guid.NewGuid(), Succeeded = succeeded,
                ConfigVersion = path.ConfigVersion, IntervalSeconds = 0, StatusCode = succeeded ? 200 : 0,
                Observation = succeeded ? "Signal modtaget" : "Signal udeblevet",
                ErrorReason = succeeded ? null : "Heartbeat er ikke modtaget inden fristen."
            };
            db.Measurements.Add(sample);
            await alerts.ProcessNewMeasurementsAsync(db, [sample], ct);
        }
    }
}
