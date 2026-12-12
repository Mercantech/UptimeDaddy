using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Models;
using UptimeDaddy.API.Operations;
using UptimeDaddy.API.Services;

namespace UptimeDaddy.API.Controllers;

[ApiController, Authorize, Route("api/transfers")]
public sealed class TransfersController(AppDbContext db, IMqttPublishService mqtt) : ControllerBase
{
    private long Space => User.WorkspaceId();
    private long Actor => User.ActorId();
    public record Proposal(long TargetId, long[] MonitorIds, bool Copy, long[]? BoardIds, long[]? DetachIds);
    public record Answer(bool Accept);

    private async Task<Dependency[]> Relations(long workspaceId) =>
        DutyPlan.Read(await db.OperationsSettings.AsNoTracking().SingleOrDefaultAsync(s=>s.WorkspaceId==workspaceId)).Dependencies;

    [HttpGet("preview")]
    public async Task<IActionResult> Preview()
    {
        if(!User.Manager()) return Forbid();
        var dependencies=await Relations(Space);
        var incidents=await db.Incidents.AsNoTracking().Where(i=>i.WorkspaceId==Space && i.ClosedAt==null)
            .Select(i=>new{i.Id,monitorIds=i.Impacts.Select(x=>x.MonitorId).Distinct().ToArray()}).ToListAsync();
        return Ok(new{dependencies,incidents});
    }

    [HttpGet]
    public async Task<IActionResult> Pending()
    {
        if(!User.Manager()) return Forbid();
        var rows=await db.Handovers.AsNoTracking().Where(x=>x.Status=="pending" && (x.SourceId==Space || x.TargetId==Space))
            .OrderBy(x=>x.RequestedAt).ToListAsync();
        var result=new List<object>();
        foreach(var x in rows)
        {
            var other=x.SourceId==Space?x.TargetId:x.SourceId;
            var name=await db.Workspaces.Where(w=>w.Id==other).Select(w=>w.Name).FirstOrDefaultAsync();
            var labels=await db.Monitors.Where(m=>m.UserId==x.SourceId && x.MonitorIds.Contains(m.Id)).Select(m=>m.BaseUrl).ToListAsync();
            var openIncidents=x.Copy?0:await db.Incidents.CountAsync(i=>i.WorkspaceId==x.SourceId && i.ClosedAt==null &&
                i.Impacts.Any(a=>x.MonitorIds.Contains(a.MonitorId)));
            var dependencyCount=x.Copy?0:(await Relations(x.SourceId)).Count(d=>
                x.MonitorIds.Contains(d.MonitorId) || x.MonitorIds.Contains(d.DependsOn));
            result.Add(new{x.Id,x.RequestedAt,x.Copy,incoming=x.TargetId==Space,other=name,monitors=labels,boards=x.BoardIds.Length,
                openIncidents,dependencyCount});
        }
        return Ok(result);
    }

