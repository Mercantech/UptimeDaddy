using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Models;

namespace UptimeDaddy.API.Services;

public static class WorkspaceAccess
{
    public static string Token() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    public static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    public static long WorkspaceId(this ClaimsPrincipal user) => long.Parse(user.FindFirst("userId")!.Value);
    public static long ActorId(this ClaimsPrincipal user) => long.Parse(user.FindFirst("actorId")!.Value);
    public static Guid Subject(this ClaimsPrincipal user) => Guid.Parse(user.FindFirst("sub")!.Value);
    public static bool Manager(this ClaimsPrincipal user) => user.FindFirst("role")?.Value is "owner" or "admin";
    public static bool CanReview(this ClaimsPrincipal user, IConfiguration cfg) =>
        (cfg["MIGRATION_REVIEWERS"] ?? "").Split(',',StringSplitOptions.TrimEntries)
            .Any(s=>Guid.TryParse(s,out var id) && user.Subject() == id);

    public static async Task<long> CreateSpace(AppDbContext db, string name, long? owner = null, string? email = null)
    {
        if (string.IsNullOrEmpty(email) || await db.Users.AnyAsync(x=>x.Email.ToLower()==email.ToLower()))
            email = $"{Guid.NewGuid():N}@workspace.invalid";
        var user = new User { Email = email, Fullname = name, PasswordHash = "!" };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.Workspaces.Add(new Workspace {Id = user.Id, Name = owner == null ? "Personligt" : name, Personal = owner == null});
        db.Memberships.Add(new Membership { ActorId = owner ?? user.Id, WorkspaceId = user.Id, Role = "owner" });
        await db.SaveChangesAsync();
        return user.Id;
    }
}

public sealed class WorkspaceScope(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, AppDbContext db)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<IAuthorizeData>() == null ||
            endpoint.Metadata.GetMetadata<IAllowAnonymous>() != null)
        {
            await next(context);
            return;
        }
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true) { context.Response.StatusCode=401;return; }
        var sub = user.Subject();
        var controller = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerName;
        if (controller == "Migration")
        {
            await next(context);
            return;
        }
        var ct = context.RequestAborted;
        var link = await db.AccountLinks.AsNoTracking().SingleOrDefaultAsync(x=>x.Subject==sub,ct);
        if (link == null && context.Request.Path.Equals("/api/me"))
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({BitConverter.ToInt64(sub.ToByteArray())})",ct);
            link = await db.AccountLinks.SingleOrDefaultAsync(x=>x.Subject==sub,ct);
            if (link == null)
            {
                var name = user.FindFirst("name")?.Value ?? user.FindFirst("preferred_username")?.Value ?? "Bruger";
                var email = user.FindFirst("email")?.Value.Trim().ToLowerInvariant() ?? "";
                var id = await WorkspaceAccess.CreateSpace(db,name,null,email);
                link = new AccountLink { Subject=sub,ActorId=id,LastWorkspaceId=id,Email=email,Name=name };
                db.AccountLinks.Add(link);
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        if (link == null) { await Deny(context); return; }

        var requested = context.Request.Headers["X-Workspace-Id"].ToString();
        var bootstrap = context.Request.Path.Equals("/api/me") || context.Request.Path.Equals("/api/workspaces/select");
        var idToUse = link.LastWorkspaceId;
        if (!bootstrap && requested.Length>0 && !long.TryParse(requested,out idToUse))
        { await Deny(context); return; }
        var query = from m in db.Memberships.AsNoTracking()
                    join w in db.Workspaces on m.WorkspaceId equals w.Id
                    where m.ActorId == link.ActorId && w.ClosedAt == null
                    select m;
        var member = await query.FirstOrDefaultAsync(x=>x.WorkspaceId==idToUse,ct);
        if (member==null && bootstrap)
            member = await query.OrderBy(m=>m.WorkspaceId).FirstOrDefaultAsync(ct);
        if (member==null) { await Deny(context);return; }

        var manager = member.Role is "admin" or "owner";
        var canPublish = manager || (member.Role == "operator" && member.CanPublish);
        var write = !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method);
        var denied = controller switch {
            "Discord" or "Email" or "DashboardBoards" or "BoardSettings" => !manager,
            "Monitors" => write && !manager &&
                (member.Role!="operator" || HttpMethods.IsDelete(context.Request.Method)),
            "Measurements" => write,
            _ => false
        };
        if (denied) { await Deny(context);return; }

        // Recreate the application claims from membership. The token can never select its own role.
        context.User = new ClaimsPrincipal(new ClaimsIdentity(new[] {
            new Claim("sub",sub.ToString()), new Claim("actorId",link.ActorId.ToString()),
            new Claim("userId",member.WorkspaceId.ToString()),
            new Claim(ClaimTypes.NameIdentifier, member.WorkspaceId.ToString()),
            new Claim("role",member.Role),new Claim("canPublish",canPublish ? "true":"false"),
            new Claim("email",link.Email), new Claim("name",link.Name)
        },"Mercantec","name","role"));
        context.Response.Headers.CacheControl="private, no-store";
        await next(context);
    }

    private static Task Deny(HttpContext context)
    {
        context.Response.StatusCode=403;
        return context.Response.WriteAsJsonAsync(new{message="Du har ikke adgang til handlingen i dette arbejdsområde."});
    }
}
