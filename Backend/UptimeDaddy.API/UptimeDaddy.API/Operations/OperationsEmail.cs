using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Services;

namespace UptimeDaddy.API.Operations;

internal static class OperationsEmail
{
    private static readonly CultureInfo Danish = CultureInfo.GetCultureInfo("da-DK");

    internal static async Task<EmailMessage> CreateAsync(AppDbContext db, AlertDelivery job, Incident? issue,
        DutyPlan plan, string recipient, string? site, DateTime now, CancellationToken ct)
    {
        var workspace = await db.Workspaces.Where(w => w.Id == job.WorkspaceId).Select(w => w.Name).SingleAsync(ct);
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(plan.TimeZone, out var tz) ? tz : TimeZoneInfo.Utc;
        string Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, zone).ToString("d. MMM yyyy 'kl.' HH:mm", Danish);
        var url = Uri.TryCreate(site?.Trim(), UriKind.Absolute, out var root) && root.Scheme is "http" or "https"
            ? root.AbsoluteUri.TrimEnd('/') : null;
        var view = new AlertEmailView(workspace, zone.Id);
        if (issue == null)
        {
            var (heading, route, action) = job.Kind switch
            {
                "test" => ("Test af e-mailalarmer", "/on-call", "Se vagtplanen"),
                "certificate" => ("Certifikatet udløber snart", "/monitors", "Se monitorer"),
                "unknown" => ("Måling mangler efter vedligeholdelse", "/maintenance", "Se vedligeholdelse"),
                _ => ("Driftsbesked", "/on-call", "Se vagtplanen")
            };
            view.Facts.Add(("Sendt", Local(now)));
            return view.Render(recipient, heading, job.Kind == "test"
                    ? "Din e-mailkanal virker. Denne test har ikke oprettet en hændelse." : Clean(job.Message),
                job.Kind == "test" ? "Test" : "Driftsbesked", null, action, url == null ? null : url + route);
        }