    [HttpPost]
    public async Task<IActionResult> Start(Proposal p,CancellationToken ct)
    {
        if(!User.Manager()||p.TargetId==Space||p.MonitorIds.Length is 0 or >200) return Forbid();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var target=await db.Memberships.FindAsync([p.TargetId,Actor],ct);
        if(target==null || target.Role=="viewer") return Forbid();
        var ids=p.MonitorIds.Distinct().Order().ToArray();
        if(await db.Monitors.CountAsync(m=>m.UserId==Space && ids.Contains(m.Id),ct)!=ids.Length) return Forbid();
        if(await db.Handovers.AnyAsync(x=>x.SourceId==Space && x.Status=="pending" && x.MonitorIds.Intersect(ids).Any(),ct))
            return Conflict(new{message="Der er allerede en overdragelse i gang."});
        var x=new Handover {SourceId=Space,TargetId=p.TargetId,RequestedBy=Actor,Copy=p.Copy,
            MonitorIds=ids,BoardIds=p.BoardIds??[],DetachIds=p.DetachIds??[]};
        db.Handovers.Add(x);
        var active=!x.Copy && (await db.Incidents.AnyAsync(i=>i.WorkspaceId==Space && i.ClosedAt==null &&
            i.Impacts.Any(a=>ids.Contains(a.MonitorId)),ct) ||
            await db.MonitorIncidentStates.AnyAsync(s=>s.Initialized && !s.LastIsUp && ids.Contains(s.MonitorPath.MonitorId),ct));
        if(active || target.Role is not ("owner" or "admin"))
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Ok(new{x.Id,x.Status});
        }
        return await Complete(x,tx,ct);
    }

    [HttpPost("{id:long}")]
    public async Task<IActionResult> Decide(long id,Answer input,CancellationToken ct)
    {
        if(!User.Manager())return Forbid();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var x=await db.Handovers.SingleOrDefaultAsync(h=>h.Id==id && (h.TargetId==Space || h.SourceId==Space),ct);
        if(x==null)return NotFound();
        if(x.Status!="pending")return Conflict(new{message="Overdragelsen er allerede behandlet."});
        if(input.Accept)
        {
            if(x.TargetId!=Space)return Forbid();
            return await Complete(x,tx,ct);
        }
        x.Status="declined"; x.DecidedBy=Actor;x.DecidedAt=DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new{x.Status});
    }

    private async Task<IActionResult> Complete(Handover x,Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,CancellationToken ct)
    {
        if(!await db.Memberships.AnyAsync(m=>m.WorkspaceId==x.TargetId && m.ActorId==x.RequestedBy && m.Role!="viewer",ct) ||
            !await db.Memberships.AnyAsync(m=>m.WorkspaceId==x.SourceId && m.ActorId==x.RequestedBy &&
            (m.Role=="admin" || m.Role=="owner"),ct) ||
            !await db.Memberships.AnyAsync(m=>m.WorkspaceId==x.TargetId && m.ActorId==Actor &&
            (m.Role=="admin" || m.Role=="owner"),ct)) return Forbid();
        var selected=await db.Monitors.Include(m=>m.Paths).Where(m=>m.UserId==x.SourceId && x.MonitorIds.Contains(m.Id)).ToListAsync(ct);
        if(selected.Count!=x.MonitorIds.Length) return Conflict(new{message="Monitorerne er ændret. Annullér og prøv igen."});
        var urls=selected.Select(m=>m.BaseUrl).ToArray();
        if(await db.Monitors.AnyAsync(m=>m.UserId==x.TargetId && urls.Contains(m.BaseUrl),ct))
            return Conflict(new{message="En adresse findes allerede i det nye arbejdsområde."});
        if(x.Copy)
        {
            selected=selected.Select(m=>new SiteMonitor{UserId=x.TargetId,BaseUrl=m.BaseUrl,IntervalTime=m.IntervalTime,
                Paths=m.Paths.Select(p=>new MonitorPath{Path=p.Path,DisplayLabel=p.DisplayLabel,Keyword=p.Keyword,
                    KeywordMustContain=p.KeywordMustContain,CheckType=p.CheckType,CheckOptions=p.CheckOptions}).ToList()}).ToList();
            db.Monitors.AddRange(selected);
        }
        else
        {
            var boards=await db.DashboardBoards.Include(b=>b.Items).Where(b=>b.UserId==x.SourceId &&
                b.Items.Any(i=>x.MonitorIds.Contains(i.MonitorId))).ToListAsync(ct);
            foreach(var board in boards)
            {
                if(x.BoardIds.Contains(board.Id) && board.Items.All(i=>x.MonitorIds.Contains(i.MonitorId)))
                {
                    if(await db.DashboardBoards.AnyAsync(d=>d.UserId==x.TargetId && d.Name==board.Name,ct))
                        return Conflict(new{message="Navnet på statussiden er allerede i brug i det nye område."});
                    board.UserId=x.TargetId;
                }
                else if(x.DetachIds.Contains(board.Id) && !x.BoardIds.Contains(board.Id))
                {
                    db.DashboardBoardItems.RemoveRange(board.Items.Where(i=>x.MonitorIds.Contains(i.MonitorId)));
                    await db.Subscriptions.Where(s=>s.BoardId==board.Id && x.MonitorIds.Contains(s.MonitorId)).ExecuteDeleteAsync(ct);
                }
                else return Conflict(new{message="Kontrollér statussiderne og vælg, hvilke tjenester der må fjernes."});
            }
            await OperationsTransfer.MoveAsync(db,x.SourceId,x.TargetId,x.MonitorIds,ct);
            var pathIds=selected.SelectMany(m=>m.Paths).Select(p=>p.Id).ToArray();
            await db.DiscordMonitorSubscriptions.Where(s=>pathIds.Contains(s.MonitorPathId)).ExecuteDeleteAsync(ct);
            foreach(var m in selected)
            {
                m.UserId=x.TargetId;
                foreach(var path in m.Paths) path.ConfigVersion++;
            }
        }
        x.DecidedBy=Actor;x.DecidedAt=DateTime.UtcNow;x.Status="accepted";
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var updated=selected.FirstOrDefault(m=>m.Paths.Count>0);
        if(updated!=null)
            await mqtt.PublishMonitorPathCreatedAsync(updated.UserId,updated.Paths.First().Id,updated.BaseUrl,"/",updated.IntervalTime);
        return Ok(new{x.Id,x.Status,ids=selected.Select(m=>m.Id)});
    }
}
