using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Models;

namespace UptimeDaddy.API.Services
{
    // The original illustration is the same for every board. Encode it once per deployment.
    public sealed class BoardMascot
    {
        public string? PngBase64 { get; }

        public BoardMascot(IWebHostEnvironment env)
        {
            var logo = Path.Combine(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"), "logo.png");
            if (File.Exists(logo)) PngBase64 = Convert.ToBase64String(File.ReadAllBytes(logo));
        }
    }

    public sealed record BoardSharePreview(
        string BoardName,
        string DisplayName,
        bool OverallUp,
        string OverallLabel,
        int ComponentCount);

    public sealed class PublicBoardShareService
    {
        private readonly AppDbContext _context;
        private readonly MonitorDashboardService _dashboardService;

        public PublicBoardShareService(AppDbContext context, MonitorDashboardService dashboardService)
        {
            _context = context;
            _dashboardService = dashboardService;
        }

        public async Task<DashboardBoard?> FindAsync(string id, string? host, CancellationToken ct)
        {
            var normalized = id.Trim().ToLowerInvariant();
            var boards = _context.DashboardBoards.AsNoTracking().Include(x=>x.Items).Where(x=>x.IsPublished);
            if (normalized=="by-domain" && host!=null)
            {
                var domain = host.ToLowerInvariant();
                return await boards.FirstOrDefaultAsync(b=>_context.BoardProfiles
                    .Any(p=>p.BoardId==b.Id && p.VerifiedAt!=null && p.Domain==domain),ct);
            }
            return await boards.Where(b=>b.Name==normalized || b.ShareToken==id)
                .OrderByDescending(b=>b.ShareToken==id).FirstOrDefaultAsync(ct);
        }

        public sealed record Component(long MonitorId, string DisplayLabel, string Group, string Status, JsonElement Rollup);
        public async Task<List<Component>> ComponentsAsync(DashboardBoard board, BoardProfile? profile, int hours, CancellationToken ct)
        {
            var requested = board.Items.Select(x=>x.MonitorId).ToArray();
            var ids = await _context.Monitors.Where(m=>m.UserId==board.UserId && requested.Contains(m.Id))
                .Select(m=>m.Id).ToArrayAsync(ct);
            var data = await _dashboardService.GetDashboardMonitorsByIdsLookupAsync(ids,ct,hours);
            var items = new List<Component>();
            foreach (var row in board.Items.OrderBy(x=>x.SortOrder))
            {
                if (!data.TryGetValue(row.MonitorId, out var metric)) continue;
                var rollup = JsonSerializer.SerializeToElement(metric).GetProperty("rollup");
                var status = rollup.GetProperty("maintenanceNow").GetBoolean() ? "maintenance" :
                    rollup.GetProperty("isUp").ValueKind switch
                    {
                        JsonValueKind.True => "up", JsonValueKind.False => "down", _ => "unknown"
                    };
                var label = string.IsNullOrWhiteSpace(row.DisplayLabel) ? $"Tjeneste {items.Count+1}" : row.DisplayLabel;
                items.Add(new(row.MonitorId,label,profile?.Groups.GetValueOrDefault(row.MonitorId)??"",status,rollup));
            }
            return items;
        }

        public static string Status(List<Component> rows) =>
            rows.Count==0 ? "empty" : rows.Any(x=>x.Status=="down") ? "down" :
            rows.Any(x=>x.Status=="maintenance") ? "maintenance" :
            rows.Any(x=>x.Status=="unknown") ? "unknown" : "up";

        public static string Label(string status) => status switch
        {
            "empty"=>"Ingen overvågning", "up"=>"Alle systemer i drift", "maintenance"=>"Vedligeholdelse",
            "down"=>"Driftsforstyrrelser", _=>"Mangler målinger"
        };

        public async Task<BoardSharePreview?> GetSharePreviewAsync(string publicId, CancellationToken cancellationToken = default, string? host = null)
        {
            var board = await FindAsync(publicId,host,cancellationToken);
            if (board == null) return null;
            var profile = await _context.BoardProfiles.AsNoTracking().SingleOrDefaultAsync(p=>p.BoardId==board.Id,cancellationToken);
            var items = await ComponentsAsync(board,profile,24,cancellationToken);
            var status = Status(items);
            return new BoardSharePreview(board.Name,profile?.Title??board.Name,status=="up",Label(status),items.Count);
        }