        var restored = issue.RecoveredAt.HasValue;
        var impacts = issue.Impacts.Where(i => restored || i.RecoveredAt == null)
            .OrderByDescending(i => i.StartedAt).ThenByDescending(i => i.Id).DistinctBy(i => i.PathId)
            .OrderBy(i => i.StartedAt).ThenBy(i => i.Id).ToArray();
        var ids = impacts.Take(4).Select(i => i.Id).ToArray();
        // A delayed job must not pick up a later failure or a check moved to another workspace.
        var rows = await (from i in db.IncidentImpacts.AsNoTracking()
            join p in db.MonitorPaths on new { i.MonitorId, i.PathId } equals new { p.MonitorId, PathId = p.Id }
            where ids.Contains(i.Id) && i.IncidentId == issue.Id && p.Monitor.UserId == job.WorkspaceId
            orderby i.StartedAt, i.Id
            select new
            {
                p.Monitor.BaseUrl, p.Path, p.CheckType, p.DisplayLabel,
                Sample = p.Measurements.Where(m => m.CreatedAt >= i.StartedAt && m.CreatedAt <= (i.RecoveredAt ?? now)
                        && (m.ConfigVersion == null || m.ConfigVersion == p.ConfigVersion))
                    .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).FirstOrDefault()
            }).ToListAsync(ct);

        foreach (var row in rows)
        {
            var address = Clean(row.BaseUrl);
            if (row.CheckType is "http" or "api") address = MonitorUrlParser.DisplayUrl(address, Clean(row.Path));
            var type = row.CheckType == "heartbeat" ? "Heartbeat" : row.CheckType.ToUpperInvariant();
            var label = string.IsNullOrWhiteSpace(row.DisplayLabel) ? type : Clean(row.DisplayLabel);
            var sample = row.Sample;
            var up = sample != null && MonitorStatusEvaluator.IsMeasurementUp(sample);
            var status = sample == null ? "Ingen måling" :
                row.CheckType is "http" or "api" && sample.StatusCode is >= 100 and < 600
                    ? $"HTTP {sample.StatusCode}" : up ? "Tjek bestået" : "Tjek fejlede";
            var timing = "";
            if (sample != null)
            {
                var measured = TimeZoneInfo.ConvertTimeFromUtc(sample.CreatedAt, zone);
                var today = TimeZoneInfo.ConvertTimeFromUtc(now, zone).Date;
                timing = measured.ToString(measured.Date == today ? "HH:mm:ss" : "d. MMM HH:mm:ss", Danish);
            }
            if (sample?.TotalTimeMs > 0 && row.CheckType != "heartbeat")
                timing += " · " + sample.TotalTimeMs.ToString("N0", Danish) + " ms";
            view.Checks.Add(new(label, address, status, timing, sample == null ? null : up,
                sample == null || up ? "" : Explain(sample.ErrorReason, sample.KeywordMatched)));
        }
        view.Remaining = impacts.Length - rows.Count;
        var primary = rows.FirstOrDefault();
        var host = Clean(primary?.BaseUrl ?? issue.Title);
        var target = host.Length == 0 ? "Tjenesten" : host;
        var owner = issue.OwnerId == null ? null : await db.Users.Where(u => u.Id == issue.OwnerId &&
            db.Memberships.Any(m => m.WorkspaceId == job.WorkspaceId && m.ActorId == u.Id && m.Role != "viewer"))
            .Select(u => u.Fullname).FirstOrDefaultAsync(ct);
        var duration = Duration((issue.RecoveredAt ?? now) - issue.StartedAt);
        var level = issue.Severity switch { 1 => "Kritisk", 2 => "Alvorlig", 3 => "Mindre", _ => "Ukendt" };
        var (state, title, lead) = job.Kind switch
        {
            "restored" => ("Genoprettet", $"{target} er i drift igen", issue.ClosedAt == null
                ? $"Nedbruddet varede {duration.ToLowerInvariant()} Sagen skal stadig afsluttes i UptimeDaddy."
                : $"Nedbruddet varede {duration.ToLowerInvariant()} Sagen er afsluttet."),
            "handover" => ("Overdragelse", $"Overtag ansvaret for {target}", "Du er blevet bedt om at overtage sagen. Ansvaret skifter først, når du accepterer."),
            "moved" => ("Flyttet", $"Hændelse på {target}", "Sagen er flyttet til dit arbejdsområde."),
            _ => ("Nedbrud", $"Nedbrud på {target}", (job.Message.StartsWith("Vagtskifte") ? "Din vagt er begyndt. " : "") +
                (impacts.Length > 1 ? $"{impacts.Length} tjek fejler. " : "") +
                "Åbn hændelsen for at tage ansvar og følge op på fejlen.")
        };
        view.IncidentId = issue.Id;
        view.Facts.Add(("Start", Local(issue.StartedAt)));
        if (issue.RecoveredAt is DateTime end) view.Facts.Add(("Genoprettet", Local(end)));
        view.Facts.Add((restored ? "Varighed" : "Varighed indtil nu", duration));
        view.Facts.Add(("Ansvarlig", owner ?? (issue.OwnerId != null ? "Tidligere medlem" : restored ? "Ingen" : "Ikke tildelt")));
        if (!restored && issue.OwnerId == null)
        {
            var next = await db.AlertDeliveries.Where(d => d.IncidentId == issue.Id && d.WorkspaceId == job.WorkspaceId
                    && d.Kind == "alarm" && d.Channel == "step" && d.State == "pending" && d.Deadline > now)
                .MinAsync(d => (DateTime?)d.Deadline, ct);
            if (next.HasValue) view.Facts.Add(("Næste eskalering", Local(next.Value)));
        }
        return view.Render(recipient, title, lead, state, $"P{issue.Severity} · {level}",
            job.Kind == "handover" ? "Se overdragelsen" : "Åbn hændelse",
            url == null ? null : $"{url}/incidents/{issue.Id}?workspace={job.WorkspaceId}");
    }

    private static string Clean(string text)
    {
        var value = text.Split(['?', '#', '\r', '\n'], 2)[0].Trim();
        return value.Length > 160 ? value[..157] + "…" : value;
    }

    private static string Duration(TimeSpan elapsed) => elapsed.TotalMinutes switch
    {
        < 1 => "Under 1 min.",
        < 60 => $"{elapsed.Minutes} min.",
        < 1440 => $"{elapsed.Hours} t. {elapsed.Minutes} min.",
        _ => $"{elapsed.Days} d. {elapsed.Hours} t. {elapsed.Minutes} min."
    };

    // ErrorReason can include observed JSON, expected values or DNS records. Only send safe diagnostics.
    private static string Explain(string? error, bool? keywordMatched) => error switch
    {
        "Tidsgrænsen blev overskredet." or "Forbindelsen blev afvist." or "For mange omdirigeringer." or
        "Den krævede tekst mangler." or "Svaret indeholder den forbudte tekst." or
        "Kunne ikke oprette forbindelse." or "Certifikatet kunne ikke godkendes." or "DNS-opslaget mislykkedes." or
        "TLS-forbindelsen mislykkedes." or "DNS-opslaget gav ingen adresse." or "Svaret er ikke gyldig JSON." or
        "TLS-forbindelsen eller certifikatet kunne ikke godkendes." or "Heartbeat er ikke modtaget inden fristen." or
        "Forbindelsen blev afvist på den valgte port." or "Svarindholdet er for stort til validering." => error,
        _ when keywordMatched == false => "Indholdet opfyldte ikke tekstkravet.",
        _ when error?.StartsWith("Forventede HTTP ") == true => ExpectedHttp(error),
        _ when error?.StartsWith("JSON-feltet ") == true => "Et felt i JSON-svaret opfyldte ikke kravet.",
        _ when error?.StartsWith("Svaret tog ") == true => "Svartiden var over grænsen.",
        _ when error?.StartsWith("Forventede ") == true => "DNS-svaret var anderledes end forventet.",
        _ => ""
    };

    private static string ExpectedHttp(string reason)
    {
        var match = Regex.Match(reason, @"\AForventede HTTP ([1-5][0-9]{2}(?:[-,] ?[1-5][0-9]{2}){0,19})\. Modtog HTTP [0-9]{3}\.\z");
        return match.Success ? $"Tjekket forventer HTTP {match.Groups[1].Value.Replace('-', '–')}."
            : "HTTP-koden var uden for det forventede interval.";
    }
}
