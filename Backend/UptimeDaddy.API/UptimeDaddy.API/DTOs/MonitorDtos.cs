using System.Text.Json;
using System.Text.RegularExpressions;
using UptimeDaddy.API.Models;

namespace UptimeDaddy.API.DTOs;

public sealed class CheckOptions
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public string Scheme { get; set; } = "https";
    public string Method { get; set; } = "GET";
    public string StatusCodes { get; set; } = "200-299";
    public bool FollowRedirects { get; set; } = true;
    public int? MaxTimeMs { get; set; }
    public string? JsonField { get; set; }
    public string? JsonExpected { get; set; }
    public string? DnsExpected { get; set; }
    public int? Port { get; set; }
    public int GraceSeconds { get; set; } = 300;
    public int WarnDays { get; set; } = 14;

    public static CheckOptions Read(MonitorPath path) =>
        JsonSerializer.Deserialize<CheckOptions>(path.CheckOptions, Json) ?? new();

    public string? Validate(string type, string? keyword)
    {
        if (type is not ("http" or "api" or "tcp" or "dns" or "tls" or "heartbeat"))
            return "Ukendt type af tjek.";
        if (type is "http" or "api")
        {
            if (Scheme is not ("https" or "http")) return "Vælg HTTPS eller HTTP.";
            if (Method is not ("GET" or "HEAD" or "OPTIONS" or "POST"))
                return "Vælg GET, HEAD, OPTIONS eller POST.";
            if (Method == "HEAD" && (type == "api" || !string.IsNullOrEmpty(keyword)))
                return "HEAD har intet svarindhold. Brug GET til tekst og JSON.";
            if (string.IsNullOrEmpty(StatusCodes) || StatusCodes.Length > 120 ||
                !StatusCodes.Split(',').All(code =>
                {
                    var pair = code.Trim().Split('-');
                    return pair.Length is 1 or 2 &&
                        pair.All(x => Regex.IsMatch(x, @"^[1-5]\d\d$")) &&
                        string.CompareOrdinal(pair[0], pair[^1]) <= 0;
                }))
                return "Angiv HTTP-koder som 200-299,304.";
            if (type == "api" && (JsonField?.Length > 200 || JsonExpected?.Length > 512 ||
                (string.IsNullOrWhiteSpace(JsonField) && !string.IsNullOrEmpty(JsonExpected))))
                return "Angiv et JSON-felt og eventuelt den forventede værdi.";
            if (keyword?.Length > 512) return "Tekstkravet må højst være 512 tegn.";
        }
        if (type == "dns" && !string.IsNullOrWhiteSpace(DnsExpected) &&
            !System.Net.IPAddress.TryParse(DnsExpected, out _))
            return "Angiv en gyldig IPv4- eller IPv6-adresse.";
        if (type == "tcp" && Port is null || Port is < 1 or > 65535)
            return "Porten skal være mellem 1 og 65535.";
        if (MaxTimeMs is < 1 or > 10000) return "Svartidsgrænsen skal være 1–10.000 ms.";
        if (GraceSeconds is < 0 or > 604800) return "Fristen skal være mellem 0 og 604.800 sekunder.";
        if (WarnDays is < 1 or > 365) return "Vælg mellem 1 og 365 dages varsel.";
        return null;
    }
}

public class CreateMonitorPathDto
{
    public long? Id { get; set; }
    public long? ConfigVersion { get; set; }
    public string Path { get; set; } = "/";
    public string? DisplayLabel { get; set; }
    public string? Keyword { get; set; }
    public bool KeywordMustContain { get; set; } = true;
    public string CheckType { get; set; } = "http";
    public CheckOptions Options { get; set; } = new();
}

public class CreateMonitorDto
{
    public string BaseUrl { get; set; } = string.Empty;
    public int IntervalTime { get; set; } = 60;
    public List<CreateMonitorPathDto> Paths { get; set; } = new();
    public List<long> DeletedPathIds { get; set; } = new();
}

public class UpdateMonitorIntervalDto
{
    public int IntervalTime { get; set; }
}

public class AddMonitorPathDto : CreateMonitorPathDto { }

public class UpdateMonitorPathDto
{
    public string? DisplayLabel { get; set; }
    public string? Keyword { get; set; }
    public bool? KeywordMustContain { get; set; }
    public string? CheckType { get; set; }
    public CheckOptions? Options { get; set; }
    public long? ConfigVersion { get; set; }
}

public record CheckTask(long Id, long MonitorId, string FullUrl, int IntervalTime,
                        string CheckType, CheckOptions Options, string? Keyword, bool KeywordMustContain,
                        long ConfigVersion, bool NeedsIcon, int Version = 2, bool PublicOnly = false)
{
    public static CheckTask From(MonitorPath path)
    {
        var options = CheckOptions.Read(path);
        string url = options.Scheme + "://" + path.Monitor.BaseUrl + path.Path;
        return new(path.Id, path.MonitorId, url, path.Monitor.IntervalTime, path.CheckType, options,
            path.Keyword, path.KeywordMustContain, path.ConfigVersion,
            path.Monitor.FaviconBase64 == null && path.CheckType is "http" or "api",
            PublicOnly: path.LupCheck?.Owned == true);
    }
}
