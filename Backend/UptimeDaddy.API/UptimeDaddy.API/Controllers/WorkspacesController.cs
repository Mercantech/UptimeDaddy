using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Services;

namespace UptimeDaddy.API.Controllers;

[ApiController, Authorize, Route("api/workspaces")]
public sealed class WorkspacesController(AppDbContext db, IConfiguration config) : ControllerBase
{
    private long Actor => User.ActorId();
    private long Space => User.WorkspaceId();

    [HttpGet("/api/me")]
    public async Task<IActionResult> Me()
    {
        var sub = User.Subject();
        var spaces = await (from m in db.Memberships join w in db.Workspaces on m.WorkspaceId equals w.Id
            where m.ActorId == Actor && w.ClosedAt == null
            orderby w.Personal descending,w.Name
            select new {w.Id,w.Name,w.Personal,m.Role,canPublish=m.Role=="owner"||m.Role=="admin"||m.CanPublish}).ToListAsync();
        var migrationStatus = await db.AccountMigrations.Where(r=>r.Applicant==sub).OrderByDescending(x=>x.Id)
            .Select(r=>r.Status).FirstOrDefaultAsync();
        return Ok(new{id=Actor,email=User.FindFirst("email")!.Value,name=User.FindFirst("name")!.Value,
            workspaceId=Space,workspaces=spaces,canReview=User.CanReview(config),pendingMigration=migrationStatus=="pending",migrationStatus});
    }

    public record SelectRequest(long WorkspaceId);
    public record NewSpace(string Name);
    public record Access(string Role, bool CanPublish);
    public record JoinRequest(string Token);

    [HttpPost("select")]
    public async Task<IActionResult> Select(SelectRequest request)
    {
        if (!await db.Memberships.AnyAsync(m=>m.WorkspaceId==request.WorkspaceId && m.ActorId==Actor))
            return Forbid();
        await db.AccountLinks.Where(x=>x.ActorId==Actor)
            .ExecuteUpdateAsync(set=>set.SetProperty(x=>x.LastWorkspaceId,request.WorkspaceId));
        return Ok(new{workspaceId=request.WorkspaceId});
    }

    [HttpPost]
    public async Task<IActionResult> Create(NewSpace input)
    {
        if (input.Name.Trim().Length is <1 or >80) return BadRequest(new{message="Vælg et navn på 1–80 tegn."});
        await using var tx=await db.Database.BeginTransactionAsync();
        var id=await WorkspaceAccess.CreateSpace(db,input.Name.Trim(),Actor);
        await Select(new(id));
        await tx.CommitAsync();
        return Ok(new{id,workspaceId=id});
    }

    [HttpGet("members")]
    public async Task<IActionResult> Members() => Ok(await (
        from m in db.Memberships join u in db.Users on m.ActorId equals u.Id
        join l in db.AccountLinks on m.ActorId equals l.ActorId into identities
        from l in identities.DefaultIfEmpty()
        where m.WorkspaceId==Space orderby u.Fullname
        select new{id=u.Id,name=l!=null ? l.Name:u.Fullname,email=l!=null?l.Email:u.Email,m.Role,m.CanPublish}
    ).ToListAsync());

    private Task<bool> IsTeam() => db.Workspaces.AnyAsync(w=>w.Id==Space && !w.Personal && w.ClosedAt==null);
    private bool Grantable(string role) => role is "viewer" or "operator" ||
        role=="admin" && User.FindFirst("role")?.Value=="owner";

    [HttpPost("invitations")]
    public async Task<IActionResult> Invite(Access input)
    {
        if (!User.Manager() || !Grantable(input.Role) || !await IsTeam()) return Forbid();
        var token = WorkspaceAccess.Token();
        db.TeamInvites.Add(new TeamInvite {Hash=WorkspaceAccess.Digest(token),WorkspaceId=Space,
            CreatedBy=Actor, Role=input.Role,CanPublish=input.Role=="operator" && input.CanPublish,
            Expires=DateTime.UtcNow.AddDays(3)});
        await db.SaveChangesAsync();
        return Ok(new{token});
    }

