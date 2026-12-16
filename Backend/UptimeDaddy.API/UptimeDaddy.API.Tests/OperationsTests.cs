using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Models;
using UptimeDaddy.API.Operations;
using UptimeDaddy.API.Services;
using Xunit;

namespace UptimeDaddy.API.Tests;

public class OperationsTests
{
    static readonly DateTime Start = new(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);

    private static async Task<AppDbContext> NewDb()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        var database = Environment.GetEnvironmentVariable("UPTIME_OPERATIONS_TEST_DB");
        if (string.IsNullOrWhiteSpace(database)) options.UseInMemoryDatabase(Guid.NewGuid().ToString());
        else options.UseNpgsql(database);
        var db = new AppDbContext(options.Options);
        if (db.Database.IsNpgsql())
        {
            // Docker normally runs Go/GORM before the EF migration chain.
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS accounts (id bigserial primary key, created_at timestamptz,
                    updated_at timestamptz, deleted_at timestamptz, email text not null unique,
                    password_hash text not null, "fullName" text not null)
                """);
            await db.Database.MigrateAsync();
            await db.Database.BeginTransactionAsync(); // Test rows roll back on disposal.
        }
        foreach (var actor in new long[] { 10,20,101,102,201 })
            db.Users.Add(new User { Id = actor, Fullname = "QA " + actor, Email = actor + "@example.invalid" });
        db.Workspaces.AddRange(new Workspace { Id = 10, Name = "A" }, new Workspace { Id = 20, Name = "B" });
        foreach (var id in new long[] { 1, 2, 3 })
        {
            db.Monitors.Add(new SiteMonitor { Id = id, UserId = id < 3 ? 10 : 20,
                BaseUrl = "test" + id + ".example", IntervalTime = 60,
                Paths = [new MonitorPath { Id = id, Path = "/login" }] });
        }
        db.Memberships.AddRange(new Membership { ActorId = 101, WorkspaceId = 10, Role = "admin" },
            new Membership { ActorId = 102, WorkspaceId = 10, Role = "operator" },
            new Membership { ActorId = 201, WorkspaceId = 20, Role = "owner" });
        var plan = new DutyPlan { Dependencies = [new Dependency(2, 1)],
            Steps = [new AlertStep(0, "duty", ["email"]), new AlertStep(5, "team", ["email","push"])] };
        db.OperationsSettings.Add(new OperationsSettings { WorkspaceId = 10, Policy = JsonSerializer.Serialize(plan) });
        await db.SaveChangesAsync();
        return db;
    }

    private static OperationsController Api(AppDbContext db, long actor = 101, string role = "operator",
        OperationsDelivery delivery = null) =>
        new(db, delivery) { ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] {
                new Claim("actorId", actor.ToString()), new Claim("userId", "10"), new Claim("role", role),
                new Claim("canPublish", actor == 101 ? "true" : "false")
            }, "test")) }
        } };

    private static async Task Measure(AppDbContext db, long id, DateTime now, bool success)
    {
        var measurement = new Measurement { MonitorPathId = id, CreatedAt = now, StatusCode = success ? 200 : 503, Succeeded = success };
        db.Measurements.Add(measurement);
        await db.SaveChangesAsync();
        await new MonitorStatusAlertService().ProcessNewMeasurementsAsync(db, [measurement]);
        db.ChangeTracker.Clear();
    }

    private static async Task<EmailMessage> DeliverIncidentMail(AppDbContext db, long incidentId, string kind)
    {
        var config = new ConfigurationManager { ["Site:PublicBaseUrl"] = "https://uptime.example.invalid/" };
        var messages = new System.Collections.Generic.List<EmailMessage>();
        var mail = new Mock<IEmailService>(MockBehavior.Strict);
        mail.SetupGet(x => x.IsConfigured).Returns(true);
        mail.Setup(x => x.SendAsync(It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>()))
            .Callback<EmailMessage, CancellationToken>((message, _) => messages.Add(message))
            .Returns(Task.CompletedTask);
        var delivery = new OperationsDelivery(db, config, new EphemeralDataProtectionProvider(),
            mail.Object, Mock.Of<ISubscriberNotifier>(), new PushIdentity(config, NullLogger<PushIdentity>.Instance));
        var jobs = db.AlertDeliveries.Where(d => d.IncidentId == incidentId && d.Kind == kind);
        var step = await jobs.Where(d => d.Channel == "step").OrderBy(d => d.Deadline).FirstAsync();
        step.DueAt = DateTime.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        await delivery.DispatchAsync(step.Id, default);
        var email = await jobs.SingleAsync(d => d.Channel == "email");
        await delivery.DispatchAsync(email.Id, default);
        Assert.Equal("sent", email.State);
        return Assert.Single(messages);
    }

    [Fact]
    public async Task AlarmMailIncludesTheFailedCheckAndWorkspaceLinkWithoutExposingPrivateData()
    {
        await using var db = await NewDb();
        var path = await db.MonitorPaths.SingleAsync(p => p.Id == 1);
        path.DisplayLabel = "LUP";
        path.Path = "/login?token=private-query";
        await db.SaveChangesAsync();
        await Measure(db, 1, Start, false);
        var issue = await db.Incidents.SingleAsync();
        issue.Record("private-comment", 101);
        var sample = await db.Measurements.SingleAsync();
        sample.Observation = "private-observation";
        sample.ErrorReason = "Forventede HTTP 200-299. Modtog HTTP 503.";
        await db.SaveChangesAsync();

        var message = await DeliverIncidentMail(db, issue.Id, "alarm");
        Assert.Equal("101@example.invalid", message.ToAddress);
        Assert.Contains("test1.example", message.Subject);
        Assert.Contains($"#{issue.Id}", message.Subject);
        Assert.Contains("HTTP 503", message.TextBody);
        Assert.Contains("HTTP 200–299", message.TextBody);
        Assert.Contains("/login", message.TextBody);
        Assert.Contains("LUP", message.TextBody);

        var env = new Mock<IWebHostEnvironment>();
        env.SetupGet(e => e.WebRootPath).Returns(Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "../../../../UptimeDaddy.API/wwwroot")));
        var renderer = new EmailTemplateRenderer(env.Object);
        using var mime = new MimeKit.MimeMessage { Body = await renderer.BuildBodyAsync(message) };
        var link = $"https://uptime.example.invalid/incidents/{issue.Id}?workspace=10";
        Assert.Contains($"href=\"{link}\"", mime.HtmlBody);
        Assert.Contains("LUP", mime.HtmlBody);
        Assert.Contains(link, mime.TextBody);
        Assert.Contains("HTTP 503", mime.TextBody);
        var logo = Assert.Single(mime.BodyParts.Where(p => p.ContentId == EmailTemplateRenderer.LogoContentId));
        Assert.Equal("image/png", logo.ContentType.MimeType);
        Assert.Contains($"cid:{logo.ContentId}", mime.HtmlBody);
        foreach (var part in new[] { message.Subject, mime.TextBody, mime.HtmlBody })
        {
            Assert.DoesNotContain("private-query", part);
            Assert.DoesNotContain("private-observation", part);
            Assert.DoesNotContain("private-comment", part);
        }
    }

    [Fact]
    public async Task HandoverMailListsGroupedChecksAndCurrentOwnerWithoutRawErrorDetails()
    {
        await using var db = await NewDb();
        await Measure(db, 1, Start, false);
        await Measure(db, 2, Start.AddSeconds(15), false);
        var issue = await db.Incidents.SingleAsync();
        (await db.Measurements.SingleAsync(m => m.MonitorPathId == 2)).ErrorReason =
            "Forventede HTTP 200-299. Modtog HTTP 503. private-details";
        await db.SaveChangesAsync();
        Assert.IsType<NoContentResult>(await Api(db).Update(issue.Id, new("claim", issue.Version), default));
        Assert.IsType<NoContentResult>(await Api(db).Update(issue.Id, new("handover", issue.Version, TargetId: 102), default));

        var message = await DeliverIncidentMail(db, issue.Id, "handover");
        Assert.Equal("102@example.invalid", message.ToAddress);
        Assert.Contains("QA 101", message.TextBody);
        Assert.Contains("Berørte tjek (2)", message.TextBody);
        Assert.Contains("test1.example/login", message.HtmlBody);
        Assert.Contains("test2.example/login", message.HtmlBody);
        Assert.DoesNotContain("private-details", message.TextBody);
        Assert.DoesNotContain("private-details", message.HtmlBody);
    }

    [Fact]
    public async Task DelayedRecoveryMailUsesTheRecoverySampleEvenAfterAnotherOutage()
    {
        await using var db = await NewDb();
        await Measure(db, 1, Start, false);
        await Measure(db, 1, Start.AddMinutes(2), true);
        var first = await db.Incidents.SingleAsync();
        await Measure(db, 1, Start.AddMinutes(3), false);
        Assert.Equal(2, await db.Incidents.CountAsync());

        var message = await DeliverIncidentMail(db, first.Id, "restored");
        Assert.Contains($"#{first.Id}", message.Subject);
        Assert.Contains("HTTP 200", message.TextBody);
        Assert.Contains("Nedbruddet varede 2 min.", message.TextBody);
        Assert.Contains($"/incidents/{first.Id}?workspace=10", message.HtmlBody);
    }

    [Fact]
    public async Task PushIdentitySurvivesRestartAndNeverReturnsItsPrivateKey()
    {
        await using var db = await NewDb();
        var folder = Directory.CreateTempSubdirectory("ud-push-test-");
        var file = Path.Combine(folder.FullName,"uptime-vapid.json");
        var config = new ConfigurationManager();
        config["KEY_DIRECTORY"] = folder.FullName;
        config["Site:PublicBaseUrl"] = "https://uptime.example.invalid";
        async Task<string> StartAndRead()
        {
            var identity = new PushIdentity(config, NullLogger<PushIdentity>.Instance);
            var worker = new OperationsDelivery(db,config,new EphemeralDataProtectionProvider(),
                Mock.Of<IEmailService>(),Mock.Of<ISubscriberNotifier>(),identity);
            var response = Assert.IsType<OkObjectResult>(await Api(db,delivery:worker).Duty(null,null,default));
            var doc = JsonSerializer.SerializeToElement(response.Value);
            Assert.False(doc.TryGetProperty("privateKey",out _));
            return doc.GetProperty("publicKey").GetString();
        }
        try
        {
            var first = await StartAndRead();
            Assert.False(string.IsNullOrEmpty(first));
            Assert.True(File.Exists(file));
            Assert.Equal(first,await StartAndRead());
        }
        finally { File.Delete(file); folder.Delete(); }
    }

    [Fact]
    public async Task PublicNotificationDoesNotContainInternalTitleAndRecoveryIsDistinct()
    {
        await using var db = await NewDb();
        var config = new ConfigurationManager();
        var notifier = new Mock<ISubscriberNotifier>(MockBehavior.Strict);
        notifier.Setup(x => x.NotifyAsync(10, It.Is<long[]>(ids => ids.Length == 1 && ids[0] == 1),
            "Opdatering fra driftsteamet", "Vi undersøger sagen.", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        await Measure(db,1,Start,false);
        var issue = await db.Incidents.SingleAsync();
        Assert.IsType<NoContentResult>(await Api(db).Update(issue.Id,new("publish",issue.Version,"Vi undersøger sagen."),default));
        var identity = new PushIdentity(config,NullLogger<PushIdentity>.Instance);
        var worker = new OperationsDelivery(db,config,new EphemeralDataProtectionProvider(),
            Mock.Of<IEmailService>(),notifier.Object,identity);
        var item = await db.AlertDeliveries.SingleAsync(x => x.Channel == "subscribers");
        await worker.DispatchAsync(item.Id,default);
        await worker.DispatchAsync(item.Id,default);
        Assert.Equal("sent",item.State);
        Assert.Single(notifier.Invocations);
        await Measure(db,1,Start.AddMinutes(2),true);
        var updated = await db.Incidents.SingleAsync();
        Assert.Null(updated.ClosedAt);
        Assert.NotNull(updated.RecoveredAt);
        Assert.Equal(2,await db.AlertDeliveries.CountAsync(d => d.Channel == "subscribers"));
    }

    [Fact]
    public async Task DiscordReceiptIsIdempotentAndDoesNotClaimTheIncident()
    {
        await using var db = await NewDb();
        await Measure(db,1,Start,false);
        var issue = await db.Incidents.SingleAsync();
        var item = new AlertDelivery { WorkspaceId = 10, IncidentId = issue.Id, Channel = "discord",
            State = "waiting", DueAt = Start, Deadline = Start, Attempts = 1 };
        db.AlertDeliveries.Add(item);
        await db.SaveChangesAsync();
        await OperationsDelivery.AcknowledgeAsync(db,item.DeliveryKey,true,null);
        await OperationsDelivery.AcknowledgeAsync(db,item.DeliveryKey,false,"late");
        Assert.Equal("sent",item.State);
        Assert.Equal(1,item.Version);
        Assert.Null(issue.OwnerId);
        Assert.True(await db.AlertDeliveries.AnyAsync(d=>d.State == "pending" && d.Deadline == Start.AddMinutes(5)));
    }

    [Fact]
    public async Task MaintenanceOverrunWithoutAnotherTransitionAlertsOnce()
    {
        await using var db = await NewDb();
        var end = Start.AddMinutes(1);
        db.MaintenanceWindows.Add(new MaintenanceWindow { WorkspaceId = 10, MonitorId = 1,
            Title = "Opdatering", StartsAt = Start.AddMinutes(-1), EndsAt = end });
        await db.SaveChangesAsync();
        await Measure(db,1,Start,false);
        Assert.False(await db.Incidents.AnyAsync());
        await Maintenance.EvaluateAsync(db,end,default);
        await Maintenance.EvaluateAsync(db,end.AddSeconds(5),default);
        var issue = await db.Incidents.SingleAsync();
        Assert.Equal(Start,issue.StartedAt);
        Assert.Equal(end,issue.AlertAt);
        Assert.Equal(1,await db.AlertDeliveries.CountAsync(d => d.Channel == "subscribers"));
        Assert.Equal(2,await db.AlertDeliveries.CountAsync(d => d.Kind == "alarm"));
        await Measure(db,1,end.AddMinutes(1),true);
        await Maintenance.EvaluateAsync(db,end.AddMinutes(1),default);
        await Maintenance.EvaluateAsync(db,end.AddMinutes(2),default);
        Assert.Equal(2,await db.AlertDeliveries.CountAsync(d => d.Channel == "subscribers"));
        Assert.NotNull((await db.MaintenanceWindows.SingleAsync()).RestoredAt);
    }

    [Fact]
    public async Task WorkspaceQueriesReturnOnlyAccessibleCases()
    {
        await using var db = await NewDb();
        await Measure(db,1,Start,false);
        await Measure(db,3,Start,false);
        var api = Api(db);
        var overview = Assert.IsType<OkObjectResult>(await api.Overview(default));
        var json = JsonSerializer.Serialize(overview.Value);
        Assert.Contains("test1.example",json);
        Assert.DoesNotContain("test3.example",json);
        Assert.IsType<OkObjectResult>(await api.List(q:"test1"));
        var other = await db.Incidents.SingleAsync(i => i.WorkspaceId == 20);
        Assert.IsType<NotFoundObjectResult>(await api.Case(other.Id,default));
        Assert.IsType<NotFoundResult>(await api.Update(other.Id, new("claim",other.Version),default));
    }

    [Fact]
    public async Task CorrelateOnlyWithinWorkspaceAndPreserveDurations()
    {
        await using var db = await NewDb();
        await Measure(db, 1, Start, false);
        await Measure(db, 2, Start, false);
        await Measure(db, 3, Start, false);
        await Measure(db, 1, Start.AddMinutes(5), true);
        Assert.Equal(2, await db.Incidents.CountAsync());
        var issue = await db.Incidents.Include(i => i.Impacts).SingleAsync(i => i.WorkspaceId == 10);
        Assert.Null(issue.RecoveredAt);
        Assert.Equal(1, issue.Impacts.Count(i => i.RecoveredAt == null));
        Assert.Single(await db.AlertDeliveries.Where(d => d.IncidentId == issue.Id && d.Deadline == Start).ToListAsync());
        await Measure(db, 2, Start.AddMinutes(8), true);
        var closed = await db.Incidents.SingleAsync(i => i.WorkspaceId == 10);
        Assert.Equal(Start.AddMinutes(8), closed.RecoveredAt);
        Assert.Equal(closed.RecoveredAt, closed.ClosedAt);
        var times = await db.MonitorIncidentEvents.Where(e => e.IsUp).OrderBy(e => e.OccurredAt)
            .Select(e => e.DowntimeDurationMs).ToArrayAsync();
        Assert.Equal(new double?[] { 300000, 480000 }, times);
    }

    [Fact]
    public async Task HandoverWaitsForAcceptanceAndClosureDoesNotChangeRecovery()
    {
        await using var db = await NewDb();
        await Measure(db,1,Start,false);
        var i = await db.Incidents.SingleAsync();
        var version = i.Version;
        Assert.IsType<NoContentResult>(await Api(db).Update(i.Id, new("claim", version), default));
        Assert.IsType<ConflictObjectResult>(await Api(db,102).Update(i.Id, new("claim", version), default));
        Assert.IsType<ForbidResult>(await Api(db,102).Update(i.Id, new("publish", i.Version,"Privat"), default));
        Assert.IsType<ForbidResult>(await Api(db,102,"viewer").Update(i.Id, new("comment",i.Version,"Prøve"), default));
        Assert.IsType<NoContentResult>(await Api(db).Update(i.Id, new("handover",i.Version,TargetId:102), default));
        Assert.Equal(101L, i.OwnerId);
        Assert.IsType<NoContentResult>(await Api(db,102).Update(i.Id, new("accept",i.Version),default));
        Assert.Equal(102L, i.OwnerId);
        Assert.All(await db.AlertDeliveries.ToListAsync(),d => Assert.Equal("cancelled",d.State));
        await Measure(db,1,Start.AddMinutes(8),true);
        var recovered = await db.Incidents.SingleAsync();
        Assert.Null(recovered.ClosedAt);
        Assert.IsType<NoContentResult>(await Api(db,102).Update(i.Id, new("close",recovered.Version),default));
        Assert.Equal(Start.AddMinutes(8),recovered.RecoveredAt);
        Assert.NotNull(recovered.ClosedAt);
    }

    [Theory]
    [InlineData(3,29,6)]
    [InlineData(10,25,7)]
    public void RotationUsesCopenhagenLocalTimeAndSupportsTemporarySubstitute(int month,int day,int hour)
    {
        var at = new DateTime(2026,month,day,hour,0,0,DateTimeKind.Utc);
        var plan = new DutyPlan { Rotation = [101,102], RotationDays = 1, Anchor = new DateOnly(2026,month,day),
            Overrides = [new DutyOverride(103,at.AddMinutes(1),at.AddMinutes(10))] };
        Assert.Equal(102L,plan.At(at.AddMinutes(-1)).Primary);
        Assert.Equal(101L,plan.At(at).Primary);
        Assert.Equal(103L,plan.At(at.AddMinutes(2)).Primary);
        Assert.Equal(101L,plan.At(at.AddMinutes(10)).Primary);
    }

    [Fact]
    public async Task WholeTransferKeepsTimelineButNotRecipients()
    {
        await using var db = await NewDb();
        await Measure(db,1,Start,false);
        var old = await db.Incidents.SingleAsync();
        old.Record("Før flytning",101);
        await db.SaveChangesAsync();
        await OperationsTransfer.MoveAsync(db,10,20,[1]);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var current = await db.Incidents.Include(i=>i.Deliveries).Include(i=>i.Entries).SingleAsync();
        Assert.Equal(old.Id,current.Id);
        Assert.Equal(20,current.WorkspaceId);
        Assert.Contains(current.Entries,e=>e.Message == "Før flytning");
        Assert.All(current.Deliveries,d => Assert.Equal(20,d.WorkspaceId));
        Assert.Contains(current.Deliveries,d=>d.Deadline == Start.AddMinutes(5));
        var archived = await db.AlertDeliveries.Where(d => d.WorkspaceId == 10).ToArrayAsync();
        Assert.Equal(2,archived.Length);
        Assert.All(archived,d => { Assert.Null(d.IncidentId); Assert.Equal("cancelled",d.State); });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShiftChangePreservesOwnerOrEscalationDeadline(bool claimed)
    {
        await using var db = await NewDb();
        var plan = new DutyPlan { TimeZone = "UTC", Rotation = [102,101], RotationDays = 1,
            Anchor = DateOnly.FromDateTime(Start), Start = new TimeOnly(10,2), End = new TimeOnly(10,2),
            Steps = [new AlertStep(0,"duty",["email"]), new AlertStep(5,"duty",["email"])] };
        (await db.OperationsSettings.SingleAsync()).Policy = JsonSerializer.Serialize(plan);
        await db.SaveChangesAsync();
        await Measure(db,1,Start,false);
        var issue = await db.Incidents.SingleAsync();
        Assert.Equal(101L,issue.LastDutyId);
        (await db.AlertDeliveries.SingleAsync(x=>x.Deadline == Start)).State = "expanded";
        await db.SaveChangesAsync();
        if (claimed) await Api(db).Update(issue.Id,new("claim",issue.Version),default);
        await Maintenance.CheckDutyAsync(db,Start.AddMinutes(2),default);
        await Maintenance.CheckDutyAsync(db,Start.AddMinutes(3),default);
        Assert.Equal(102L,issue.LastDutyId);
        var pending = await db.AlertDeliveries.Where(d=>d.State=="pending").ToListAsync();
        if (claimed)
        {
            Assert.Equal(101L,issue.OwnerId);
            Assert.Equal(102L,issue.HandoverTo);
            Assert.Equal("handover",Assert.Single(pending).Kind);
        }
        else
        {
            Assert.Null(issue.OwnerId);
            Assert.Equal(2,pending.Count);
            Assert.Contains(pending,x=>x.Deadline==Start.AddMinutes(5));
            Assert.Contains(pending,x=>x.Deadline==Start.AddMinutes(2));
        }
    }

    [Fact]
    public async Task ViewerTrialIsNotRedirectedToTheWorkspaceOwner()
    {
        await using var db = await NewDb();
        var membership = await db.Memberships.SingleAsync(m=>m.ActorId == 102);
        membership.Role = "viewer";
        await db.SaveChangesAsync();
        var config = new ConfigurationManager();
        var mail = new Mock<IEmailService>(MockBehavior.Strict);
        mail.SetupGet(x=>x.IsConfigured).Returns(true);
        mail.Setup(x=>x.SendAsync(It.Is<EmailMessage>(m=>m.ToAddress=="102@example.invalid"),
            It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var delivery = new OperationsDelivery(db,config,new EphemeralDataProtectionProvider(),
            mail.Object,Mock.Of<ISubscriberNotifier>(),new PushIdentity(config,NullLogger<PushIdentity>.Instance));
        var api = Api(db,102,"viewer",delivery);
        Assert.IsType<ForbidResult>(await api.TryChannel(new("webhook"),default));
        Assert.IsType<NoContentResult>(await api.TryChannel(new("email"),default));
        var step = await db.AlertDeliveries.SingleAsync();
        await delivery.DispatchAsync(step.Id,default);
        var job = await db.AlertDeliveries.SingleAsync(x=>x.Channel == "email");
        await delivery.DispatchAsync(job.Id,default);
        Assert.Equal("sent",job.State);
        Assert.Equal("102",job.Recipient);
    }

    [Fact]
    public async Task TransferKeepsDeadlineAndIsolatesPrivateComments()
    {
        await using var db = await NewDb();
        await Measure(db,1,Start,false);
        await Measure(db,2,Start,false);
        var old = await db.Incidents.SingleAsync();
        old.Record("Privat i det afgivende team", 101);
        await db.SaveChangesAsync();
        await OperationsTransfer.MoveAsync(db,10,20,[1],CancellationToken.None);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var target = await db.Incidents.Include(i => i.Impacts).Include(i => i.Entries).Include(i => i.Deliveries)
            .SingleAsync(i => i.WorkspaceId == 20);
        Assert.Single(target.Impacts);
        Assert.DoesNotContain(target.Entries, x => x.Message.Contains("Privat"));
        Assert.Contains(target.Deliveries,d => d.Deadline == Start.AddMinutes(5));
    }
}
