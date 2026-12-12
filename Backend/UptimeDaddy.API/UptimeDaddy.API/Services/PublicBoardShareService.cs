using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Models;

namespace UptimeDaddy.API.Services
{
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

        public static string BuildOgImageSvg(BoardSharePreview preview)
        {
            var boardName = EscapeSvg(preview.DisplayName.Length>22 ? preview.DisplayName[..21]+"…" : preview.DisplayName);
            var statusLabel = EscapeSvg(preview.OverallLabel);
            var componentLabel = EscapeSvg($"{preview.ComponentCount} komponenter");
            var statusColor = preview.OverallUp ? "#4ea584" : "#d4a054";
            var statusGlow = preview.OverallUp ? "#1f8b68" : "#8a5a2f";

            return $"""
                <svg xmlns="http://www.w3.org/2000/svg" width="1200" height="630" viewBox="0 0 1200 630" role="img" aria-label="UptimeDaddy status for {boardName}">
                  <defs>
                    <linearGradient id="bg" x1="0%" y1="0%" x2="100%" y2="100%">
                      <stop offset="0%" stop-color="#091413"/>
                      <stop offset="55%" stop-color="#0b1d19"/>
                      <stop offset="100%" stop-color="#0f1f1c"/>
                    </linearGradient>
                    <linearGradient id="accent" x1="0%" y1="0%" x2="100%" y2="0%">
                      <stop offset="0%" stop-color="#1f8b68"/>
                      <stop offset="100%" stop-color="#408a71"/>
                    </linearGradient>
                    <filter id="glow" x="-20%" y="-20%" width="140%" height="140%">
                      <feGaussianBlur stdDeviation="12" result="blur"/>
                      <feMerge>
                        <feMergeNode in="blur"/>
                        <feMergeNode in="SourceGraphic"/>
                      </feMerge>
                    </filter>
                  </defs>
                  <rect width="1200" height="630" fill="url(#bg)"/>
                  <rect x="28" y="28" width="1144" height="574" rx="28" fill="none" stroke="#2f6d59" stroke-width="2"/>
                  <rect x="56" y="56" width="1088" height="518" rx="22" fill="#0b1d19" stroke="#1e3d34"/>
                  <text x="88" y="118" fill="#6d9084" font-family="Segoe UI, system-ui, sans-serif" font-size="28" font-weight="600" letter-spacing="4">UPTIMEDADDY</text>
                  <text x="88" y="210" fill="#e8fff6" font-family="Segoe UI, system-ui, sans-serif" font-size="66" font-weight="700">{boardName}</text>
                  <text x="88" y="262" fill="#8aa89c" font-family="Segoe UI, system-ui, sans-serif" font-size="30">Aktuel driftsstatus</text>
                  <rect x="88" y="300" width="360" height="58" rx="29" fill="{statusGlow}" opacity="0.35"/>
                  <rect x="88" y="300" width="360" height="58" rx="29" fill="none" stroke="{statusColor}" stroke-width="2"/>
                  <circle cx="122" cy="329" r="10" fill="{statusColor}" filter="url(#glow)"/>
                  <text x="148" y="338" fill="{statusColor}" font-family="Segoe UI, system-ui, sans-serif" font-size="28" font-weight="700">{statusLabel}</text>
                  <text x="88" y="410" fill="#9bcbb8" font-family="Segoe UI, system-ui, sans-serif" font-size="26">{componentLabel}</text>
                  <rect x="88" y="470" width="1024" height="12" rx="6" fill="#132821"/>
                  <text x="88" y="540" fill="#408a71" font-family="Segoe UI, system-ui, sans-serif" font-size="22">Driftsovervågning · Mercantec</text>
                </svg>
                """;
        }

        private static string EscapeSvg(string value) =>
            WebUtility.HtmlEncode(value)
                .Replace("\"", "&quot;", StringComparison.Ordinal);
    }
}
