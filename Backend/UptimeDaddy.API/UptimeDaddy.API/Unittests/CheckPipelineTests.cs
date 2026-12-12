using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using UptimeDaddy.API.Controllers;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.DTOs;
using UptimeDaddy.API.Models;
using UptimeDaddy.API.Operations;
using UptimeDaddy.API.Services;
using Xunit;

namespace UptimeDaddy.API.Unittests;

public class CheckPipelineTests
{
    private static AppDbContext Context()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        var conn = Environment.GetEnvironmentVariable("UPTIME_CHECKS_TEST_DB");
        if (string.IsNullOrWhiteSpace(conn))
            return new AppDbContext(options.UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        Assert.Equal("checksqa", new Npgsql.NpgsqlConnectionStringBuilder(conn).Database);
        var db = new AppDbContext(options.UseNpgsql(conn).Options);
        // The Go service normally owns accounts. Reproduce its columns for a clean QA database.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS accounts (id bigserial primary key, created_at timestamptz,
                updated_at timestamptz, deleted_at timestamptz, email text not null unique,
                password_hash text not null, "fullName" text not null)
            """);
        db.Database.Migrate();
        db.Database.BeginTransaction(); // All scenario rows roll back on disposal.
        foreach (var id in new long[] { 1, 2, 3, 7, 9 })
        {
            db.Users.Add(new User { Id = id, Fullname = "QA", Email = id + "@example.invalid" });
            db.Workspaces.Add(new Workspace { Id = id, Name = "Checks " + id });
        }
        db.SaveChanges();
        return db;
    }

    private static MonitorsController Controller(AppDbContext db, long workspace)
    {
        var controller = new MonitorsController(db, Mock.Of<IMqttPublishService>(), new MonitorDashboardService(db))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("userId", workspace.ToString()), new Claim("role", "owner")], "test"));
        return controller;
    }

    private static MonitorPath Probe(long workspace, string type = "http") => new()
    {
        Monitor = new SiteMonitor { UserId = workspace, BaseUrl = "test.example", IntervalTime = 60 },
        CheckType = type
    };

    [Fact]
    public void DurationsUseElapsedTimeAndMergeOverlappingMaintenance()
    {
        var midnight = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);
        var path = Probe(17);
        for (int i = 0; i < 1440; i++)
            path.Measurements.Add(new Measurement { CreatedAt = midnight.AddMinutes(i), Succeeded = i < 160 || i >= 190 });
        var a = new MaintenanceWindow { StartsAt = midnight.AddHours(2), EndsAt = midnight.AddHours(3) };
        var b = new MaintenanceWindow { StartsAt = midnight.AddMinutes(150), EndsAt = midnight.AddMinutes(170) };
        var stats = MonitorRollupService.Calculate([path], [a, b], midnight, midnight.AddDays(1));
        Assert.Equal(97.92, stats.UptimePercent);
        Assert.Equal(99.28, stats.AdjustedUptimePercent);
        Assert.Equal(1800, stats.DowntimeSeconds);
        Assert.Equal(3600, stats.MaintenanceSeconds);
        Assert.Equal(100, stats.CoveragePercent);
    }

    [Fact]
    public void UnknownTimeAndExcludedPeriodsNeverCountAsSuccess()
    {
        var now = DateTime.UtcNow;
        var path = Probe(1);
        path.Measurements.Add(new Measurement { CreatedAt = now.AddHours(-1), Succeeded = true });
        var all = new MaintenanceWindow { StartsAt = now.AddHours(-1), EndsAt = now };
        var result = MonitorRollupService.Calculate([path], [all], all.StartsAt, all.EndsAt);
        Assert.Null(result.IsUp);
        Assert.Null(result.AdjustedUptimePercent);
        Assert.Equal(3480, result.UnknownSeconds);
        Assert.Null(result.Segments.Last());
        Assert.Null(MonitorRollupService.Calculate([path, Probe(1)], [], all.StartsAt, all.EndsAt).UptimePercent);
    }

    [Fact]
    public async Task IsolatedWorkspaceCanCreateIndependentChecksButCannotEditOtherWorkspaces()
    {
        await using var db = Context();
        var own = Controller(db, 3);
        var other = Controller(db, 9);
        var created = await own.Create(new CreateMonitorDto
        {
            BaseUrl = "https://example.test/health", Paths =
            [
                new() { DisplayLabel = "HTTP" },
                new() { DisplayLabel = "Indhold", Keyword = "Log ind" },
                new() { DisplayLabel = "JSON", CheckType = "api", Options = new() { JsonField = "status", JsonExpected = "ok" } }
            ]
        });
        Assert.IsType<OkObjectResult>(created);
        var monitor = await db.Monitors.Include(m => m.Paths).SingleAsync();
        Assert.Equal(3, monitor.Paths.Count);
        Assert.All(monitor.Paths, p => Assert.Equal("/health", p.Path));
        Assert.IsType<NotFoundResult>(await other.GetById(monitor.Id));
        Assert.IsType<NotFoundObjectResult>(await other.UpdateInterval(monitor.Id, new() { IntervalTime = 12 }));
        Assert.IsType<NotFoundResult>(await other.Delete(monitor.Id));
        Assert.IsType<NotFoundResult>(await other.DeletePath(monitor.Paths.First().Id));
        Assert.Equal(60, monitor.IntervalTime);
        Assert.IsType<OkObjectResult>(await own.UpdateInterval(monitor.Id, new() { IntervalTime = 40 }));
        Assert.All(monitor.Paths, p => Assert.Equal(2, p.ConfigVersion));
    }

    [Fact]
    public async Task WorkerTasksRequireSeparateKeyAndNeverIncludeHeartbeat()
    {
        await using var db = Context();
        db.MonitorPaths.AddRange(Probe(1), Probe(2, "heartbeat"));
        await db.SaveChangesAsync();
        var controller = Controller(db, 1);
        var cfg = new ConfigurationManager();
        Assert.IsType<UnauthorizedResult>(await controller.Get(cfg, default));
        cfg["WORKER_KEY"] = new string('x', 32);
        Assert.IsType<UnauthorizedResult>(await controller.Get(cfg, default));
        controller.Request.Headers["X-Worker-Key"] = cfg["WORKER_KEY"];
        var result = Assert.IsType<OkObjectResult>(await controller.Get(cfg, default));
        var task = Assert.Single(Assert.IsAssignableFrom<IEnumerable<CheckTask>>(result.Value));
        Assert.Equal("http", task.CheckType);
        Assert.Equal(2, task.Version);
    }

    [Fact]
    public async Task LateMqttSamplesDoNotReopenIncidentsOrAffectOtherCertificates()
    {
        await using var db = Context();
        var a = Probe(1);
        var b = Probe(2);
        db.MonitorPaths.AddRange(a, b);
        await db.SaveChangesAsync();
        var service = new MonitorStatusAlertService();
        var now = DateTime.UtcNow.AddSeconds(-1);
        db.DiscordIntegrations.Add(new DiscordIntegration {UserId=a.Monitor.UserId, DefaultChannelId="12345678", Enabled=true});
        await db.SaveChangesAsync();
        var first = Sample(a, 2, true, now);
        var second = Sample(b, 45, true, now);
        var late = Sample(a, 6, false, now.AddMinutes(-1));
        var obsolete = Sample(b, 6, false, now.AddSeconds(1));
        obsolete.ConfigVersion++;
        foreach (var page in new[] { first, first, second, late, obsolete })
            await MqttService.SaveAsync(db, service, page, default);

        Assert.Equal(3, await db.Measurements.CountAsync());
        await SslExpiryAlertService.QueueAsync(db,a,now,default);
        await db.SaveChangesAsync();
        Assert.Single(await db.AlertDeliveries.Where(x=>x.Kind=="certificate").ToListAsync());
        Assert.True(SslExpiryAlertService.Warn(a.Monitor, now));
        Assert.False(SslExpiryAlertService.Warn(b.Monitor, now));
        Assert.Empty(await db.Incidents.ToListAsync());
        Assert.True((await db.MonitorIncidentStates.SingleAsync(s => s.MonitorPathId == a.Id)).LastIsUp);

        static MqttPageDto Sample(MonitorPath path, int days, bool up, DateTime at) =>
            new() { Id = path.Id, MonitorId = path.MonitorId, SampleId = Guid.NewGuid(), MeasuredAt = at,
                ConfigVersion = 1, Response = new() { Status = "200", Succeeded = up, SslExpiresAt = at.AddDays(days) } };
    }

    [Fact]
    public async Task HeartbeatUsesOriginalDeadlineOnceEvenAfterSchedulerRestart()
    {
        await using var db = Context();
        var p = Probe(7, "heartbeat");
        var due = DateTime.UtcNow.Date.AddDays(-1).AddHours(4);
        p.HeartbeatHash = HeartbeatService.Hash(new string('t', 64));
        p.HeartbeatDueAt = due;
        db.MonitorPaths.Add(p);
        await db.SaveChangesAsync();
        var alerts = new MonitorStatusAlertService();
        Assert.False(await HeartbeatService.ReceiveAsync(db, alerts, new string('q', 64), default));
        foreach (var delta in new[] { 180, 400, 500 })
        {
            db.ChangeTracker.Clear();
            await HeartbeatService.EvaluateAsync(db, alerts, p.Id, null, due.AddSeconds(delta), default);
        }
        var failure = await db.Measurements.SingleAsync();
        Assert.Equal(due.AddSeconds(300), failure.CreatedAt);
        Assert.False(failure.Succeeded);
        Assert.Single(await db.Incidents.ToListAsync());
        db.ChangeTracker.Clear();
        Assert.True(await HeartbeatService.ReceiveAsync(db, alerts, new string('t', 64), default));
        Assert.Equal(2, await db.Measurements.CountAsync());
        Assert.NotNull((await db.Incidents.SingleAsync()).RecoveredAt);
        var publicData = await new MonitorDashboardService(db).GetDashboardMonitorsByIdsLookupAsync([p.MonitorId]);
        var json = JsonSerializer.Serialize(publicData);
        Assert.DoesNotContain("heartbeat", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("test.example", json);
        Assert.DoesNotContain(p.HeartbeatHash, json);
    }
}
