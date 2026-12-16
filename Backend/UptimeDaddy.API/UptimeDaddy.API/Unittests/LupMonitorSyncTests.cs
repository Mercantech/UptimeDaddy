using System.Net;
using System.Security.Cryptography;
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

public sealed class LupMonitorSyncTests
{
    private const string Root = "https://team.school.dk/";
    private const string Staff = "https://staff.school.dk/";
    private static readonly LupIntegrationOptions Options = new(null, 101, ["school.dk"], 60);
    private static readonly IMqttPublishService Mqtt = Mock.Of<IMqttPublishService>();

    private sealed class PublicNames : ILupTargetPolicy
    {
        public Task<bool> IsPublicAsync(string host, CancellationToken ct) => Task.FromResult(host != "internal.school.dk");
    }

    private static LupMonitorSync Service(AppDbContext db) => new(db, new PublicNames(), Mqtt);
    private static Task<LupSyncResponse> Apply(AppDbContext db, string[] urls, bool preview = false, bool complete = true)
        => Service(db).RunAsync(new(urls, complete, preview), Options, default);

    private static async Task<AppDbContext> Context()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        await Setup(db);
        return db;
    }

    private static async Task Setup(AppDbContext db)
    {
        db.Users.AddRange(new User { Id = 101, Email = "teacher@example.invalid", Fullname = "QA" },
            new User { Id = 102, Email = "other@example.invalid", Fullname = "QA" });
        db.Workspaces.AddRange(new Workspace { Id = 101, Personal = true, Name = "Personligt" },
            new Workspace { Id = 102, Personal = false, Name = "Andet hold" });
        db.Memberships.Add(new Membership { ActorId = 101, WorkspaceId = 101, Role = "owner" });
        db.AccountLinks.Add(new AccountLink { Subject = Guid.NewGuid(), ActorId = 101, LastWorkspaceId = 101 });
        db.Monitors.Add(new SiteMonitor { UserId = 101, BaseUrl = "staff.school.dk", IntervalTime = 120,
            Paths = [new MonitorPath { Keyword = "not-for-export", Measurements =
                [new Measurement { CreatedAt = DateTime.UtcNow.AddSeconds(-5), Succeeded = true, TotalTimeMs = 7,
                    StatusCode = 200, Observation = "private content" }] }] });
        db.Monitors.Add(new SiteMonitor { UserId = 102, BaseUrl = "team.school.dk", IntervalTime = 60,
            Paths = [new MonitorPath { DisplayLabel = "other-workspace" }] });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task KeyAndContractAreRequiredEvenWhenASessionExists()
    {
        await using var db = await Context();
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var config = new ConfigurationManager { ["LUP_REUSE_WORKSPACE_ID"] = "101", ["LUP_ALLOWED_DOMAINS"] = "school.dk" };
        var controller = new LupIntegrationController(config, Service(db))
            { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        var request = new LupSyncRequest([Staff], true, true);
        Assert.IsType<NotFoundResult>(await controller.Sync(request, default));
        config["LUP_INTEGRATION_KEY"] = key;
        Assert.IsType<UnauthorizedResult>(await controller.Sync(request, default));
        controller.Request.Headers["X-LUP-Key"] = key + "x";
        Assert.IsType<UnauthorizedResult>(await controller.Sync(request, default));
        controller.Request.Headers["X-LUP-Key"] = key;
        Assert.IsType<BadRequestObjectResult>(await controller.Sync(request with { Preview = null }, default));
        Assert.IsType<OkObjectResult>(await controller.Sync(request, default));
        config["LUP_WORKSPACE_ID"] = "102";
        Assert.IsType<ObjectResult>(await controller.Sync(request, default));
        Assert.Empty(await db.LupChecks.ToListAsync());
    }

    [Fact]
    public async Task PreviewReuseAndNewPathsNeverAlterPersonalOrForeignMonitors()
    {
        await using var db = await Context();
        var urls = new[] { Root, Staff, Staff + "health", Root, Root + "web" };
        var preview = await Apply(db, urls, preview: true);
        Assert.Null(preview.WorkspaceId);
        Assert.Equal(4, preview.Items.Length);
        Assert.Equal(3, preview.Items.Count(i => i.Action == "create"));
        var reused = Assert.Single(preview.Items.Where(i => i.Action == "reuse"));
        Assert.False(reused.Owned);
        Assert.Equal("online", reused.State);
        Assert.Equal(7, reused.ResponseMs);
        Assert.DoesNotContain("private content", JsonSerializer.Serialize(preview));
        Assert.DoesNotContain("not-for-export", JsonSerializer.Serialize(preview));
        Assert.Equal(2, await db.Workspaces.CountAsync());
        Assert.Empty(await db.LupChecks.ToListAsync());
        var first = await Apply(db, urls);
        db.ChangeTracker.Clear();
        var next = await Apply(db, urls);
        Assert.Equal(first.WorkspaceId, next.WorkspaceId);
        Assert.Equal(101, (await db.AccountLinks.SingleAsync()).LastWorkspaceId);
        Assert.Equal(3, next.Items.Count(i => i.Action == "keep" && i.Owned));
        Assert.Single(await db.MonitorPaths.Where(p => p.Monitor.UserId == 101).ToListAsync());
        Assert.Single(await db.MonitorPaths.Where(p => p.Monitor.UserId == 102).ToListAsync());
        Assert.Equal(2, await db.Monitors.CountAsync(m => m.UserId == first.WorkspaceId));
        Assert.Equal(3, await db.MonitorPaths.CountAsync(p => p.Monitor.UserId == first.WorkspaceId));
        Assert.Equal(3, (await Apply(db, [])).Paused);
        Assert.All(await db.CheckPauses.ToArrayAsync(), pause => Assert.True(db.LupChecks.Single(l => l.PathId == pause.PathId).Owned));
    }

    [Fact]
    public async Task AmbiguityInvalidOrPartialInventoryCannotPauseAnything()
    {
        await using var db = await Context();
        var created = await Apply(db, [Root]);
        db.ChangeTracker.Clear();
        var staff = await db.Monitors.SingleAsync(m => m.UserId == 101);
        db.MonitorPaths.Add(new MonitorPath { Monitor = staff, DisplayLabel = "Other" });
        db.Monitors.Add(new SiteMonitor { UserId = 101, BaseUrl = "notschool.dk", Paths = [new MonitorPath()] });
        await db.SaveChangesAsync();
        var result = await Apply(db, [Staff, "https://notschool.dk/", "https://internal.school.dk/"]);
        Assert.Equal(["ambiguous", "pending", "error"], result.Items.Select(x => x.State).ToArray());
        Assert.Equal("create", result.Items[1].Action);
        Assert.Equal(0, result.Paused);
        Assert.Equal(0, (await Apply(db, [], complete: false)).Paused);
        Assert.Equal(0, (await Apply(db, ["http://localhost/"])).Paused);
        Assert.Equal(2, (await Apply(db, [], preview: true)).Paused);
        Assert.Empty(await db.CheckPauses.ToListAsync());
        Assert.Equal(2, await db.Monitors.CountAsync(m => m.UserId == created.WorkspaceId));
    }

    [Fact]
    public async Task PauseResumesSameIdAndRejectsLateSamplesIncludingDuringOutage()
    {
        await using var db = await Context();
        await Apply(db, [Root, Root + "api"]);
        db.ChangeTracker.Clear();
        var path = await db.MonitorPaths.Include(p => p.Monitor).SingleAsync(p => p.LupCheck!.Url == Root);
        var before = path.ConfigVersion;
        var id = path.Id;
        var alerts = new MonitorStatusAlertService();
        MqttPageDto Sample(long version, bool success) => new()
        {
            Id = id, MonitorId = path.MonitorId, SampleId = Guid.NewGuid(), ConfigVersion = version,
            MeasuredAt = DateTimeOffset.UtcNow.AddSeconds(success ? 0 : -20),
            Response = new() { Succeeded = success, Status = success ? "200" : "503", TotalTime = 11 }
        };
        await MqttService.SaveAsync(db, alerts, Sample(before, false), default);
        Assert.Single(await db.Incidents.Where(i => i.RecoveredAt == null).ToListAsync());
        db.ChangeTracker.Clear();
        var pause = await Apply(db, [Root + "api"]);
        Assert.Equal([Root], pause.Pauses);
        db.ChangeTracker.Clear();
        var worker = new MonitorsController(db, Mqtt, new(db)) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        var config = new ConfigurationManager { ["WORKER_KEY"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) };
        worker.Request.Headers["X-Worker-Key"] = config["WORKER_KEY"];
        var tasks = Assert.IsAssignableFrom<IEnumerable<CheckTask>>(Assert.IsType<OkObjectResult>(await worker.Get(config, default)).Value).ToArray();
        Assert.DoesNotContain(tasks, t => t.Id == id);
        Assert.Contains(tasks, t => t.FullUrl == Root + "api" && t.PublicOnly && !t.Options.FollowRedirects);
        Assert.Empty(await db.Incidents.Where(i => i.RecoveredAt == null).ToListAsync());
        Assert.Empty(await db.AlertDeliveries.Where(d => d.State == "pending").ToListAsync());
        await MqttService.SaveAsync(db, alerts, Sample(before + 1, true), default);
        Assert.Single(await db.Measurements.Where(m => m.MonitorPathId == id).ToListAsync());
        db.ChangeTracker.Clear();
        var after = await Apply(db, [Root, Root + "api"]);
        Assert.Equal("resume", after.Items[0].Action);
        Assert.Equal("pending", after.Items[0].State);
        Assert.Equal(before + 2, (await db.MonitorPaths.SingleAsync(p => p.Id == id)).ConfigVersion);
        await MqttService.SaveAsync(db, alerts, Sample(before, false), default);
        db.ChangeTracker.Clear();
        Assert.Equal("pending", (await Apply(db, [Root, Root + "api"])).Items[0].State);
        await MqttService.SaveAsync(db, alerts, Sample(before + 2, true), default);
        db.ChangeTracker.Clear();
        Assert.Equal("online", (await Apply(db, [Root, Root + "api"])).Items[0].State);
        Assert.Equal(2, await db.Measurements.CountAsync(m => m.MonitorPathId == id));
        Assert.Single(await db.Incidents.ToListAsync());
        Assert.Empty(await db.AlertDeliveries.Where(d => d.Kind == "restored").ToListAsync());
    }

    [Fact]
    public void PausedTimeIsSeparateFromDowntimeAndOtherChecksContinue()
    {
        var from = DateTime.UtcNow.Date;
        var path = new MonitorPath { Monitor = new() { IntervalTime = 60 },
            Pauses = [new() { StartedAt = from.AddSeconds(10), EndedAt = from.AddSeconds(70) }],
            Measurements = [new() { CreatedAt = from, Succeeded = false }] };
        var stats = MonitorRollupService.Calculate([path], [], from, from.AddSeconds(90));
        Assert.Equal(10, stats.DowntimeSeconds);
        Assert.Equal(60, stats.PausedSeconds);
        Assert.Equal(20, stats.UnknownSeconds);
        Assert.Null(stats.IsUp);
        Assert.Null(stats.LatestAt);
        var other = new MonitorPath { Monitor = new() { IntervalTime = 60 },
            Measurements = [new() { CreatedAt = from, Succeeded = true }] };
        var combined = MonitorRollupService.Calculate([path, other], [], from, from.AddSeconds(65));
        Assert.True(combined.IsUp);
        Assert.False(combined.PausedNow);
        Assert.Equal(10, combined.DowntimeSeconds);
        Assert.Equal(0, combined.PausedSeconds);
    }

    [Theory]
    [InlineData("http://school.dk/")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://[::1]/")]
    [InlineData("https://staff.school.dk@school.dk/")]
    [InlineData("https://school.dk/?token=hidden")]
    [InlineData("https://team.lan/")]
    [InlineData("https://school.dk:8080/")]
    public void RejectsUntrustedUrlsWithoutNetworkAccess(string input) => Assert.Null(LupTargetPolicy.PublicUrl(input));

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("fd00::1", false)]
    [InlineData("192.0.2.1", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    public void ChecksEveryAddressRange(string ip, bool expected) =>
        Assert.Equal(expected, LupTargetPolicy.IsPublicAddress(IPAddress.Parse(ip)));
}
