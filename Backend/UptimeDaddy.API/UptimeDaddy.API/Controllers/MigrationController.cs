using System.IdentityModel.Tokens.Jwt;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Services;

namespace UptimeDaddy.API.Controllers;

[ApiController, Authorize, Route("api/migration")]
public sealed class MigrationController(AppDbContext db, IConfiguration config) : ControllerBase
{
    public record ConfirmInput(string Ticket);
    public record RequestInput(string Email);
    public record Decision(bool Approve);

    // Only the transition endpoint understands legacy sessions. It never issues a login token.
    [AllowAnonymous, HttpPost("begin")]
    public async Task<IActionResult> Begin()
    {
        var key=config["LEGACY_JWT_SECRET"];
        var auth=Request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(key) || !auth.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase))
            return Unauthorized();
        var result = await new JwtSecurityTokenHandler { MapInboundClaims=false }.ValidateTokenAsync(
            auth[7..], new TokenValidationParameters {
                ValidateLifetime=true, RequireExpirationTime=true, ClockSkew=TimeSpan.Zero,
                ValidAlgorithms=[SecurityAlgorithms.HmacSha256], ValidateIssuerSigningKey=true,
                IssuerSigningKey=new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
                ValidateAudience=false, ValidateIssuer=!string.IsNullOrWhiteSpace(config["LEGACY_JWT_ISSUER"]),
                ValidIssuer=config["LEGACY_JWT_ISSUER"]
            });
        if(!result.IsValid || result.ClaimsIdentity.FindFirst("tokenType")?.Value!="access" ||
            !long.TryParse(result.ClaimsIdentity.FindFirst("sub")?.Value,out var id) ||
            result.ClaimsIdentity.FindFirst("userId")?.Value!=id.ToString()) return Unauthorized();
        var email=await db.Users.Where(u=>u.Id==id).Select(u=>u.Email).FirstOrDefaultAsync();
        if (email==null || !await Available(id)) return Conflict(new{message="Kontoen kræver manuel behandling."});
        var ticket=WorkspaceAccess.Token();
        var expiry = DateTime.UtcNow.AddMinutes(10);
        db.AccountMigrations.Add(new AccountMigration{OriginalId=id,RequestedEmail=email,TicketHash=WorkspaceAccess.Digest(ticket),
            Status="started",Expires=result.SecurityToken.ValidTo < expiry ? result.SecurityToken.ValidTo : expiry});
        await db.SaveChangesAsync();
        return Ok(new{ticket,email});
    }

    private async Task<bool> Available(long id) =>
        await db.Workspaces.AnyAsync(w=>w.Id==id && w.Personal && w.ClosedAt==null) &&
        !await db.AccountLinks.AnyAsync(m=>m.ActorId==id) &&
        !await db.AccountMigrations.AnyAsync(m=>m.OriginalId==id && m.Status=="approved");

    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm(ConfirmInput input)
    {
        var sub=User.Subject();
        var hash=WorkspaceAccess.Digest(input.Ticket);
        await using var tx=await db.Database.BeginTransactionAsync();
        await Lock();
        var attempt=await db.AccountMigrations.SingleOrDefaultAsync(x=>x.TicketHash==hash);
        if(attempt?.Status=="approved" && attempt.Applicant==sub) return Ok(new{status="approved"});
        if(attempt?.Status!="started" || attempt.Expires<=DateTime.UtcNow || attempt.OriginalId is not long id ||
           !await Available(id) || await db.AccountLinks.AnyAsync(m=>m.Subject==sub))
            return Conflict(new{message="Brug manuel godkendelse i dine indstillinger."});
        var user=await db.Users.SingleAsync(u=>u.Id==id);
        db.AccountLinks.Add(new AccountLink { Subject=sub,ActorId=id,LastWorkspaceId=id,
            Name=User.FindFirst("name")?.Value??user.Fullname,Email=User.FindFirst("email")?.Value??user.Email });
        attempt.Applicant=sub;
        attempt.DecisionAt=DateTime.UtcNow;
        attempt.Status="approved";
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new{status="approved"});
    }
    private Task Lock()=>db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(636738192001)");

    [HttpPost("request")]
    public async Task<IActionResult> Submit(RequestInput input)
    {
        var email=input.Email.Trim().ToLowerInvariant();
        if(email.Length>254 || !System.Net.Mail.MailAddress.TryCreate(email,out _)) return BadRequest(new{message="Angiv din tidligere e-mailadresse."});
        var sub=User.Subject();
        await using var tx=await db.Database.BeginTransactionAsync();
        await Lock();
        if(!await db.AccountLinks.AnyAsync(m=>m.Subject==sub)) return Forbid();
        if(await db.AccountMigrations.AnyAsync(x=>x.Applicant==sub && x.Status!="rejected"))
            return Conflict(new{message="Din anmodning er allerede registreret."});
        var matches=await db.Users.Where(u=>u.Email.ToLower()==email).Select(u=>u.Id).Take(2).ToArrayAsync();
        db.AccountMigrations.Add(new AccountMigration{Applicant=sub,RequestedEmail=email,
            OriginalId=matches.Length==1 ? matches[0] : null});
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new{status="pending"});
    }

    [HttpGet("requests")]
    public async Task<IActionResult> List()
    {
        if(!User.CanReview(config)) return Forbid();
        return Ok(await (from r in db.AccountMigrations join l in db.AccountLinks on r.Applicant equals l.Subject
            where r.Status=="pending" orderby r.CreatedAt
            select new {r.Id,l.Email,l.Name,r.RequestedEmail,r.CreatedAt}).ToListAsync());
    }

    [HttpPost("requests/{id:long}")]
    public async Task<IActionResult> Decide(long id,Decision input)
    {
        if (!User.CanReview(config)) return Forbid();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        await Lock();
        var r=await db.AccountMigrations.SingleOrDefaultAsync(x=>x.Id==id && x.Status=="pending");
        if (r==null) return NotFound();
        if (r.Applicant==User.Subject()) return Forbid();
        if(input.Approve)
        {
            if(r.OriginalId is not long previous || !await Available(previous))
                return Conflict(new{message="Ingen entydig, ledig konto. Kontrollér ejerskabet manuelt."});
            var applicant=await db.AccountLinks.SingleAsync(l=>l.Subject==r.Applicant);
            var original=await db.Memberships.SingleAsync(m=>m.WorkspaceId==previous && m.ActorId==previous);
            // Keep the new actor and any team memberships. Preserve work created during review.
            var temporary=await db.Workspaces.SingleAsync(w=>w.Id==applicant.ActorId);
            temporary.Personal=false;
            temporary.Name="Arbejde før sammenkobling";
            var temporaryId=temporary.Id;
            if(!await db.Monitors.AnyAsync(m=>m.UserId==temporaryId) && !await db.DashboardBoards.AnyAsync(d=>d.UserId==temporaryId))
            {
                temporary.ClosedAt=DateTime.UtcNow;
                await db.Memberships.Where(m=>m.WorkspaceId==temporaryId).ExecuteDeleteAsync();
            }
            db.Memberships.Remove(original);
            db.Memberships.Add(new Membership { ActorId=applicant.ActorId,WorkspaceId=previous,Role="owner" });
            applicant.LastWorkspaceId=previous;
        }
        r.Status=input.Approve?"approved":"rejected";
        r.ReviewedBy=User.Subject();
        r.DecisionAt=DateTime.UtcNow;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new{status=r.Status});
    }
}
