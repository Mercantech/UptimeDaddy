using System.Net;
using MimeKit;

namespace UptimeDaddy.API.Services;

public sealed class EmailTemplateRenderer(IWebHostEnvironment env)
{
    public const string LogoContentId = "uptimedaddy-logo";

    private readonly string _templateDir = Path.Combine(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"), "email-templates");
    private readonly string _emailAssetDir = Path.Combine(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"), "email");

    public string? LogoFilePath
    {
        get
        {
            var path = Path.Combine(_emailAssetDir, "logo.png");
            return File.Exists(path) ? path : null;
        }
    }

    public IReadOnlyList<EmailInlineImage> LogoInlineImages()
    {
        var logo = LogoFilePath;
        if (logo is null)
            return [];

        return
        [
            new EmailInlineImage
            {
                ContentId = LogoContentId,
                FilePath = logo,
                MediaType = "image/png"
            }
        ];
    }

    public async Task<MimeEntity> BuildBodyAsync(EmailMessage message, CancellationToken ct = default)
    {
        // Monitor templates provide a complete document. Incident and subscription
        // notifications supply HTML fragments and share the same inline mascot.
        var complete = message.HtmlBody.TrimStart().StartsWith("<!DOCTYPE html>", StringComparison.OrdinalIgnoreCase);
        var builder = new BodyBuilder
        {
            TextBody = message.TextBody,
            HtmlBody = complete ? message.HtmlBody : await RenderLayoutAsync(
                message.HtmlBody, message.Preheader ?? message.Subject, cancellationToken: ct, subtitle: message.Subtitle)
        };
        var images = message.InlineImages ?? [];
        if (!complete) images = [.. images, .. LogoInlineImages()];
        foreach (var image in images.DistinctBy(i => i.ContentId))
        {
            if (!File.Exists(image.FilePath)) continue;
            var resource = await builder.LinkedResources.AddAsync(image.FilePath, ct);
            resource.ContentId = image.ContentId;
        }
        return builder.ToMessageBody();
    }

    public async Task<string> RenderLayoutAsync(
        string contentHtml,
        string preheader,
        string? dashboardUrl = null,
        CancellationToken cancellationToken = default,
        string? subtitle = null)
    {
        var dashboardFooter = string.IsNullOrWhiteSpace(dashboardUrl)
            ? string.Empty
            : $" <a href=\"{WebUtility.HtmlEncode(dashboardUrl)}\" style=\"color:#096448;text-decoration:underline;\">Åbn dashboard</a>";

        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["brandTitle"] = "UptimeDaddy",
            ["subtitle"] = WebUtility.HtmlEncode(subtitle ?? "Driftsovervågning"),
            ["preheader"] = WebUtility.HtmlEncode(preheader),
            ["mascot"] = LogoFilePath == null ? "" : $"""
                <td width="192" align="center" style="width:36%;vertical-align:middle;">
                  <img src="cid:{LogoContentId}" alt="UptimeDaddy" width="192" height="128"
                    style="display:block;width:100%;max-width:192px;height:auto;border:0;" />
                </td>
                """,
            ["dashboardFooter"] = dashboardFooter,
            ["content"] = contentHtml
        };

        return await RenderAsync("layout.html", values, cancellationToken);
    }

    public Task<string> RenderAsync(
        string templateFileName,
        IReadOnlyDictionary<string, string> values,
        CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(_templateDir, templateFileName);
        if (!File.Exists(path))
            throw new FileNotFoundException($"E-mail-skabelon mangler: {templateFileName}", path);

        return RenderFileAsync(path, values, cancellationToken);
    }

    private static async Task<string> RenderFileAsync(
        string path,
        IReadOnlyDictionary<string, string> values,
        CancellationToken cancellationToken)
    {
        var html = await File.ReadAllTextAsync(path, cancellationToken);
        // Content may itself contain template syntax. Only expand the original placeholders.
        return System.Text.RegularExpressions.Regex.Replace(html, @"\{\{(\w+)\}\}",
            match => values.TryGetValue(match.Groups[1].Value, out var value) ? value : match.Value);
    }

    public static string CtaBlock(string? dashboardUrl, string label = "Åbn UptimeDaddy")
    {
        if (string.IsNullOrWhiteSpace(dashboardUrl))
            return string.Empty;

        var safe = System.Net.WebUtility.HtmlEncode(dashboardUrl);
        return $"""
            <table role="presentation" cellspacing="0" cellpadding="0" class="cta" style="margin:24px 0 0;">
              <tr>
                <td bgcolor="#006349" align="center" style="border-radius:9px;mso-padding-alt:13px 22px;">
                  <a href="{safe}" style="display:block;padding:13px 22px;font-family:'Segoe UI',Arial,sans-serif;font-size:16px;line-height:22px;font-weight:700;color:#ffffff;text-decoration:none;">{WebUtility.HtmlEncode(label)}</a>
                </td>
              </tr>
            </table>
            """;
    }
}
