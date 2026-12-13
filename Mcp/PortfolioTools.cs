using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace UptimeDaddy.Mcp;

internal sealed record Target(
    [property: Description("Domænenavn uden protokol, login, port eller sti.")] string Host,
    [property: Description("Absolut websti uden query. Standard /")] string Path = "/",
    [property: Description("Forventede HTTP-koder, fx 200-299 eller 426 for WebSocket.")] string StatusCodes = "200-299")
{
    public static string Domain(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new McpException("Mangler domænenavn.");
        var host = value.Trim();
        if (host.EndsWith('.')) host = host[..^1];
        try { host = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(host).ToLowerInvariant(); }
        catch (ArgumentException) { throw new McpException("Ugyldigt domænenavn."); }
        if (host.Length > 253 || !host.Contains('.') || Uri.CheckHostName(host) != UriHostNameType.Dns
            || IPAddress.TryParse(host, out _) || host.Split('.')[^1] is "internal" or "localhost" or "local"
            || !Regex.IsMatch(host, @"\A[a-z0-9.-]+\z") || host.EndsWith('.'))
            throw new McpException("Angiv et fuldt webdomæne uden protokol, port eller sti.");
        return host;
    }

    public Target Normalize()
    {
        if (string.IsNullOrEmpty(Path) || !Path.StartsWith('/') || Path.StartsWith("//") || Path.Length > 2048
            || Path.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '?' or '#' or '\\'))
            throw new McpException("Angiv en websti fra / uden query, fragment eller mellemrum.");
        if (string.IsNullOrEmpty(StatusCodes) || StatusCodes.Length > 120 || StatusCodes.Split(',').Any(range =>
            !Regex.IsMatch(range, @"\A[1-5][0-9]{2}(-[1-5][0-9]{2})?\z") ||
            range.Length == 7 && string.CompareOrdinal(range[..3], range[4..]) > 0))
            throw new McpException("Angiv forventede HTTP-koder, fx 200-299,401.");
        return this with { Host = Domain(Host) };
    }
}

