using System.Net;
using System.Text;

namespace UptimeDaddy.API.Services;

internal sealed class AlertEmailView(string workspace, string zone)
{
    internal sealed record Check(string Name, string Address, string Status, string Timing, bool? Up, string Reason);
    public long? IncidentId { get; set; }
    public List<Check> Checks { get; } = [];
    public int Remaining { get; set; }
    public List<(string Label, string Value)> Facts { get; } = [];
    private static string Encode(string value) => WebUtility.HtmlEncode(value);

    public EmailMessage Render(string recipient, string title, string lead, string state, string? severity,
        string action, string? url)
    {
        var (ink, tint) = state switch
        {
            "Nedbrud" => ("#a82b21", "#ffe9e5"),
            "Genoprettet" or "Test" => ("#046449", "#d9f4e7"),
            _ => ("#844600", "#fff1ce")
        };
        var number = IncidentId.HasValue ? $"Hændelse #{IncidentId}" : "";
        var badge = state == "Nedbrud" ? severity! : state;
        var subject = $"{title}{(IncidentId.HasValue ? $" (#{IncidentId})" : "")} · UptimeDaddy";
        var introduction = Checks.Count > 0
            ? $"{Checks[0].Status} · {Checks[0].Address}. {lead}" : lead;
        var text = new StringBuilder().AppendLine(subject).AppendLine(workspace).AppendLine(badge)
            .AppendLine(lead).AppendLine();
        var html = new StringBuilder($"""
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr>
              <td><span style="display:inline-block;padding:5px 11px;background:{tint};border-radius:7px;color:{ink};font-size:14px;line-height:20px;font-weight:700;">{Encode(badge)}</span></td>
              <td align="right" style="color:#526a62;font-size:14px;font-weight:600;">{number}</td>
            </tr></table>
            <h1 class="headline" style="font-size:30px;line-height:1.16;letter-spacing:-0.8px;color:#0c3028;margin:16px 0 9px;overflow-wrap:anywhere;word-break:break-word;">{Encode(title)}</h1>
            <p style="margin:0;color:#415d54;line-height:1.5;">{Encode(lead)}</p>
            """);
        if (Checks.Count > 0)
        {
            var caption = Checks.Count + Remaining == 1 ? "Seneste måling" : $"Berørte tjek ({Checks.Count + Remaining})";
            html.Append($"""
                <h2 style="margin:23px 0 9px;font-size:16px;line-height:22px;color:#153a30;">{caption}</h2>
                """);
            text.AppendLine(caption);
            foreach (var check in Checks)
            {
                var colour = check.Up switch { true => "#006349", false => "#ac3025", null => "#526a62" };
                html.Append($"""
                    <table role="presentation" width="100%" bgcolor="#eff6f2" cellspacing="0" cellpadding="0" style="margin:0 0 6px;border-radius:12px;table-layout:fixed;background:#eff6f2;">
                    <tr><td>
                    <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="table-layout:fixed;">
                    <tr>
                      <td class="check" valign="top" style="padding:14px 0 12px 16px;word-break:break-word;overflow-wrap:anywhere;">
                        <div style="font-size:14px;line-height:21px;color:#47675c;">{Encode(check.Name)}</div>
                        <div style="font-size:16px;line-height:23px;color:#113e32;font-weight:700;">{Encode(check.Address)}</div>
                      </td>
                      <td class="result" width="42%" align="right" valign="top" style="width:42%;padding:14px 16px 12px 4px;">
                        <div style="font-size:17px;line-height:23px;color:{colour};font-weight:700;">{Encode(check.Status)}</div>
                        <div style="font-size:14px;line-height:21px;color:#47675c;">{Encode(check.Timing)}</div>
                      </td>
                    </tr></table>
                    """);
                text.AppendLine($"{check.Name}  {check.Address}").AppendLine($"{check.Status}  {check.Timing}");
                if (check.Reason.Length > 0)
                {
                    html.Append($"""<p style="margin:0;padding:0 16px 14px;font-size:14px;line-height:20px;color:#415d54;">{Encode(check.Reason)}</p>""");
                    text.AppendLine(check.Reason);
                }
                html.Append("</td></tr></table>");
            }
        }
        if (Remaining > 0)
        {
            var more = $"Se {Remaining} øvrige tjek i sagen.";
            html.Append($"<p style=\"font-size:14px;color:#47675c;margin:8px 0 0;\">{more}</p>");
            text.AppendLine(more);
        }
        var details = severity != null && state != "Nedbrud" ? Facts.Prepend(("Prioritet", severity)) : Facts;
        html.Append("""<table width="100%" cellspacing="0" cellpadding="0" style="margin-top:14px;table-layout:fixed;font-size:15px;line-height:21px;">""");
        text.AppendLine();
        foreach (var (label, value) in details)
        {
            html.Append($"""
                <tr>
                  <th scope="row" width="40%" valign="top" align="left" style="padding:10px 6px 10px 0;font-weight:400;border-bottom:1px solid #e1ebe6;color:#526a62;">{Encode(label)}</th>
                  <td align="right" style="padding:10px 0;font-weight:600;border-bottom:1px solid #e1ebe6;color:#16382e;overflow-wrap:anywhere;">{Encode(value)}</td>
                </tr>
                """);
            text.AppendLine($"{label}  {value}");
        }
        html.Append("</table>");
        var timeZone = zone == "Europe/Copenhagen" ? "Alle tider er vist i dansk tid." : $"Tidszone {zone}";
        html.Append($"<p style=\"margin:9px 0 0;font-size:13px;color:#557066;\">{Encode(timeZone)}</p>");
        text.AppendLine(timeZone);
        html.Append(EmailTemplateRenderer.CtaBlock(url, action));
        if (url != null) text.AppendLine().AppendLine(action).AppendLine(url);
        return new EmailMessage
        {
            ToAddress = recipient, Subject = subject, Subtitle = workspace, Preheader = introduction,
            HtmlBody = html.ToString(), TextBody = text.ToString()
        };
    }
}
