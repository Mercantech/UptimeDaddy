using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Moq;
using Npgsql;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Models;
using UptimeDaddy.API.Services;
using Xunit;

namespace UptimeDaddy.API.Tests;

public sealed class LupIntegrationTests
{
    private sealed class DatabaseFact : FactAttribute
    {
        public DatabaseFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("UPTIME_LUP_TEST_DB")))
                Skip = "Kræver en isoleret PostgreSQL-testdatabase til LUP.";
        }
    }

    [DatabaseFact]
    public async Task ReconcileAcrossRequestsWithConcurrentBootstrapAndRestart()
    {
        var connection = Environment.GetEnvironmentVariable("UPTIME_LUP_TEST_DB");
        Assert.Equal("lupqa", new NpgsqlConnectionStringBuilder(connection).Database);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options;
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var target = new Mock<ILupTargetPolicy>();
        target.Setup(t => t.IsPublicAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var unique = Guid.NewGuid().ToString("N");
        long personal;
        await using (var seed = new AppDbContext(options))
        {
            await seed.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS accounts (id bigserial primary key, created_at timestamptz,
                    updated_at timestamptz, deleted_at timestamptz, email text not null unique,
                    password_hash text not null, "fullName" text not null)
                """);
            await seed.Database.MigrateAsync();
            personal = await WorkspaceAccess.CreateSpace(seed, "Test");
            seed.AccountLinks.Add(new AccountLink { Subject = Guid.NewGuid(), ActorId = personal, LastWorkspaceId = personal });
            seed.Monitors.Add(new SiteMonitor { UserId = personal, BaseUrl = "shared.school.dk", IntervalTime = 90,
                Paths = [new MonitorPath { Measurements = [new Measurement { CreatedAt = DateTime.UtcNow.AddSeconds(-20),
                    Succeeded = true, StatusCode = 200, TotalTimeMs = 15 }] }] });
            await seed.SaveChangesAsync();
        }

        WebApplicationFactory<WorkspaceScope> App() => new WebApplicationFactory<WorkspaceScope>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", connection)
                .UseSetting("LUP_REUSE_WORKSPACE_ID", personal.ToString()).UseSetting("LUP_ALLOWED_DOMAINS", "school.dk")
                .UseSetting("LUP_INTEGRATION_KEY", key).UseSetting("LUP_WORKSPACE_ID", "");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.AddSingleton(Mock.Of<IMqttPublishService>());
                services.AddSingleton(target.Object);
            });
        });

        const string endpoint = "/api/integrations/lup/sync";
        string[] urls = [$"https://p-{unique}.school.dk/", $"https://p-{unique}.school.dk/health", "https://shared.school.dk/"];
        var request = new LupSyncRequest(urls, true, false);
        async Task<LupSyncResponse> Post(HttpClient client, LupSyncRequest body)
        {
            using var response = await client.PostAsJsonAsync(endpoint, body);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<LupSyncResponse>();
        }
        long workspace;
        long[] ids;
        await using (var first = App())
        {
            using var client = first.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(endpoint, request)).StatusCode);
            client.DefaultRequestHeaders.Add("X-LUP-Key", key);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/Monitors/dashboard")).StatusCode);
            var preview = await Post(client, request with { Preview = true });
            Assert.Null(preview.WorkspaceId);
            Assert.Equal("online", preview.Items[2].State);
            var calls = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Post(client, request)));
            workspace = Assert.Single(calls.Select(x => x.WorkspaceId.Value).Distinct());
            Assert.Equal(2, calls.SelectMany(c => c.Items).Count(i => i.Action == "create"));
            Assert.All(calls, c => Assert.Equal("reuse", c.Items[2].Action));
            await using var verify = new AppDbContext(options);
            ids = await verify.MonitorPaths.Where(p => p.Monitor.UserId == workspace).Select(p => p.Id).OrderBy(id => id).ToArrayAsync();
            Assert.Equal(2, ids.Length);
            Assert.Equal(personal, (await verify.AccountLinks.SingleAsync(l => l.ActorId == personal)).LastWorkspaceId);
            Assert.Equal(1, (await Post(client, request with { Urls = [urls[0]] })).Paused);
        }
        await using var second = App();
        using var restarted = second.CreateClient();
        restarted.DefaultRequestHeaders.Add("X-LUP-Key", key);
        var resumed = await Post(restarted, request);
        Assert.Equal(workspace, resumed.WorkspaceId);
        Assert.Equal("resume", resumed.Items[1].Action);
        await using var check = new AppDbContext(options);
        Assert.Equal(ids, await check.MonitorPaths.Where(p => p.Monitor.UserId == workspace).Select(p => p.Id).OrderBy(id => id).ToArrayAsync());
        Assert.False(await check.CheckPauses.AnyAsync(p => ids.Contains(p.PathId) && p.EndedAt == null));
        Assert.Single(await check.MonitorPaths.Where(p => p.Monitor.UserId == personal && p.ConfigVersion == 1).ToListAsync());
    }
}
