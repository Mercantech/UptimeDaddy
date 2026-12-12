using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.DTOs;
using UptimeDaddy.API.Models;
using UptimeDaddy.API.Services;

namespace UptimeDaddy.API.Controllers
{
    [ApiController]
    [Route("api/dashboard-boards")]
    [Authorize]
    public class DashboardBoardsController : ControllerBase
    {
        private readonly AppDbContext _context;

        public DashboardBoardsController(AppDbContext context)
        {
            _context = context;
        }

        private bool TryGetUserId(out long userId)
        {
            userId = 0;
            var raw = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            return !string.IsNullOrWhiteSpace(raw) && long.TryParse(raw, out userId);
        }

        /// <summary>Dashboard-navn bruges som unikt ID pr. bruger (gemmes normaliseret).</summary>
        private static string NormalizeBoardName(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;
            return raw.Trim().ToLowerInvariant();
        }

        private async Task<bool> BoardNameTakenAsync(long userId, string normalizedName, long? excludeBoardId = null)
        {
            if (string.IsNullOrEmpty(normalizedName))
                return false;

            return await _context.DashboardBoards
                .AsNoTracking()
                .AnyAsync(b =>
                    b.UserId == userId
                    && b.Name == normalizedName
                    && (!excludeBoardId.HasValue || b.Id != excludeBoardId.Value));
        }

        /// <summary>Andet board har samme navn og er allerede publiceret (entydigt offentligt ID).</summary>
        private async Task<bool> PublishedBoardNameTakenByOtherAsync(string normalizedName, long excludeBoardId)
        {
            if (string.IsNullOrEmpty(normalizedName))
                return false;

            return await _context.DashboardBoards
                .AsNoTracking()
                .AnyAsync(b =>
                    b.Name == normalizedName && b.IsPublished && b.Id != excludeBoardId);
        }

        [HttpGet]
        public async Task<IActionResult> List()
        {
            if (!TryGetUserId(out var userId))
                return Unauthorized("Kunne ikke finde bruger-id i token.");

            var boards = await _context.DashboardBoards
                .AsNoTracking()
                .Where(b => b.UserId == userId)
                .OrderByDescending(b => b.UpdatedAt)
                .Select(b => new
                {
                    b.Id,
                    b.Name,
                    b.ShareToken,
                    b.IsPublished,
                    b.CreatedAt,
                    b.UpdatedAt,
                    itemCount = b.Items.Count,
                })
                .ToListAsync();

            return Ok(boards);
        }

