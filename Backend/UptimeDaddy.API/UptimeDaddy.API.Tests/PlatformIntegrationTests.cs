using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Npgsql;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Models;
using UptimeDaddy.API.Services;
using Xunit;

namespace UptimeDaddy.API.Tests;

public sealed class PlatformIntegrationTests
{
    private sealed class DatabaseFact : FactAttribute
    {
        public DatabaseFact()
        {
            if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("UPTIME_TEST_DB")))
                Skip="Kræver en isoleret PostgreSQL-testdatabase med kontotabellen.";
        }
    }

    private const string Issuer="https://test-issuer.invalid";
    private static readonly string LegacyKey=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private static string Token(SecurityKey key, string sub, string email, bool old=false, bool expired=false)
    {
        var claims=new List<Claim>{new("sub",sub),new("email",email),new("name","Testbruger")};
        if(old) {claims.Add(new("userId",sub));claims.Add(new("tokenType","access"));}
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(Issuer,"mercantec-apps",claims,
            DateTime.UtcNow.AddHours(-2),DateTime.UtcNow.AddMinutes(expired?-1:30),
            new SigningCredentials(key, old?SecurityAlgorithms.HmacSha256:SecurityAlgorithms.RsaSha256)));
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body=await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode,$"{response.StatusCode} {body}");
        return body.Length==0?default:JsonSerializer.Deserialize<JsonElement>(body);
    }

    [DatabaseFact]
    public async Task IsolatedMercantecLoginMigrationBoardAndTransfer()
    {
        var conn=Environment.GetEnvironmentVariable("UPTIME_TEST_DB");
        Assert.StartsWith("udtest",new NpgsqlConnectionStringBuilder(conn).Database);
        using var rsa=RSA.Create(2048);
        var key=new RsaSecurityKey(rsa){KeyId=Guid.NewGuid().ToString()};
        var legacy=new SymmetricSecurityKey(Encoding.UTF8.GetBytes(LegacyKey));
        var review=Guid.NewGuid();
        var oidc=new OpenIdConnectConfiguration{Issuer=Issuer};
        oidc.SigningKeys.Add(key);
        var mail=new Mock<IEmailService>();
        var deliveries=new List<EmailMessage>();
        mail.SetupGet(x=>x.IsConfigured).Returns(true);
        mail.Setup(x=>x.SendAsync(It.IsAny<EmailMessage>(),It.IsAny<CancellationToken>()))
            .Callback<EmailMessage,CancellationToken>((m,_)=>deliveries.Add(m)).Returns(Task.CompletedTask);
        await using var app=new WebApplicationFactory<WorkspaceScope>().WithWebHostBuilder(builder=>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection",conn)
                .UseSetting("MIGRATION_REVIEWERS",review.ToString()).UseSetting("LEGACY_JWT_SECRET",LegacyKey)
                .UseSetting("Site:PublicBaseUrl","https://status.invalid").UseSetting("AUTH_ISSUER",Issuer);
            builder.ConfigureTestServices(services=>
            {
                services.RemoveAll<IHostedService>();
                services.AddSingleton(Mock.Of<IMqttPublishService>());
                services.AddSingleton(mail.Object);
                services.PostConfigure<JwtBearerOptions>("Bearer",options=>
                    options.ConfigurationManager=new StaticConfigurationManager<OpenIdConnectConfiguration>(oidc));
            });
        });
        HttpClient Client(string token)
        {
            var c=app.CreateClient();
            c.DefaultRequestHeaders.Authorization=new("Bearer",token);
            return c;
        }
        var unique=Guid.NewGuid().ToString("N");
        var email=unique+"@example.invalid";
        using var scope=app.Services.CreateScope();
        var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id=await WorkspaceAccess.CreateSpace(db,"Før migration",email:email);
        var secondary=await WorkspaceAccess.CreateSpace(db,"Manuel",email:"old-"+email);
        var m=new SiteMonitor{UserId=id,BaseUrl="https://never-public.invalid",IntervalTime=60,
            Paths=[new MonitorPath{Path="/private",DisplayLabel="privat"}]};
        db.Monitors.Add(m);
        await db.SaveChangesAsync();
        var guest=app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,(await guest.GetAsync("/api/me")).StatusCode);
        var bearer=Token(legacy,id.ToString(),email,true);
        var old=Client(bearer);
        Assert.Equal(HttpStatusCode.Unauthorized,(await old.GetAsync("/api/me")).StatusCode);
        var expired=Client(Token(legacy,id.ToString(),email,true,true));
        Assert.Equal(HttpStatusCode.Unauthorized,(await expired.PostAsync("/api/migration/begin",null)).StatusCode);
        var ticket=await Read(await old.PostAsync("/api/migration/begin",null));
        var actor=Client(Token(key,Guid.NewGuid().ToString(),email));
        var other=Client(Token(key,Guid.NewGuid().ToString(),email));
        await Read(await actor.PostAsJsonAsync("/api/migration/confirm",ticket));
        await Read(await actor.PostAsJsonAsync("/api/migration/confirm",ticket));
        Assert.Equal(HttpStatusCode.Conflict,(await other.PostAsJsonAsync("/api/migration/confirm",ticket)).StatusCode);
        Assert.Equal(id,(await Read(await actor.GetAsync("/api/me"))).GetProperty("workspaceId").GetInt64());
        Assert.NotEqual(id,(await Read(await other.GetAsync("/api/me"))).GetProperty("workspaceId").GetInt64());
        other.DefaultRequestHeaders.Add("X-Workspace-Id",id.ToString());
        Assert.Equal(HttpStatusCode.Forbidden,(await other.GetAsync("/api/monitors/mine")).StatusCode);
        other.DefaultRequestHeaders.Remove("X-Workspace-Id");
        await Read(await other.PostAsJsonAsync("/api/migration/request",new{email="old-"+email}));
        Assert.Equal(HttpStatusCode.Forbidden,(await other.GetAsync("/api/migration/requests")).StatusCode);
        var reviewer=Client(Token(key,review.ToString(),"review-"+email));
        var rows=await Read(await reviewer.GetAsync("/api/migration/requests"));
        var request=rows.EnumerateArray().Single(x=>x.GetProperty("requestedEmail").GetString()=="old-"+email);
        await Read(await reviewer.PostAsJsonAsync("/api/migration/requests/"+request.GetProperty("id"),new{approve=true}));
        Assert.Equal(secondary,(await Read(await other.GetAsync("/api/me"))).GetProperty("workspaceId").GetInt64());

        var name="qa-"+unique;
        var board=await Read(await actor.PostAsJsonAsync("/api/dashboard-boards",new{name}));
        var boardId=board.GetProperty("id").GetInt64();
        var url="/api/public/boards/"+board.GetProperty("shareToken").GetString();
        Assert.Equal(HttpStatusCode.NotFound,(await guest.GetAsync(url)).StatusCode);
        await Read(await actor.PutAsJsonAsync("/api/dashboard-boards/"+boardId,new{name,isPublished=true,
            profile=new{title="Driftsstatus",color="#086751",groups=new Dictionary<long,string>{{m.Id,"Skole"}}},
            items=new[]{new{monitorId=m.Id,displayLabel="Læring",sortOrder=0}}}));
        var incident=new UptimeDaddy.API.Operations.Incident{WorkspaceId=id,Title="Intern titel",
            StartedAt=DateTime.UtcNow,AlertAt=DateTime.UtcNow,
            Impacts=[new(){MonitorId=m.Id,PathId=m.Paths.Single().Id,StartedAt=DateTime.UtcNow}]};
        incident.Record("Intern kommentar");
        incident.Record("Vi undersøger",publish:true);
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        var page=await Read(await guest.GetAsync(url));
        Assert.Equal("Skole",page.GetProperty("items")[0].GetProperty("group").GetString());
        Assert.Equal("Vi undersøger",page.GetProperty("incidents")[0].GetProperty("entries")[0].GetProperty("message").GetString());
        Assert.DoesNotContain("Intern",page.ToString());
        Assert.DoesNotContain("never-public",page.ToString());
        Assert.DoesNotContain("private",page.ToString());
        Assert.Equal(HttpStatusCode.OK,(await guest.GetAsync(url+"/social")).StatusCode);
        var image=await guest.GetStringAsync(url+"/og-image.svg");
        Assert.Contains("data:image/png;base64,iVBOR",image);
        Assert.Contains("Driftsstatus",image);
        await Read(await guest.PostAsJsonAsync(url+"/subscribe",new{monitorId=m.Id,email}));
        var confirmation=Assert.Single(deliveries);
        var renderer=app.Services.GetRequiredService<EmailTemplateRenderer>();
        using var body=await renderer.BuildBodyAsync(confirmation);
        var parts=Assert.IsType<MimeKit.MultipartRelated>(body);
        Assert.Equal(2,parts.Count);
        Assert.Equal(EmailTemplateRenderer.LogoContentId,parts[1].ContentId);
        var html=Assert.IsType<MimeKit.TextPart>(parts[0]).Text;
        Assert.Contains("cid:"+parts[1].ContentId,html);
        var code=confirmation.HtmlBody.Split("#confirm=")[1].Split('"')[0];
        Assert.Contains("#confirm="+code,html);
        await Read(await guest.PostAsJsonAsync("/api/public/boards/confirm",new{token=code}));
        Assert.True(await db.Subscriptions.AnyAsync(s=>s.MonitorId==m.Id && s.Verified));
        var team=(await Read(await actor.PostAsJsonAsync("/api/workspaces",new{name="Fælles"}))).GetProperty("id").GetInt64();
        actor.DefaultRequestHeaders.Add("X-Workspace-Id",id.ToString());
        var preview=await Read(await actor.GetAsync("/api/transfers/preview"));
        Assert.Equal(m.Id,preview.GetProperty("incidents")[0].GetProperty("monitorIds")[0].GetInt64());
        var transfer=await Read(await actor.PostAsJsonAsync("/api/transfers",new{targetId=team,monitorIds=new[]{m.Id},boardIds=new[]{boardId},copy=false}));
        Assert.Equal("pending",transfer.GetProperty("status").GetString());
        Assert.Equal(id,await db.Monitors.Where(x=>x.Id==m.Id).Select(x=>x.UserId).SingleAsync());
        actor.DefaultRequestHeaders.Remove("X-Workspace-Id");
        actor.DefaultRequestHeaders.Add("X-Workspace-Id",team.ToString());
        Assert.Equal(1,(await Read(await actor.GetAsync("/api/transfers")))[0].GetProperty("openIncidents").GetInt32());
        var decide="/api/transfers/"+transfer.GetProperty("id");
        await Read(await actor.PostAsJsonAsync(decide,new{accept=true}));
        Assert.Equal(HttpStatusCode.Conflict,(await actor.PostAsJsonAsync(decide,new{accept=true})).StatusCode);
        Assert.Equal(team,await db.Monitors.Where(x=>x.Id==m.Id).Select(x=>x.UserId).SingleAsync());
        Assert.Equal(team,await db.DashboardBoards.Where(b=>b.Id==boardId).Select(b=>b.UserId).SingleAsync());
        Assert.Equal("Driftsstatus",(await Read(await guest.GetAsync(url))).GetProperty("title").GetString());
        await Read(await actor.PostAsJsonAsync("/api/transfers",new{targetId=id,monitorIds=new[]{m.Id},copy=true}));
        var copy=await db.Monitors.AsNoTracking().SingleAsync(x=>x.UserId==id);
        Assert.NotEqual(m.Id,copy.Id);
        Assert.False(await db.Subscriptions.AnyAsync(s=>s.MonitorId==copy.Id));
    }
}
