using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Services;

namespace UptimeDaddy.API.Controllers
{
    [ApiController,AllowAnonymous,Route("api/public/boards")]
    public class PublicDashboardsController(AppDbContext db, PublicBoardShareService _shareService,
        IConfiguration _configuration, IEmailService mail, IDataProtectionProvider protection) : ControllerBase
    {
        private bool CanSend => mail.IsConfigured && !string.IsNullOrWhiteSpace(_configuration["Site:PublicBaseUrl"]);

        [HttpGet("{publicId}")]
        public async Task<IActionResult> GetPublishedBoard(string publicId,CancellationToken ct,int hours=24)
        {
            if(hours is not (24 or 168 or 720)) return BadRequest();
            var board=await _shareService.FindAsync(publicId,Request.Host.Host,ct);
            if(board==null) return NotFound();
            var profile=await db.BoardProfiles.AsNoTracking().SingleOrDefaultAsync(p=>p.BoardId==board.Id,ct);
            var items=await _shareService.ComponentsAsync(board,profile,hours,ct);
            var ids=items.Select(i=>i.MonitorId).ToArray();
            var now=DateTime.UtcNow;
            var from=now.AddHours(-hours);
            var status=PublicBoardShareService.Status(items);
            var maintenance=await db.MaintenanceWindows.AsNoTracking()
                .Where(w=>ids.Length>0 && w.WorkspaceId==board.UserId && w.CancelledAt==null && w.EndsAt>=from &&
                    (w.MonitorId==null || ids.Contains(w.MonitorId.Value)))
                .OrderBy(w=>w.StartsAt).Take(100).Select(w=>new{w.Title,w.Description,w.StartsAt,w.EndsAt,w.MonitorId}).ToArrayAsync(ct);
            var incidents=await db.Incidents.AsNoTracking().AsSplitQuery()
                .Where(i=>i.WorkspaceId==board.UserId && i.Published && (i.ClosedAt==null || i.ClosedAt>=from) &&
                    i.Impacts.Any(x=>ids.Contains(x.MonitorId)) && i.Entries.Any(e=>e.IsPublic))
                .OrderByDescending(i=>i.StartedAt).Take(100)
                .Select(i=>new{
                    resolvedAt=i.RecoveredAt,
                    monitorIds=i.Impacts.Where(x=>ids.Contains(x.MonitorId)).Select(x=>x.MonitorId).Distinct().ToArray(),
                    entries=i.Entries.Where(x=>x.IsPublic).OrderByDescending(x=>x.CreatedAt)
                        .Select(x=>new{x.CreatedAt,x.Message}).ToArray()
                }).ToListAsync(ct);
            return Ok(new{board.Name,title=profile?.Title??board.Name,color=profile?.Color??"#086751",logo=profile?.Logo,
                status,overallStatus=status=="up"?"operational":status,overallLabel=PublicBoardShareService.Label(status),
                updatedAt=now,items,maintenance,incidents,subscriptionsEnabled=CanSend});
        }

        public record SignUp(long MonitorId,string Email);
        public record Verification(string Token);

        [HttpPost("{publicId}/subscribe"),EnableRateLimiting("subscriptions")]
        public async Task<IActionResult> Subscribe(string publicId, SignUp input, CancellationToken ct)
        {
            if(!CanSend) return StatusCode(503,new{message="E-mail er ikke konfigureret."});
            var email=input.Email.Trim().ToLowerInvariant();
            if(email.Length>254 || !MailAddress.TryCreate(email,out var parsed) || parsed.Address!=email)
                return BadRequest(new{message="Angiv en gyldig e-mailadresse."});
            var board=await _shareService.FindAsync(publicId,Request.Host.Host,ct);
            if(board==null || !board.Items.Any(x=>x.MonitorId==input.MonitorId) ||
                !await db.Monitors.AnyAsync(m=>m.Id==input.MonitorId && m.UserId==board.UserId,ct)) return NotFound();
            var now=DateTime.UtcNow;
            var row=await db.Subscriptions.FirstOrDefaultAsync(s=>s.MonitorId==input.MonitorId && s.BoardId==board.Id && s.Email==email,ct);
            if(row is {Verified:true} || row?.RequestedAt>now.AddMinutes(-5) ||
                await db.Subscriptions.CountAsync(x=>x.Email==email && x.RequestedAt>now.AddHours(-1),ct)>=10) return Accepted();
            if(row==null)
            {
                row=new Subscription{Email=email,BoardId=board.Id,MonitorId=input.MonitorId};
                db.Subscriptions.Add(row);
            }
            var token=WorkspaceAccess.Token();
            row.RequestedAt=now;
            row.Confirmation=WorkspaceAccess.Digest(token);
            try { await db.SaveChangesAsync(ct); }
            catch(DbUpdateException ex) when(ex.InnerException is Npgsql.PostgresException {SqlState:"23505"}) { return Accepted(); }
            var link=BuildBoardPageUrl(board.ShareToken)+"#confirm="+token;
            var label=board.Items.Single(x=>x.MonitorId==input.MonitorId).DisplayLabel??board.Name;
            try
            {
                await mail.SendAsync(new EmailMessage{ToAddress=email,Subject="Bekræft dit abonnement på driftsstatus",
                    HtmlBody=$"<p>Du har bedt om besked om {WebUtility.HtmlEncode(label)}.</p><p><a href=\"{WebUtility.HtmlEncode(link)}\">Bekræft inden 24 timer</a></p><p>Ignorér mailen, hvis du ikke har tilmeldt dig.</p>"},ct);
            }
            catch(Exception) when(!ct.IsCancellationRequested)
            {
                await db.Subscriptions.Where(x=>x.Id==row.Id && !x.Verified).ExecuteDeleteAsync(ct);
                return StatusCode(503,new{message="Bekræftelsen kunne ikke sendes. Prøv senere."});
            }
            return Accepted();
        }

        [HttpPost("confirm")]
        public async Task<IActionResult> Confirm(Verification input,CancellationToken ct)
        {
            if(input.Token.Length!=43) return BadRequest();
            var digest=WorkspaceAccess.Digest(input.Token);
            var cutoff=DateTime.UtcNow.AddDays(-1);
            var count=await db.Subscriptions.Where(s=>s.Confirmation==digest && !s.Verified && s.RequestedAt>cutoff &&
                db.DashboardBoards.Any(b=>b.Id==s.BoardId && b.IsPublished && b.Items.Any(i=>i.MonitorId==s.MonitorId)))
                .ExecuteUpdateAsync(set=>set.SetProperty(s=>s.Verified,true).SetProperty(s=>s.Confirmation,""),ct);
            return count==1?NoContent():BadRequest(new{message="Linket er udløbet eller allerede brugt."});
        }

        [HttpPost("unsubscribe")]
        public async Task<IActionResult> Unsubscribe(Verification input,CancellationToken ct)
        {
            try
            {
                if(input.Token.Length>512 || !long.TryParse(protection.CreateProtector("unsubscribe.v2").Unprotect(input.Token),out var id))
                    return BadRequest();
                await db.Subscriptions.Where(s=>s.Id==id).ExecuteDeleteAsync(ct);
                return NoContent();
            }
            catch(CryptographicException) { return BadRequest(new{message="Afmeldingslinket er ugyldigt."}); }
        }

        [HttpGet("{publicId}/social")]
        [AllowAnonymous]
        [Produces("text/html")]
        public async Task<IActionResult> GetSocialPreview(string publicId)
        {
            var preview = await _shareService.GetSharePreviewAsync(publicId, HttpContext.RequestAborted, Request.Host.Host);
            if (preview == null)
                return NotFound();

            var pageUrl = BuildBoardPageUrl(preview.BoardName);
            var imageUrl = BuildOgImageUrl(publicId);
            var html = PublicBoardShareService.BuildSocialHtml(preview, pageUrl, imageUrl);
            return Content(html, "text/html; charset=utf-8");
        }

        [HttpGet("{publicId}/og-image.svg")]
        [AllowAnonymous]
        [Produces("image/svg+xml")]
        [ResponseCache(Duration = 120, Location = ResponseCacheLocation.Any)]
        public async Task<IActionResult> GetOgImage(string publicId, [FromServices] BoardMascot mascot)
        {
            var preview = await _shareService.GetSharePreviewAsync(publicId, HttpContext.RequestAborted, Request.Host.Host);
            if (preview == null)
                return NotFound();

            var svg = PublicBoardShareService.BuildOgImageSvg(preview, mascot);
            return Content(svg, "image/svg+xml; charset=utf-8");
        }

        private string BuildBoardPageUrl(string publicId)
        {
            var baseUrl = _configuration["Site:PublicBaseUrl"]?.TrimEnd('/');
            if (string.IsNullOrWhiteSpace(baseUrl))
                baseUrl = $"{Request.Scheme}://{Request.Host}";

            return $"{baseUrl}/b/{Uri.EscapeDataString(publicId)}";
        }

        private string BuildOgImageUrl(string publicId)
        {
            var apiBase = _configuration["Site:ApiPublicBaseUrl"]?.TrimEnd('/');
            if (string.IsNullOrWhiteSpace(apiBase))
                apiBase = $"{Request.Scheme}://{Request.Host}/api";

            return $"{apiBase}/public/boards/{Uri.EscapeDataString(publicId)}/og-image.svg";
        }

    }
}
