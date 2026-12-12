using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.Net;
using UptimeDaddy.API.Data;

namespace UptimeDaddy.API.Services;

public interface ISubscriberNotifier
{
    Task NotifyAsync(long workspaceId,long[] monitorIds,string title,string message,string eventId,CancellationToken ct);
}

public sealed class SubscriberNotifier(AppDbContext db) : ISubscriberNotifier
{
    public async Task NotifyAsync(long workspaceId,long[] monitorIds,string title,string message,string eventId,CancellationToken ct)
    {
        var ids = await (from s in db.Subscriptions
            join b in db.DashboardBoards on s.BoardId equals b.Id
            where s.Verified && b.IsPublished && b.UserId==workspaceId && monitorIds.Contains(s.MonitorId)
                && b.Items.Any(i=>i.MonitorId==s.MonitorId)
            select s.Id).ToArrayAsync(ct);
        foreach (var id in ids)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "SubscriberMails" ("SubscriptionId","EventId","Title","Message","Attempts","RetryAt")
                VALUES ({id},{eventId},{title},{message},0,now())
                ON CONFLICT ("SubscriptionId","EventId") DO NOTHING
                """, ct);
    }
}

public sealed class SubscriberOutbox(IServiceScopeFactory scopes,ILogger<SubscriberOutbox> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await DeliverAsync(stoppingToken)) await Task.Delay(TimeSpan.FromSeconds(8),stoppingToken);
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){return;}
            catch(Exception ex)
            {
                logger.LogWarning("Abonnentkøen afventer nyt forsøg ({Type}).",ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(20),stoppingToken);
            }
        }
    }

    private async Task<bool> DeliverAsync(CancellationToken ct)
    {
        await using var scope=scopes.CreateAsyncScope();
        var services=scope.ServiceProvider;
        var mail=services.GetRequiredService<IEmailService>();
        var site=services.GetRequiredService<IConfiguration>()["Site:PublicBaseUrl"]?.TrimEnd('/');
        if(!mail.IsConfigured || string.IsNullOrEmpty(site)) return false;
        var db=services.GetRequiredService<AppDbContext>();
        var now=DateTime.UtcNow;
        var item=await db.SubscriberMails.AsNoTracking().Where(m=>m.SentAt==null && m.RetryAt<=now && m.Attempts<8)
            .OrderBy(m=>m.Id).FirstOrDefaultAsync(ct);
        if(item==null) return false;
        var claimed=await db.SubscriberMails.Where(x=>x.Id==item.Id && x.SentAt==null && x.RetryAt<=now)
            .ExecuteUpdateAsync(set=>set.SetProperty(x=>x.Attempts,x=>x.Attempts+1)
              .SetProperty(x=>x.RetryAt,now.AddMinutes(2<<item.Attempts)),ct);
        if (claimed==0) return true;
        var row=await (from s in db.Subscriptions join b in db.DashboardBoards on s.BoardId equals b.Id
            join i in db.DashboardBoardItems on new {s.BoardId,s.MonitorId} equals new {BoardId=i.DashboardBoardId,i.MonitorId}
            where s.Id==item.SubscriptionId && b.IsPublished && s.Verified
            select new {s.Id,s.Email,b.ShareToken,i.DisplayLabel}).SingleOrDefaultAsync(ct);
        if(row!=null)
        {
            var code=services.GetRequiredService<IDataProtectionProvider>().CreateProtector("unsubscribe.v2").Protect(row.Id.ToString());
            var link=site+"/b/"+Uri.EscapeDataString(row.ShareToken);
            static string Enc(string text)=>WebUtility.HtmlEncode(text);
            var label=Enc(row.DisplayLabel??"Driftsstatus");
            await mail.SendAsync(new EmailMessage {ToAddress=row.Email, Subject="Driftsstatus · UptimeDaddy",
                HtmlBody=$"<h2>{label}</h2><p>{Enc(item.Title)}</p><p>{Enc(item.Message)}</p><a href=\"{Enc(link)}\">Vis status</a> · <a href=\"{Enc(link)}#unsubscribe={Uri.EscapeDataString(code)}\">Afmeld</a>"},ct);
        }
        await db.SubscriberMails.Where(x=>x.Id==item.Id).ExecuteUpdateAsync(set=>set.SetProperty(x=>x.SentAt,DateTime.UtcNow),ct);
        return true;
    }
}