        public static string BuildSocialHtml(
            BoardSharePreview preview,
            string pageUrl,
            string imageUrl)
        {
            var title = $"{preview.DisplayName} — {preview.OverallLabel}";
            var description =
                $"{preview.ComponentCount} komponent{(preview.ComponentCount == 1 ? "" : "er")} overvåget · Live status via UptimeDaddy";

            var encodedTitle = WebUtility.HtmlEncode(title);
            var encodedDescription = WebUtility.HtmlEncode(description);
            var encodedPageUrl = WebUtility.HtmlEncode(pageUrl);
            var encodedImageUrl = WebUtility.HtmlEncode(imageUrl);
            var encodedBoard = WebUtility.HtmlEncode(preview.DisplayName);

            return $"""
                <!DOCTYPE html>
                <html lang="da">
                <head>
                  <meta charset="utf-8" />
                  <meta name="viewport" content="width=device-width, initial-scale=1" />
                  <title>{encodedTitle}</title>
                  <meta name="description" content="{encodedDescription}" />
                  <meta property="og:type" content="website" />
                  <meta property="og:site_name" content="UptimeDaddy" />
                  <meta property="og:title" content="{encodedTitle}" />
                  <meta property="og:description" content="{encodedDescription}" />
                  <meta property="og:url" content="{encodedPageUrl}" />
                  <meta property="og:image" content="{encodedImageUrl}" />
                  <meta property="og:image:type" content="image/svg+xml" />
                  <meta property="og:image:width" content="1200" />
                  <meta property="og:image:height" content="630" />
                  <meta name="twitter:card" content="summary_large_image" />
                  <meta name="twitter:title" content="{encodedTitle}" />
                  <meta name="twitter:description" content="{encodedDescription}" />
                  <meta name="twitter:image" content="{encodedImageUrl}" />
                  <link rel="canonical" href="{encodedPageUrl}" />
                </head>
                <body style="margin:0;background:#091413;color:#b0e4cc;font-family:system-ui,sans-serif;">
                  <p style="padding:2rem;">Status for <strong>{encodedBoard}</strong> — <a href="{encodedPageUrl}" style="color:#4ea584;">Åbn status page</a></p>
                </body>
                </html>
                """;
        }

        public static string BuildOgImageSvg(BoardSharePreview preview, BoardMascot artwork)
        {
            var name = EscapeSvg(preview.DisplayName);
            var status = EscapeSvg(preview.OverallLabel);
            var components = preview.ComponentCount == 1 ? "1 komponent" : $"{preview.ComponentCount} komponenter";
            var statusColor = preview.OverallUp ? "#0a694d" : "#8a5412";
            var title = BoardTitle(preview.DisplayName);
            // The original PNG includes transparent margins. Keep its 3:2 proportions.
            var mascot = artwork.PngBase64 == null ? "" : $"""
                <image x="558" y="74" width="768" height="512"
                  href="data:image/png;base64,{artwork.PngBase64}"/>
                """;

            return $"""
                <svg xmlns="http://www.w3.org/2000/svg" width="1200" height="630" viewBox="0 0 1200 630" role="img"
                     aria-label="{name} · {status}" font-family="Segoe UI, Arial, sans-serif">
                  <title>{name} · {status}</title>
                  <rect width="1200" height="630" fill="#eff6f2"/>
                  <circle cx="970" cy="315" r="248" fill="#daefe4"/>
                  {mascot}
                  <text x="76" y="113" font-size="26" font-weight="600" letter-spacing="3" fill="#526760">DRIFTSSTATUS</text>
                  {title}
                  <circle cx="92" cy="365" r="14" fill="{statusColor}"/>
                  <text x="124" y="378" font-size="38" font-weight="700" fill="{statusColor}">{status}</text>
                  <text x="76" y="435" font-size="29" fill="#526760">{components}</text>
                  <text x="76" y="554" font-weight="700" font-size="32" fill="#0a694d">Uptime<tspan fill="#132d26">Daddy</tspan></text>
                </svg>
                """;
        }

        private static string BoardTitle(string value)
        {
            // Reserve a separate column for the mascot. Keep accents and emoji together.
            var title = new System.Globalization.StringInfo(value.Trim());
            var lines = new List<string>();
            if (title.LengthInTextElements > 22)
            {
                var first = title.SubstringByTextElements(0, 22);
                var space = first.LastIndexOf(' ');
                if (space > 8) first = first[..space];
                lines.Add(first);
                title = new System.Globalization.StringInfo(title.String[first.Length..].TrimStart());
            }
            lines.Add(title.LengthInTextElements > 22 ? title.SubstringByTextElements(0,21) + "…" : title.String);
            // Conservative glyph widths keep long all-caps names out of the illustration.
            var widest = lines.Max(line => line.Sum(c => c switch
            {
                ' ' or 'i' or 'l' or 'j' => 0.36,
                'm' or 'w' or 'W' or 'M' or 'Æ' or 'æ' or > 'ÿ' => 1.05,
                _ when char.IsUpper(c) => 0.82,
                _ => 0.65
            }));
            var size = Math.Min(72, (int)(660 / Math.Max(1, widest)));
            var top = lines.Count == 1 ? 260 : 211;
            return string.Join("\n", lines.Select((line, i) =>
                $"""<text x="76" y="{top + i * 72}" font-size="{size}" font-weight="700" fill="#132d26">{EscapeSvg(line)}</text>"""));
        }

        private static string EscapeSvg(string value) =>
            WebUtility.HtmlEncode(value)
                .Replace("\"", "&quot;", StringComparison.Ordinal);
    }
}