    [HttpPost("join")]
    public async Task<IActionResult> Join(JoinRequest input)
    {
        var hash=WorkspaceAccess.Digest(input.Token);
        await using var tx=await db.Database.BeginTransactionAsync();
        var invite=await db.TeamInvites.AsNoTracking().SingleOrDefaultAsync(x=>x.Hash==hash && x.Expires>DateTime.UtcNow);
        if (invite==null || !await db.Memberships.AnyAsync(m=>m.WorkspaceId==invite.WorkspaceId && m.ActorId==invite.CreatedBy
            && (m.Role=="owner" || m.Role=="admin" && invite.Role!="admin")))
            return NotFound(new{message="Invitationen er udløbet eller ugyldig."});
        if (await db.Memberships.AnyAsync(m=>m.WorkspaceId==invite.WorkspaceId&&m.ActorId==Actor))
            return Conflict(new{message="Du er allerede medlem."});
        if (await db.TeamInvites.Where(x=>x.Hash==hash).ExecuteDeleteAsync()!=1) return Conflict();
        db.Memberships.Add(new Membership {WorkspaceId=invite.WorkspaceId,ActorId=Actor,Role=invite.Role,CanPublish=invite.CanPublish});
        await db.SaveChangesAsync();
        await Select(new(invite.WorkspaceId));
        await tx.CommitAsync();
        return Ok(new{id=invite.WorkspaceId,workspaceId=invite.WorkspaceId});
    }

    [HttpPut("members/{id:long}"),HttpDelete("members/{id:long}")]
    public async Task<IActionResult> Change(long id,[FromBody(EmptyBodyBehavior=Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]Access? input)
    {
        if(!User.Manager() || !await IsTeam() || id==Actor) return Forbid();
        await using var tx=await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({Space})");
        var target = await db.Memberships.FindAsync(Space,id);
        var me=await db.Memberships.FindAsync(Space,Actor);
        if(target==null) return NotFound();
        if(me?.Role is not ("owner" or "admin") || target.Role=="owner" || (target.Role=="admin" && me.Role!="owner"))
            return Forbid();
        if (HttpMethods.IsDelete(Request.Method)) db.Memberships.Remove(target);
        else if (input!=null && (Grantable(input.Role) || input.Role=="owner" && me.Role=="owner"))
        {
            if(input.Role=="owner") me.Role="admin";
            target.Role=input.Role;
            target.CanPublish=input.Role=="operator" && input.CanPublish;
        }
        else return Forbid();
        await db.TeamInvites.Where(x=>x.WorkspaceId==Space && x.CreatedBy==id).ExecuteDeleteAsync();
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return NoContent();
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Close(long id)
    {
        if (id!=Space || User.FindFirst("role")?.Value!="owner" || !await IsTeam()) return Forbid();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        if (await db.Monitors.AnyAsync(m=>m.UserId==id) || await db.DashboardBoards.AnyAsync(d=>d.UserId==id) ||
            await db.Handovers.AnyAsync(x=>(x.TargetId==id||x.SourceId==id)&&x.Status=="pending"))
            return Conflict(new{message="Flyt eller fjern monitorer og statussider, og afslut overdragelser først."});
        await db.TeamInvites.Where(x=>x.WorkspaceId==id).ExecuteDeleteAsync();
        await db.Memberships.Where(x=>x.WorkspaceId==id).ExecuteDeleteAsync();
        await db.DiscordReportSchedules.Where(x=>x.UserId==id).ExecuteDeleteAsync();
        await db.Workspaces.Where(x=>x.Id==id).ExecuteUpdateAsync(q=>q.SetProperty(w=>w.ClosedAt,DateTime.UtcNow));
        await tx.CommitAsync();
        return NoContent();
    }
}