        [HttpGet("{id:long}")]
        public async Task<IActionResult> GetById(long id)
        {
            if (!TryGetUserId(out var userId))
                return Unauthorized("Kunne ikke finde bruger-id i token.");

            var board = await _context.DashboardBoards
                .AsNoTracking()
                .Include(b => b.Items)
                .Where(b => b.Id == id && b.UserId == userId)
                .FirstOrDefaultAsync();

            if (board == null)
                return NotFound("Board blev ikke fundet.");

            var ordered = board.Items.OrderBy(i => i.SortOrder).ToList();

            var profile = await _context.BoardProfiles.AsNoTracking().SingleOrDefaultAsync(p=>p.BoardId==board.Id);
            return Ok(new
            {
                profile = profile ?? new BoardProfile {BoardId=id,Title=board.Name},
                board.Id,
                board.Name,
                board.ShareToken,
                board.IsPublished,
                board.CreatedAt,
                board.UpdatedAt,
                items = ordered.Select(i => new
                {
                    i.Id,
                    i.MonitorId,
                    i.SortOrder,
                    i.DisplayLabel,
                }),
            });
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] CreateDashboardBoardDto? dto)
        {
            if (!TryGetUserId(out var userId))
                return Unauthorized("Kunne ikke finde bruger-id i token.");

            var name = NormalizeBoardName(dto?.Name);
            if (string.IsNullOrEmpty(name) || name=="by-domain" || name.Length>100 || name.IndexOfAny(['/','?','#','\\'])>=0)
                return BadRequest(new { message = "Vælg en gyldig adresse på op til 100 tegn." });

            if (await BoardNameTakenAsync(userId, name))
                return Conflict(new { message = $"Dashboard-ID \"{name}\" findes allerede. Vælg et andet navn." });

            var now = DateTime.UtcNow;

            var board = new DashboardBoard
            {
                UserId = userId,
                Name = name,
                ShareToken = ShareTokenGenerator.CreateToken(),
                IsPublished = false,
                CreatedAt = now,
                UpdatedAt = now,
            };

            _context.DashboardBoards.Add(board);
            await _context.SaveChangesAsync();

            return Ok(new
            {
                board.Id,
                board.Name,
                board.ShareToken,
                board.IsPublished,
                board.CreatedAt,
                board.UpdatedAt,
                items = Array.Empty<object>(),
            });
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] UpdateDashboardBoardDto dto)
        {
            if (!TryGetUserId(out var userId))
                return Unauthorized("Kunne ikke finde bruger-id i token.");

            if (dto == null)
                return BadRequest("Body mangler.");

            var name = NormalizeBoardName(dto.Name);
            if (string.IsNullOrEmpty(name) || name=="by-domain" || name.Length>100 || name.IndexOfAny(['/','?','#','\\'])>=0)
                return BadRequest(new { message = "Vælg en gyldig adresse på op til 100 tegn." });

            var board = await _context.DashboardBoards
                .Include(b => b.Items)
                .FirstOrDefaultAsync(b => b.Id == id && b.UserId == userId);

            if (board == null)
                return NotFound("Board blev ikke fundet.");

            if (await BoardNameTakenAsync(userId, name, board.Id))
                return Conflict(new { message = $"Dashboard-ID \"{name}\" findes allerede. Vælg et andet navn." });

            if (dto.IsPublished && await PublishedBoardNameTakenByOtherAsync(name, board.Id))
                return Conflict(new
                {
                    message =
                        "Dette Dashboard-ID bruges allerede af et andet publiceret board. Omdøb dit board eller afpublicér det andet først.",
                });

            var itemDtos = dto.Items ?? new List<DashboardBoardItemUpdateDto>();
            var monitorIds = itemDtos.Select(i => i.MonitorId).Distinct().ToList();

            if (monitorIds.Count != itemDtos.Count)
                return BadRequest("Samme monitor må ikke forekomme flere gange.");

            if (monitorIds.Count > 0)
            {
                var owned = await _context.Monitors
                    .Where(m => m.UserId == userId && monitorIds.Contains(m.Id))
                    .Select(m => m.Id)
                    .ToListAsync();

                if (owned.Count != monitorIds.Count)
                    return BadRequest("Et eller flere monitors tilhører ikke dig.");
            }

            if (itemDtos.Any(i=>i.DisplayLabel?.Length>100))
                return BadRequest(new{message="Et tjenestenavn må højst have 100 tegn."});

            if(dto.Profile is { } input)
            {
                var domain = string.IsNullOrWhiteSpace(input.Domain) ? null : input.Domain.Trim().ToLowerInvariant();
                if (domain!=null && (domain.Length>240 || !domain.Contains('.') || Uri.CheckHostName(domain)!=UriHostNameType.Dns
                    || !Regex.IsMatch(domain,@"^[a-z0-9][a-z0-9.-]*[a-z0-9]$")))
                    return BadRequest(new{message="Skriv domænet uden protokol og sti."});
                var color=input.Color??"#086751";
                if (!Regex.IsMatch(color, @"\A#[0-9a-fA-F]{6}\z") || input.Title?.Length>100 ||
                    input.Groups?.Values.Any(v=>v==null || v.Length>80)==true || !ValidLogo(input.Logo))
                    return BadRequest(new{message="Kontrollér titel, gruppe, farvekode og logo. Vælg et PNG-, JPEG- eller WebP-billede på højst 200 KB."});

                var profile=await _context.BoardProfiles.SingleOrDefaultAsync(x=>x.BoardId==id);
                if(profile==null)
                {
                    profile=new BoardProfile{BoardId=id};
                    _context.BoardProfiles.Add(profile);
                }
                if(profile.Domain!=domain)
                {
                    profile.Domain=domain;
                    profile.VerifiedAt=null;
                    profile.Challenge=domain==null ? null : WorkspaceAccess.Token();
                }
                profile.Title=string.IsNullOrWhiteSpace(input.Title)?name:input.Title.Trim();
                profile.Color=color;
                profile.Logo=string.IsNullOrEmpty(input.Logo)?null:input.Logo;
                profile.Groups=(input.Groups??[]).Where(x=>monitorIds.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value.Trim());
            }
            var removed=await _context.Subscriptions.Where(s=>s.BoardId==id && !monitorIds.Contains(s.MonitorId)).ToListAsync();
            _context.Subscriptions.RemoveRange(removed);
            board.Name = name;
            board.IsPublished = dto.IsPublished;
            board.UpdatedAt = DateTime.UtcNow;

            _context.DashboardBoardItems.RemoveRange(board.Items);

            var order = 0;
            foreach (var row in itemDtos.OrderBy(i => i.SortOrder))
            {
                _context.DashboardBoardItems.Add(new DashboardBoardItem
                {
                    DashboardBoardId = board.Id,
                    MonitorId = row.MonitorId,
                    SortOrder = order++,
                    DisplayLabel = string.IsNullOrWhiteSpace(row.DisplayLabel) ? null : row.DisplayLabel.Trim(),
                });
            }

            await _context.SaveChangesAsync();

            return await GetById(id);
        }

        private static bool ValidLogo(string? uri)
        {
            if (string.IsNullOrEmpty(uri)) return true;
            if (uri.Length>274000 || uri.IndexOf(',') is < 1 or > 40) return false;
            var parts=uri.Split(',',2);
            Span<byte> bytes=new byte[204800];
            if (!Convert.TryFromBase64String(parts[1],bytes,out var size) || size<12) return false;
            return parts[0] switch
            {
                "data:image/png;base64" => bytes[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}),
                "data:image/jpeg;base64" => bytes[..3].SequenceEqual(new byte[]{255,216,255}),
                "data:image/webp;base64" => bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8),
                _ => false
            };
        }

        [HttpPost("{id:long}/verify")]
        public async Task<IActionResult> Verify(long id,[FromServices] IHttpClientFactory clients,CancellationToken ct)
        {
            var owner=User.WorkspaceId();
            var profile=await _context.BoardProfiles.AsNoTracking().FirstOrDefaultAsync(p=>p.BoardId==id &&
                _context.DashboardBoards.Any(b=>b.Id==id && b.UserId==owner),ct);
            if(profile?.Domain==null || profile.Challenge==null) return NotFound();
            var key="_uptimedaddy."+profile.Domain;
            using var client=clients.CreateClient();
            client.Timeout=TimeSpan.FromSeconds(6);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/dns-json");
            try
            {
                var result=await client.GetFromJsonAsync<JsonElement>("https://cloudflare-dns.com/dns-query?type=TXT&name="+Uri.EscapeDataString(key),ct);
                if(!result.TryGetProperty("Answer",out var records) || !records.EnumerateArray().Any(a=>
                    a.GetProperty("type").GetInt32()==16 &&
                    a.GetProperty("name").GetString()?.TrimEnd('.')==key &&
                    a.GetProperty("data").GetString()?.Trim('"')==profile.Challenge))
                    return BadRequest(new{message="TXT-posten er endnu ikke synlig. Kontrollér navn og værdi, og prøv igen."});
                var changed=await _context.BoardProfiles.Where(p=>p.BoardId==id && p.Challenge==profile.Challenge &&
                    _context.DashboardBoards.Any(b=>b.Id==id && b.UserId==owner))
                    .ExecuteUpdateAsync(set=>set.SetProperty(p=>p.VerifiedAt,DateTime.UtcNow),ct);
                return changed==1?await GetById(id):Conflict();
            }
            catch(Npgsql.PostgresException ex) when(ex.SqlState=="23505")
            {return Conflict(new{message="Domænet er allerede knyttet til en statusside."});}
            catch(Exception ex) when(ex is HttpRequestException or JsonException or TaskCanceledException)
            {return StatusCode(503,new{message="DNS kunne ikke kontrolleres lige nu."});}
        }

        [HttpDelete("{id:long}")]
        public async Task<IActionResult> Delete(long id)
        {
            if (!TryGetUserId(out var userId))
                return Unauthorized("Kunne ikke finde bruger-id i token.");

            var board = await _context.DashboardBoards
                .FirstOrDefaultAsync(b => b.Id == id && b.UserId == userId);

            if (board == null)
                return NotFound("Board blev ikke fundet.");

            _context.DashboardBoards.Remove(board);
            await _context.SaveChangesAsync();

            return NoContent();
        }
    }
}