[McpServerToolType]
internal sealed class PortfolioTools(UptimeApi api)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static string Result(object data) => JsonSerializer.Serialize(data, Json);
    private static readonly HttpClient Sites = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4_000_000 };
    private sealed record Site(string Host, string[] Paths);
    private sealed record DirectoryResult(Site[] Sites);

    [McpServerTool(Name = "portfolio_sites", ReadOnly = true)]
    [Description("Læs aktive webdomæner fra Sites Overview for de angivne hoveddomæner. Supplér med direkte tunneller. Ingen login eller ændringer.")]
    public async Task<string> PortfolioSites(string[] roots, CancellationToken ct, string[]? extraHosts = null)
    {
        if (roots is not { Length: > 0 and <= 50 }) throw new McpException("Vælg 1–50 hoveddomæner.");
        var allowed = roots.Select(Target.Domain).Distinct().ToArray();
        bool Includes(string host) => allowed.Any(root => host == root || host.EndsWith("." + root, StringComparison.Ordinal));
        var targets = new SortedDictionary<string, Target>(StringComparer.Ordinal);
        // Never send the user's UptimeDaddy token to a catalogue or an imported host.
        using var response = await Sites.GetAsync("https://sites.mercantec.tech/api/sites", ct);
        response.EnsureSuccessStatusCode();
        var catalogue = await response.Content.ReadFromJsonAsync<DirectoryResult>(ct);
        if (catalogue?.Sites == null) throw new McpException("Siteoversigten kunne ikke læses.");
        foreach (var site in catalogue.Sites)
        {
            if (site?.Host == null || !Includes(site.Host.ToLowerInvariant())) continue;
            var path = site.Paths?.FirstOrDefault(p => p == "/") ?? site.Paths?.FirstOrDefault() ?? "/";
            var target = new Target(site.Host, path).Normalize();
            if (Includes(target.Host)) targets[target.Host] = target;
        }
        var routed = targets.Count;
        foreach (var host in (extraHosts ?? []).Select(Target.Domain))
        {
            if (!Includes(host)) throw new McpException("Et ekstra domæne er uden for den valgte portefølje.");
            targets.TryAdd(host, new Target(host));
        }
        return Result(new { routed, total = targets.Count, targets = targets.Values });
    }

    [McpServerTool(Name = "list_workspaces", ReadOnly = true)]
    [Description("Vis dine arbejdsområder og roller. Personal markerer et personligt arbejdsområde.")]
    public async Task<string> ListWorkspaces(CancellationToken ct) => Result(await api.Me(ct));

    private static string? HostOf(Monitor row)
    {
        var value = row.BaseUrl.Trim();
        if (!value.Contains("://")) value = "https://" + value;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.IdnHost.TrimEnd('.').ToLowerInvariant() : null;
    }

    [McpServerTool(Name = "list_monitors", ReadOnly = true)]
    [Description("Vis monitorer og seneste status i ét eksplicit arbejdsområde, uden stier eller søgeord.")]
    public async Task<string> ListMonitors(long workspaceId, CancellationToken ct)
    {
        var rows = await api.Monitors(workspaceId, ct);
        return Result(rows.Select(m => new { m.Id, host = HostOf(m), m.IntervalTime, m.Rollup }));
    }

    private sealed record Plan(string PlanId, Workspace Workspace, int IntervalSeconds,
        Target[] Missing, string[] Existing, int Duplicates);

    private async Task<Plan> Prepare(long workspaceId, Target[] targets, int interval, CancellationToken ct)
    {
        if (interval is < 60 or > 2678400 || targets is not { Length: > 0 and <= 500 })
            throw new McpException("Vælg 1–500 værter og et interval på 60 sekunder til 31 dage.");
        var requested = new SortedDictionary<string, Target>(StringComparer.Ordinal);
        foreach (var item in targets)
        {
            var target = item?.Normalize() ?? throw new McpException("Tomt mål.");
            if (!requested.TryAdd(target.Host, target) && requested[target.Host] != target)
                throw new McpException("Samme vært har flere forskellige tjek. Vælg ét pr. vært.");
        }
        var account = await api.Me(ct);
        var space = account.Workspaces.SingleOrDefault(w => w.Id == workspaceId);
        if (space?.Role is not ("owner" or "admin" or "operator"))
            throw new McpException("Du kan ikke oprette monitorer i det valgte arbejdsområde.");
        var current = (await api.Monitors(workspaceId, ct)).Select(HostOf).ToHashSet();
        var missing = requested.Values.Where(t => !current.Contains(t.Host)).ToArray();
        var existing = requested.Keys.Where(current.Contains).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { account.Id, workspaceId, interval, requested, existing });
        return new Plan(Convert.ToHexString(SHA256.HashData(bytes)), space, interval, missing, existing,
            targets.Length - requested.Count);
    }

    [McpServerTool(Name = "plan_import", ReadOnly = true)]
    [Description("Vis manglende og eksisterende værter før import. Ingen skrivning. Kontrollér arbejdsområde, domæner, stier og interval.")]
    public async Task<string> PlanImport(long workspaceId, Target[] targets, CancellationToken ct, int intervalSeconds = 300)
        => Result(await Prepare(workspaceId, targets, intervalSeconds, ct));

    [McpServerTool(Name = "import_domains", Destructive = false, Idempotent = true)]
    [Description("Opret manglende HTTPS-monitorer fra plan_import med samme parametre og planId. Tjek bliver aktive og kan udløse alarmer. Ændrer aldrig en eksisterende monitor.")]
    public async Task<string> ImportDomains(long workspaceId, Target[] targets, string planId, CancellationToken ct,
        int intervalSeconds = 300)
    {
        var plan = await Prepare(workspaceId, targets, intervalSeconds, ct);
        if (plan.PlanId != planId) throw new McpException("Importplanen har ændret sig. Kør plan_import igen.");
        var created = new HashSet<string>();
        var errors = new Dictionary<string, string>();
        foreach (var target in plan.Missing)
        {
            try
            {
                var status = await api.Create(workspaceId, target, intervalSeconds, ct);
                if ((int)status is >= 200 and <= 299) created.Add(target.Host);
                else
                {
                    errors[target.Host] = $"HTTP {(int)status}";
                    if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
                        || (int)status >= 500) break;
                }
            }
            catch (Exception e) when ((e is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
            {
                errors[target.Host] = "Forbindelsen blev afbrudt";
                break;
            }
        }
        // Commit can precede a timeout or a conflicting POST. Verify before reporting or retrying.
        var actual = (await api.Monitors(workspaceId, ct)).Select(HostOf).ToHashSet();
        var wanted = plan.Existing.Concat(plan.Missing.Select(t => t.Host)).ToArray();
        return Result(new
        {
            workspaceId, created = wanted.Where(h => created.Contains(h) && actual.Contains(h)),
            existing = wanted.Where(h => !created.Contains(h) && actual.Contains(h)),
            missing = wanted.Where(h => !actual.Contains(h)).Select(h => new
                { host = h, reason = errors.GetValueOrDefault(h, "Ikke bekræftet. Kør plan_import igen.") })
        });
    }
}
