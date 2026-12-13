using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ModelContextProtocol;

namespace UptimeDaddy.Mcp;

internal sealed record Workspace(long Id, string Name, bool Personal, string Role);
internal sealed record Account(long Id, long WorkspaceId, Workspace[] Workspaces);
internal sealed record Health(bool? IsUp, int? LatestStatusCode, DateTime? LatestAt);
internal sealed record Monitor(long Id, long UserId, string BaseUrl, int IntervalTime, Health? Rollup);

internal sealed class UptimeApi : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(30), BaseAddress = Origin() };

    private static Uri Origin()
    {
        var value = Environment.GetEnvironmentVariable("UPTIMEDADDY_URL")?.Trim();
        if (string.IsNullOrEmpty(value)) value = "https://uptimedaddy.mercantec.tech";
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !(uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback) ||
            uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" || uri.Fragment.Length != 0)
            throw new InvalidOperationException("Angiv en HTTPS-origin i UPTIMEDADDY_URL.");
        return uri;
    }

    public Task<Account> Me(CancellationToken ct) => Get<Account>("/api/me", null, ct);

    public async Task<Monitor[]> Monitors(long workspaceId, CancellationToken ct)
    {
        var rows = await Get<Monitor[]>("/api/monitors/mine?hours=1", workspaceId, ct);
        if (rows.Any(row => row.UserId != workspaceId))
            throw new McpException("API'et svarede for et andet arbejdsområde. Importen er stoppet.");
        return rows;
    }

    public async Task<HttpStatusCode> Create(long workspaceId, Target target, int interval, CancellationToken ct)
    {
        var body = new
        {
            baseUrl = target.Host, intervalTime = interval,
            paths = new[] { new { path = target.Path, checkType = "http",
                options = new { scheme = "https", method = "GET", followRedirects = true, statusCodes = target.StatusCodes } } }
        };
        using var response = await Send("/api/monitors", workspaceId, body, ct);
        return response.StatusCode;
    }

    private async Task<T> Get<T>(string path, long? workspace, CancellationToken ct)
    {
        using var response = await Send(path, workspace, null, ct);
        if (!response.IsSuccessStatusCode)
            throw new McpException($"UptimeDaddy svarede med HTTP {(int)response.StatusCode}.");
        return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new McpException("Tomt svar fra UptimeDaddy.");
    }

    private async Task<HttpResponseMessage> Send(string path, long? workspace, object? body, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            string token;
            try { token = await Login.GetTokenAsync(ct, attempt == 1); }
            catch (InvalidOperationException e) { throw new McpException(e.Message); }
            using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (workspace.HasValue) request.Headers.Add("X-Workspace-Id", workspace.Value.ToString());
            if (body != null) request.Content = JsonContent.Create(body);
            var response = await http.SendAsync(request, ct);
            if (response.StatusCode != HttpStatusCode.Unauthorized || attempt != 0) return response;
            response.Dispose();
        }
    }

    public void Dispose() => http.Dispose();
}
